using System.Numerics;

namespace GeoBasic.Core;

/// <summary>Compensated statistics over numeric GeoBasic collections.</summary>
internal static class MathStatistics
{
    internal static object Calculate(string operation, IReadOnlyList<object?> arguments, SourceSpan span, CancellationToken cancellation)
    {
        if (operation is "SUM" or "MEAN" && TrySumIntegers(arguments[0], cancellation, out var total, out int count))
        {
            if (operation == "SUM") return (double)total;
            if (count == 0) throw new ArgumentException("At least 1 observation(s) are required.");
            return (double)total / count;
        }
        var sample = Sample.Capture(arguments[0], cancellation);
        switch (operation)
        {
            case "SUM": return sample.Sum();
            case "DOT": return Dot(sample, Sample.Capture(arguments[1], cancellation), cancellation);
            case "COVARIANCE": case "POPULATIONCOVARIANCE": case "CORRELATION":
            case "SLOPE": case "INTERCEPT": case "LINEARREGRESSION":
                return Paired(operation, sample, Sample.Capture(arguments[1], cancellation), span, cancellation);
        }

        RequireSize(sample, 1);
        return operation switch
        {
            "MEAN" => sample.Mean(),
            "MINIMUM" => sample.Minimum(),
            "MAXIMUM" => sample.Maximum(),
            "MEDIAN" => sample.Quantile(0.5, cancellation),
            "QUANTILE" => sample.Quantile(MathLibrary.Numeric(arguments[1]), cancellation),
            "PERCENTILE" => sample.Quantile(MathLibrary.Numeric(arguments[1]) / 100, cancellation),
            "GEOMETRICMEAN" => GeometricMean(sample, cancellation),
            "HARMONICMEAN" => HarmonicMean(sample, cancellation),
            "VARIANCE" or "POPULATIONVARIANCE" or "STDDEV" or "POPULATIONSTDDEV" or "SKEWNESS" or "KURTOSIS" =>
                Moments(operation, sample, cancellation),
            _ => throw new InvalidOperationException($"Unknown statistical routine '{operation}'.")
        };
    }

    private static bool TrySumIntegers(object? value, CancellationToken cancellation, out Int128 total, out int count)
    {
        total = 0;
        count = 0;
        if (value is BasicList { ElementType: "Integer" } list)
        {
            (total, count) = list.SumIntegers(cancellation);
            return true;
        }
        if (value is not BasicArray { ElementType: "Integer" } array) return false;
        count = checked((int)array.Length);
        for (int i = 0; i < count; i++)
        {
            CheckCancellation(i, cancellation);
            total += array.ReadIntegerAt(i);
        }
        return true;
    }

    private static void RequireSize(Sample sample, int minimum)
    {
        if (sample.Count < minimum)
            throw new ArgumentException($"At least {minimum} observation(s) are required.");
    }

    private static void RequireEqualSize(Sample x, Sample y)
    {
        if (x.Count != y.Count)
            throw new ArgumentException("Paired collections must have the same length.");
    }

    private static void CheckCancellation(int index, CancellationToken cancellation)
    {
        if ((index & 4095) == 0)
            cancellation.ThrowIfCancellationRequested();
    }

    // Neumaier summation preserves the small terms when large, opposite-signed
    // observations cancel. The same accumulator is used for centred moments.
    private struct CompensatedSum
    {
        private double total;
        private double correction;

        public void Add(double value)
        {
            double next = total + value;
            correction += Math.Abs(total) >= Math.Abs(value)
                ? (total - next) + value
                : (value - next) + total;
            total = next;
        }

        public readonly double Value => total + correction;
    }

    // Exceptional totals use exact binary arithmetic before the final rounding.
    // A finite double is an integer significand times 2^-1074, shifted by its
    // exponent. The compensated path handles ordinary data without BigIntegers.
    private static (BigInteger Significand, int Shift) DyadicParts(double value)
    {
        ulong bits = BitConverter.DoubleToUInt64Bits(value);
        int exponent = (int)((bits >> 52) & 0x7ff);
        ulong magnitude = bits & 0x000fffffffffffffUL;
        if (exponent != 0) magnitude |= 0x0010000000000000UL;
        BigInteger significand = magnitude;
        return ((bits >> 63) != 0 ? -significand : significand, Math.Max(0, exponent - 1));
    }

