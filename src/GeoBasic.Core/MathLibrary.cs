#if !GEOBASIC_BROWSER
using System.Numerics;
using MathNet.Numerics;
using MathNet.Numerics.Distributions;
#endif

namespace GeoBasic.Core;

/// <summary>Optional native mathematics and statistics module.</summary>
internal static class MathLibrary
{
    private const string Prefix = "Math.";
    private const string Number = "Number";
    private const string Sample = "numeric array or List";
    private sealed record Signature(string Result, params string[] Parameters);
    private static readonly Dictionary<string, Signature[]> Signatures = new(StringComparer.OrdinalIgnoreCase);

    static MathLibrary()
    {
        Register("Pi E Tau", "Double");
        Register("Sqrt Abs Floor Ceiling Round Truncate Sin Cos Tan Asin Acos Atan Sinh Cosh Tanh Exp Expm1 Log Log1p Log10 Log2 Erf Erfc Gamma LogGamma Degrees Radians",
            "Double", Number);
        Register("Min Max Atan2 Hypot Pow Beta", "Double", Number, Number);
        Register("Root", "Double", Number, "Integer");
        Register("Clamp", "Double", Number, Number, Number);
        Register("Sum Mean Median Minimum Maximum Variance PopulationVariance StdDev PopulationStdDev Skewness Kurtosis GeometricMean HarmonicMean",
            "Double", Sample);
        Register("Quantile Percentile", "Double", Sample, Number);
        Register("Covariance PopulationCovariance Correlation Dot Slope Intercept", "Double", Sample, Sample);
        Register("LinearRegression", "Double[]", Sample, Sample);
        Register("Factorial", "Integer", "Integer");
        Register("Permutations Combinations", "Integer", "Integer", "Integer");
        Register("NormalPdf NormalCdf NormalQuantile", "Double", Number);
        Register("NormalPdf NormalCdf NormalQuantile", "Double", Number, Number, Number);
        Register("StudentTPdf StudentTCdf ChiSquarePdf ChiSquareCdf", "Double", Number, Number);
        Register("BinomialPmf BinomialCdf", "Double", "Integer", "Integer", Number);
        Register("PoissonPmf PoissonCdf", "Double", "Integer", Number);
    }

    private static void Register(string names, string result, params string[] parameters)
    {
        foreach (string routine in names.Split(' '))
        {
            string name = Prefix + routine;
            var signature = new Signature(result, parameters);
            Signatures[name] = Signatures.TryGetValue(name, out var overloads) ? [.. overloads, signature] : [signature];
        }
    }

    internal static bool IsBuiltIn(string name) => Signatures.ContainsKey(name);

    internal static string CheckCall(string name, IReadOnlyList<string> argumentTypes, SourceSpan span)
    {
        var overloads = Signatures[name];
        foreach (var signature in overloads)
        {
            if (argumentTypes.Count == signature.Parameters.Length &&
                signature.Parameters.Zip(argumentTypes).All(pair => Matches(pair.First, pair.Second)))
                return signature.Result;
        }

        string expected = string.Join(" or ", overloads.Select(overload =>
            $"({string.Join(", ", overload.Parameters)})"));
        throw new BasicException(span, $"'{name}' expects {expected}, but received ({string.Join(", ", argumentTypes)}).");
    }