    private static double RoundedDyadic(BigInteger integer, int exponent, int divisor = 1)
    {
        if (integer.IsZero) return 0;
        BigInteger magnitude = BigInteger.Abs(integer);
        int bits = checked((int)(magnitude / divisor).GetBitLength());
        int shift = Math.Max(Math.Max(0, bits - 53), -1074 - exponent);
        BigInteger denominator = (BigInteger)divisor << shift;
        BigInteger rounded = BigInteger.DivRem(magnitude, denominator, out var remainder);
        // Round to nearest, ties to even, including subnormal results.
        int comparison = (remainder << 1).CompareTo(denominator);
        if (comparison > 0 || comparison == 0 && !rounded.IsEven) rounded++;
        double result = Math.ScaleB((double)rounded, exponent + shift);
        return integer.Sign < 0 ? -result : result;
    }

    // Snapshot once. Compact bytecode arrays are read using the unboxed accessors;
    // lists materialize an owned typed snapshot under their gate. Integer observations
    // retain all 64 bits until centring, to preserve small differences near 2^63.
    private sealed class Sample(long[]? integers, double[]? doubles)
    {
        public int Count => integers?.Length ?? doubles!.Length;
        public double this[int index] => integers is not null ? integers[index] : doubles![index];
        public long[]? Integers => integers;

        public bool HasWideIntegers() => integers is not null &&
            integers.Any(value => value is < -9007199254740992L or > 9007199254740992L);

        public (BigInteger Significand, int Shift) Parts(int index) => integers is not null
            ? (integers[index], 1074) : DyadicParts(doubles![index]);

        public static Sample Capture(object? value, CancellationToken cancellation)
        {
            if (value is BasicArray array)
            {
                int count = checked((int)array.Length);
                if (array.ElementType == "Integer")
                {
                    var values = new long[count];
                    for (int i = 0; i < count; i++)
                    {
                        CheckCancellation(i, cancellation);
                        values[i] = array.ReadIntegerAt(i);
                    }
                    return new Sample(values, null);
                }
                if (array.ElementType == "Double")
                {
                    var values = new double[count];
                    for (int i = 0; i < count; i++)
                    {
                        CheckCancellation(i, cancellation);
                        values[i] = MathLibrary.Finite(array.ReadDoubleAt(i));
                    }
                    return new Sample(null, values);
                }
            }
            else if (value is BasicList list)
            {
                if (list.ElementType == "Integer")
                {
                    var result = list.CaptureValues(static item => item.Kind == VmValueKind.Integer
                        ? item.IntegerValue : (long)item.ToObject()!, cancellation);
                    return new Sample(result, null);
                }
                if (list.ElementType == "Double")
                {
                    var result = list.CaptureValues(static item => item.Kind switch
                    {
                        VmValueKind.Integer => (double)item.IntegerValue,
                        VmValueKind.Double => MathLibrary.Finite(item.DoubleValue),
                        _ => MathLibrary.Numeric(item.ToObject())
                    }, cancellation);
                    return new Sample(null, result);
                }
            }
            throw new ArgumentException("A non-null Integer or Double array or List is required.");
        }

        private Int128 ExactIntegerSum()
        {
            Int128 total = 0;
            foreach (long value in integers!) total += value;
            return total;
        }

        private double CompensatedTotal()
        {
            var sum = new CompensatedSum();
            foreach (double value in doubles!) sum.Add(value);
            return sum.Value;
        }

        private BigInteger ExactDoubleSum()
        {
            BigInteger sum = BigInteger.Zero;
            foreach (double value in doubles!)
            {
                var (significand, shift) = DyadicParts(value);
                sum += significand << shift;
            }
            return sum;
        }

        public double Sum()
        {
            if (integers is not null)
                return (double)ExactIntegerSum();
            double total = CompensatedTotal();
            if (double.IsFinite(total)) return total;
            // A partial sum can overflow even when cancellation makes the final sum finite.
            return RoundedDyadic(ExactDoubleSum(), -1074);
        }

        public double Mean()
        {
            if (integers is not null)
                return (double)ExactIntegerSum() / Count;
            double total = CompensatedTotal();
            if (double.IsFinite(total)) return total / Count;
            return RoundedDyadic(ExactDoubleSum(), -1074, Count);
        }

        public double Minimum() => integers is not null ? integers.Min() : doubles!.Min();
        public double Maximum() => integers is not null ? integers.Max() : doubles!.Max();

        public double Quantile(double probability, CancellationToken cancellation)
        {
            if (probability is < 0 or > 1)
                throw new ArgumentException("Quantile probability must be between 0 and 1 (percentile between 0 and 100).");
            // Inclusive, linear-interpolated quantiles (R type 7).
            double index = (Count - 1) * probability;
            int lower = (int)Math.Floor(index), upper = (int)Math.Ceiling(index);
            double fraction = index - lower;
            if (integers is not null)
            {
                long low = SelectRank(integers, lower, cancellation);
                if (lower == upper) return (double)low;
                // A selected rank partitions the owned snapshot. Its smallest
                // successor occupies the next rank, including ties.
                long high = integers[upper];
                for (int i = upper + 1; i < integers.Length; i++)
                {
                    CheckCancellation(i, cancellation);
                    if (integers[i] < high) high = integers[i];
                }
                // Preserve the unit differences in Int64 endpoints, even when
                // converting either endpoint directly to Double would round it.
                var (significand, shift) = DyadicParts(fraction);
                BigInteger integerInterval = (BigInteger)high - low;
                BigInteger interpolated = ((BigInteger)low << 1074) + ((integerInterval * significand) << shift);
                return RoundedDyadic(interpolated, -1074);
            }
            Array.Sort(doubles!);
            double a = this[lower], b = this[upper];
            // Use a weighted sum when the interval itself would overflow.
            double interval = b - a;
            return double.IsFinite(interval) ? Math.FusedMultiplyAdd(fraction, interval, a)
                : a * (1 - fraction) + b * fraction;
        }

        private static long SelectRank(long[] values, int rank, CancellationToken cancellation)
        {
            int low = 0, high = values.Length - 1;
            // Three-way partitioning handles duplicates in one pass. Bound an
            // unlucky sequence of pivots with the framework's introspective sort.
            int budget = 2 * BitOperations.Log2((uint)values.Length) + 1;
            while (low < high)
            {
                cancellation.ThrowIfCancellationRequested();
                if (budget-- == 0 || high - low < 24)
                {
                    Array.Sort(values, low, high - low + 1);
                    return values[rank];
                }
                long a = values[low], b = values[low + (high - low) / 2], c = values[high];
                if (a > b) (a, b) = (b, a);
                long pivot = Math.Max(a, Math.Min(b, c));
                int less = low, scan = low, greater = high, steps = 0;
                while (scan <= greater)
                {
                    CheckCancellation(steps++, cancellation);
                    long value = values[scan];
                    if (value < pivot)
                    {
                        values[scan++] = values[less];
                        values[less++] = value;
                    }
                    else if (value > pivot)
                    {
                        values[scan] = values[greater];
                        values[greater--] = value;
                    }
                    else scan++;
                }
                if (rank < less) high = less - 1;
                else if (rank > greater) low = greater + 1;
                else return values[rank];
            }
            return values[rank];
        }

        public int Exponent()
        {
            double magnitude = 0;
            for (int i = 0; i < Count; i++) magnitude = Math.Max(magnitude, Math.Abs(this[i]));
            return magnitude == 0 ? 0 : Math.ILogB(magnitude);
        }