    private static bool Matches(string expected, string actual) => expected switch
    {
        Number => actual is "Integer" or "Double",
        Sample => actual is "Integer[]" or "Double[]" or "List(Of Integer)" or "List(Of Double)",
        _ => expected == actual
    };

#if !GEOBASIC_BROWSER
    internal static object Invoke(string name, IReadOnlyList<object?> arguments, SourceSpan span,
        CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            string operation = name[Prefix.Length..].ToUpperInvariant();
            var signature = Signatures[name][0];
            if (signature.Parameters.Length > 0 && signature.Parameters[0] == Sample)
            {
                var result = MathStatistics.Calculate(operation, arguments, span, cancellationToken);
                return result is double value ? Finite(value) : result;
            }

            if (signature.Result == "Integer")
                return Count(operation, (long)arguments[0]!, arguments.Count == 2 ? (long)arguments[1]! : 0);

            double NumberAt(int index) => Numeric(arguments[index]);
            return Finite(operation switch
            {
                "PI" => Math.PI,
                "E" => Math.E,
                "TAU" => Math.Tau,
                "SQRT" => Math.Sqrt(NumberAt(0)),
                "ABS" => Math.Abs(NumberAt(0)),
                "FLOOR" => Math.Floor(NumberAt(0)),
                "CEILING" => Math.Ceiling(NumberAt(0)),
                "ROUND" => Math.Round(NumberAt(0), MidpointRounding.ToEven),
                "TRUNCATE" => Math.Truncate(NumberAt(0)),
                "MIN" => Math.Min(NumberAt(0), NumberAt(1)),
                "MAX" => Math.Max(NumberAt(0), NumberAt(1)),
                "SIN" => Math.Sin(NumberAt(0)),
                "COS" => Math.Cos(NumberAt(0)),
                "TAN" => Math.Tan(NumberAt(0)),
                "ASIN" => Math.Asin(NumberAt(0)),
                "ACOS" => Math.Acos(NumberAt(0)),
                "ATAN" => Math.Atan(NumberAt(0)),
                "ATAN2" => Math.Atan2(NumberAt(0), NumberAt(1)),
                "SINH" => Math.Sinh(NumberAt(0)),
                "COSH" => Math.Cosh(NumberAt(0)),
                "TANH" => Math.Tanh(NumberAt(0)),
                "EXP" => Math.Exp(NumberAt(0)),
                "EXPM1" => SpecialFunctions.Expm1(NumberAt(0)),
                "LOG" => Math.Log(NumberAt(0)),
                "LOG1P" => SpecialFunctions.Log1p(NumberAt(0)),
                "LOG10" => Math.Log10(NumberAt(0)),
                "LOG2" => Math.Log2(NumberAt(0)),
                "HYPOT" => double.Hypot(NumberAt(0), NumberAt(1)),
                "POW" => Math.Pow(NumberAt(0), NumberAt(1)),
                "ROOT" => Root(NumberAt(0), (long)arguments[1]!),
                "CLAMP" => Math.Clamp(NumberAt(0), NumberAt(1), NumberAt(2)),
                "DEGREES" => NumberAt(0) * (180 / Math.PI),
                "RADIANS" => NumberAt(0) * (Math.PI / 180),
                "ERF" => SpecialFunctions.Erf(NumberAt(0)),
                "ERFC" => SpecialFunctions.Erfc(NumberAt(0)),
                "GAMMA" => GammaValue(NumberAt(0)),
                "LOGGAMMA" => SpecialFunctions.GammaLn(Positive(NumberAt(0), "Gamma argument")),
                "BETA" => BetaValue(NumberAt(0), NumberAt(1)),
                "NORMALPDF" or "NORMALCDF" or "NORMALQUANTILE" =>
                    NormalValue(operation, NumberAt(0), arguments.Count == 3 ? NumberAt(1) : 0,
                        arguments.Count == 3 ? NumberAt(2) : 1),
                "STUDENTTPDF" or "STUDENTTCDF" => StudentValue(operation, NumberAt(0), NumberAt(1)),
                "CHISQUAREPDF" or "CHISQUARECDF" => ChiSquareValue(operation, NumberAt(0), NumberAt(1)),
                "BINOMIALPMF" or "BINOMIALCDF" => BinomialValue(operation, (long)arguments[0]!,
                    (long)arguments[1]!, NumberAt(2)),
                "POISSONPMF" or "POISSONCDF" => PoissonValue(operation, (long)arguments[0]!, NumberAt(1)),
                _ => throw new InvalidOperationException($"Unknown mathematics routine '{name}'.")
            });
        }
        catch (Exception error) when (error is ArithmeticException or ArgumentException)
        {
            throw new BasicException(span, $"'{name}': {error.Message}");
        }
    }

    internal static double Numeric(object? value) => value switch
    {
        long integer => integer,
        double number => Finite(number),
        _ => throw new ArgumentException("A finite number is required.")
    };

    internal static double Finite(double value) => double.IsFinite(value)
        ? value : throw new ArithmeticException("The result or argument is outside the finite numeric domain.");

    private static double Positive(double value, string parameter) => value > 0
        ? value : throw new ArgumentException($"{parameter} must be positive.");

    private static double Probability(double value) => value is >= 0 and <= 1
        ? value : throw new ArgumentException("Probability must be between 0 and 1.");

    private static double Root(double value, long n)
    {
        if (n is < 1 or > int.MaxValue)
            throw new ArgumentException("The root degree must be between 1 and 2147483647.");
        return double.RootN(value, (int)n);
    }

    private static long Count(string operation, long n, long k)
    {
        if (n < 0 || k < 0 || k > n)
            throw new ArgumentException("Counting arguments must satisfy 0 <= k <= n.");

        if (operation == "COMBINATIONS")
        {
            k = Math.Min(k, n - k);
            // The result grows monotonically as this product is built. Reject at the
            // first overflow, even for huge arguments; BigInteger prevents transient overflow.
            BigInteger result = 1;
            for (long i = 1; i <= k; i++)
            {
                result = result * (n - k + i) / i;
                if (result > long.MaxValue)
                    throw new OverflowException("The count exceeds the Integer range.");
            }
            return (long)result;
        }

        if (operation == "FACTORIAL")
            k = n;
        long count = 1;
        for (long i = 0; i < k; i++)
            count = checked(count * (n - i));
        return count;
    }

    private static double GammaValue(double value)
    {
        if (value <= 0 && value == Math.Truncate(value))
            throw new ArgumentException("Gamma has poles at the non-positive integers.");
        return value >= 100 ? Math.Exp(SpecialFunctions.GammaLn(value)) : SpecialFunctions.Gamma(value);
    }

    private static double BetaValue(double a, double b) =>
        SpecialFunctions.Beta(Positive(a, "First beta argument"), Positive(b, "Second beta argument"));

    private static double Standardise(double value, double mean, double deviation)
    {
        double difference = value - mean;
        return double.IsFinite(difference) ? difference / deviation : value / deviation - mean / deviation;
    }

    private static double NormalValue(string operation, double value, double mean, double deviation)
    {
        Positive(deviation, "Standard deviation");
        if (operation == "NORMALQUANTILE")
        {
            if (Probability(value) is 0 or 1)
                throw new ArgumentException("A finite normal quantile requires a probability strictly between 0 and 1.");
            // Use the smaller tail directly so probabilities close to zero retain accuracy.
            double z = value <= 0.5
                ? -Math.Sqrt(2) * SpecialFunctions.ErfcInv(2 * value)
                : Math.Sqrt(2) * SpecialFunctions.ErfcInv(2 * (1 - value));
            return Math.FusedMultiplyAdd(z, deviation, mean);
        }

        double x = Standardise(value, mean, deviation);
        return operation == "NORMALCDF"
            ? SpecialFunctions.Erfc(-x / Math.Sqrt(2)) / 2
            : Math.Exp(-0.5 * x * x - Math.Log(deviation) - 0.5 * Math.Log(Math.Tau));
    }

    private static double DegreesOfFreedom(double value)
    {
        Positive(value, "Degrees of freedom");
        if (value > int.MaxValue)
            throw new ArgumentException("Degrees of freedom cannot exceed 2147483647.");
        return value;
    }

    private static double StudentValue(string operation, double value, double degrees)
    {
        DegreesOfFreedom(degrees);
        if (operation == "STUDENTTCDF" && degrees == 1)
            return Math.Atan2(1, -value) / Math.PI;
        if (operation == "STUDENTTCDF" && Math.Abs(value) > 1e150)
        {
            // In this tail t*t may overflow before the regularized-beta
            // calculation. Its argument h=d/(d+t*t) is extremely small,
            // so the leading incomplete-beta term is accurate in log space.
            double half = degrees / 2;
            Positive(half, "Half the degrees of freedom");
            double logH = Math.Log(degrees) - 2 * Math.Log(Math.Abs(value));
            double probability = Math.Exp(half * logH - Math.Log(half) - SpecialFunctions.BetaLn(half, 0.5) - Math.Log(2));
            return value < 0 ? probability : 1 - probability;
        }
        return operation == "STUDENTTPDF" ? StudentT.PDF(0, 1, degrees, value) : StudentT.CDF(0, 1, degrees, value);
    }

    private static double ChiSquareValue(string operation, double value, double degrees)
    {
        DegreesOfFreedom(degrees);
        if (value < 0 || value == 0 && operation == "CHISQUARECDF")
            return 0;
        if (value == 0 && degrees == 2)
            return 0.5;
        return operation == "CHISQUAREPDF" ? ChiSquared.PDF(degrees, value) : ChiSquared.CDF(degrees, value);
    }

    private static double BinomialValue(string operation, long k, long n, double probability)
    {
        if (n < 0 || n > int.MaxValue)
            throw new ArgumentException("Number of trials must be between 0 and 2147483647.");
        Probability(probability);
        if (k < 0)
            return 0;
        if (operation == "BINOMIALCDF")
        {
            if (k >= n || probability == 0) return 1;
            if (probability == 1) return 0;
            if (k == 0) return Math.Exp(n * SpecialFunctions.Log1p(-probability));
            return Binomial.CDF(probability, (int)n, k);
        }
        if (k > n) return 0;
        if (probability == 0) return k == 0 ? 1 : 0;
        if (probability == 1) return k == n ? 1 : 0;
        if (k == 0) return Math.Exp(n * SpecialFunctions.Log1p(-probability));
        if (k == n) return Math.Exp(n * Math.Log(probability));
        return Binomial.PMF(probability, (int)n, (int)k);
    }

    private static double PoissonValue(string operation, long k, double rate)
    {
        if (rate < 0 || rate > int.MaxValue || k > int.MaxValue)
            throw new ArgumentException("Poisson rate and count cannot exceed 2147483647, and the rate cannot be negative.");
        if (k < 0) return 0;
        if (rate == 0) return k == 0 || operation == "POISSONCDF" ? 1 : 0;
        // The upper regularized gamma is the Poisson CDF. Evaluating it
        // directly preserves low-tail probabilities that 1-P would cancel.
        return operation == "POISSONPMF" ? Poisson.PMF(rate, (int)k) : SpecialFunctions.GammaUpperRegularized(k + 1d, rate);
    }
#endif
}