        public Centred Centre(CancellationToken cancellation)
        {
            // Scaling by a power of two is exact and protects from overflow in
            // squares, cubes and fourth powers, including huge and tiny samples.
            var offsets = new double[Count];
            long integerOrigin = integers is not null ? (long)(ExactIntegerSum() / Count) : 0;
            int exponent = Exponent();
            double origin = integers is not null ? 0 : Math.ScaleB(doubles![0], -exponent);
            var total = new CompensatedSum();
            for (int i = 0; i < Count; i++)
            {
                CheckCancellation(i, cancellation);
                double offset = integers is not null
                    ? Math.ScaleB((double)((Int128)integers[i] - integerOrigin), -exponent)
                    : Math.ScaleB(doubles![i], -exponent) - origin;
                offsets[i] = offset;
                total.Add(offset);
            }

            double averageOffset = total.Value / Count;
            for (int i = 0; i < Count; i++) offsets[i] -= averageOffset;
            return new Centred(offsets, exponent);
        }
    }

    private sealed record Centred(double[] Deviations, int Exponent);

    private static double GeometricMean(Sample sample, CancellationToken cancellation)
    {
        var logs = new CompensatedSum();
        for (int i = 0; i < sample.Count; i++)
        {
            CheckCancellation(i, cancellation);
            double value = sample[i];
            if (value <= 0) throw new ArgumentException("Geometric mean requires positive observations.");
            logs.Add(Math.Log(value));
        }
        return Math.Clamp(Math.Exp(logs.Value / sample.Count), sample.Minimum(), sample.Maximum());
    }

    private static double HarmonicMean(Sample sample, CancellationToken cancellation)
    {
        double minimum = sample.Minimum();
        if (minimum <= 0) throw new ArgumentException("Harmonic mean requires positive observations.");
        var scaledReciprocals = new CompensatedSum();
        for (int i = 0; i < sample.Count; i++)
        {
            CheckCancellation(i, cancellation);
            scaledReciprocals.Add(minimum / sample[i]);
        }
        return Math.Min(sample.Maximum(), minimum / (scaledReciprocals.Value / sample.Count));
    }

    private static double Moments(string operation, Sample sample, CancellationToken cancellation)
    {
        int minimum = operation switch
        {
            "POPULATIONVARIANCE" or "POPULATIONSTDDEV" => 1,
            "SKEWNESS" => 3,
            "KURTOSIS" => 4,
            _ => 2
        };
        RequireSize(sample, minimum);
        var centred = sample.Centre(cancellation);
        var squared = new CompensatedSum();
        foreach (double deviation in centred.Deviations) squared.Add(deviation * deviation);
        double sumSquares = squared.Value;
        double count = sample.Count;
        if (operation is "SKEWNESS" or "KURTOSIS")
        {
            if (sumSquares == 0)
                throw new ArgumentException("Skewness and kurtosis require nonconstant observations.");
            // Form standardized deviations before computing higher moments so even
            // a tiny spread can be used without underflow in the third/fourth powers.
            double scale = Math.Sqrt(sumSquares / count);
            var higher = new CompensatedSum();
            foreach (double deviation in centred.Deviations)
            {
                double z = deviation / scale;
                higher.Add(operation == "SKEWNESS" ? z * z * z : z * z * z * z);
            }
            double moment = higher.Value / count;
            return operation == "SKEWNESS" ? moment * Math.Sqrt(count * (count - 1)) / (count - 2)
                : (count - 1) / ((count - 2) * (count - 3)) * ((count + 1) * (moment - 3) + 6);
        }

        bool population = operation.StartsWith("POPULATION", StringComparison.Ordinal);
        double scaledVariance = sumSquares / (population ? count : count - 1);
        return operation.EndsWith("STDDEV", StringComparison.Ordinal)
            ? Math.ScaleB(Math.Sqrt(scaledVariance), centred.Exponent)
            : Math.ScaleB(scaledVariance, 2 * centred.Exponent);
    }

    private static double Dot(Sample x, Sample y, CancellationToken cancellation)
    {
        RequireEqualSize(x, y);
        if (x.Integers is { } xi && y.Integers is { } yi)
            return IntegerDot(xi, yi, cancellation);
        if (x.HasWideIntegers() || y.HasWideIntegers())
            return ExactDot(x, y, cancellation);
        var total = new CompensatedSum();
        for (int i = 0; i < x.Count; i++)
        {
            CheckCancellation(i, cancellation);
            double a = x[i], b = y[i], product = a * b;
            if (!double.IsFinite(product) || double.IsSubnormal(product) || product == 0 && a != 0 && b != 0)
                return ExactDot(x, y, cancellation);
            total.Add(product);
            total.Add(Math.FusedMultiplyAdd(a, b, -product));
        }
        if (double.IsFinite(total.Value)) return total.Value;
        return ExactDot(x, y, cancellation);
    }

    private static double IntegerDot(long[] x, long[] y, CancellationToken cancellation)
    {
        Int128 total = 0;
        int i = 0;
        try
        {
            for (; i < x.Length; i++)
            {
                CheckCancellation(i, cancellation);
                total = checked(total + (Int128)x[i] * y[i]);
            }
            return (double)total;
        }
        catch (OverflowException)
        {
            BigInteger extended = total;
            for (; i < x.Length; i++)
            {
                CheckCancellation(i, cancellation);
                extended += (BigInteger)x[i] * y[i];
            }
            return (double)extended;
        }
    }

    private static double ExactDot(Sample x, Sample y, CancellationToken cancellation)
    {
        BigInteger sum = BigInteger.Zero;
        for (int i = 0; i < x.Count; i++)
        {
            CheckCancellation(i, cancellation);
            var a = x.Parts(i);
            var b = y.Parts(i);
            sum += (a.Significand * b.Significand) << (a.Shift + b.Shift);
        }
        return RoundedDyadic(sum, -2148);
    }

    private static object Paired(string operation, Sample x, Sample y, SourceSpan span, CancellationToken cancellation)
    {
        RequireEqualSize(x, y);
        RequireSize(x, operation == "POPULATIONCOVARIANCE" ? 1 : 2);
        var a = x.Centre(cancellation);
        var b = y.Centre(cancellation);
        var cross = new CompensatedSum();
        var xSquares = new CompensatedSum();
        var ySquares = new CompensatedSum();
        for (int i = 0; i < x.Count; i++)
        {
            CheckCancellation(i, cancellation);
            double dx = a.Deviations[i], dy = b.Deviations[i];
            cross.Add(dx * dy);
            xSquares.Add(dx * dx);
            ySquares.Add(dy * dy);
        }
        if (operation is "COVARIANCE" or "POPULATIONCOVARIANCE")
            return Math.ScaleB(cross.Value / (operation == "COVARIANCE" ? x.Count - 1 : x.Count),
                a.Exponent + b.Exponent);
        if (xSquares.Value == 0)
            throw new ArgumentException("The first collection must have nonconstant observations.");
        if (operation == "CORRELATION")
        {
            if (ySquares.Value == 0) throw new ArgumentException("Correlation requires two nonconstant collections.");
            return Math.Clamp(cross.Value / Math.Sqrt(xSquares.Value) / Math.Sqrt(ySquares.Value), -1, 1);
        }

        double slope = Math.ScaleB(cross.Value / xSquares.Value, b.Exponent - a.Exponent);
        if (operation == "SLOPE") return slope;
        double intercept = Math.FusedMultiplyAdd(-slope, x.Mean(), y.Mean());
        if (operation == "INTERCEPT") return intercept;

        double correlation = ySquares.Value == 0 ? 1
            : Math.Clamp(cross.Value / Math.Sqrt(xSquares.Value) / Math.Sqrt(ySquares.Value), -1, 1);
        var result = BasicArray.CreatePrimitiveDefaultArray("Double", 3, span);
        result.AssignVmValueAt(0, VmValue.FromDouble(MathLibrary.Finite(slope)));
        result.AssignVmValueAt(1, VmValue.FromDouble(MathLibrary.Finite(intercept)));
        result.AssignVmValueAt(2, VmValue.FromDouble(correlation * correlation));
        return result;
    }
}
