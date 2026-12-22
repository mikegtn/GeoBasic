using GeoBasic.Core;

internal static class MathLibraryTests
{
    private static readonly SourceSpan Span = new(1, 1);

    internal static void Run()
    {
        Accuracy();
        Statistics();
        NumericListSnapshots();
        IntegerRankSelection();
        ErrorCases();
        ImportsAndBytecode();
    }

    private static object Invoke(string name, params object?[] values) =>
        MathLibrary.Invoke("Math." + name, values, Span);

    private static double Number(string name, params object?[] values) => (double)Invoke(name, values);

    private static BasicArray Integers(params long[] values) =>
        BasicArray.FromValues("Integer", values.Select(value => (object?)value).ToArray(), Span);

    private static BasicArray Doubles(params double[] values) =>
        BasicArray.FromValues("Double", values.Select(value => (object?)value).ToArray(), Span);

    private static void Near(double actual, double expected, double relativeTolerance = 2e-12)
    {
        if (actual == expected) return;
        double tolerance = Math.Max(double.Epsilon, Math.Abs(expected) * relativeTolerance);
        if (!double.IsFinite(actual) || Math.Abs(actual - expected) > tolerance)
            throw new InvalidOperationException($"Expected {expected:R}, received {actual:R}.");
    }

    private static void Equal(object expected, object actual)
    {
        if (!Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}, received {actual}.");
    }

    private static void Reject(Action action, string fragment = "")
    {
        try { action(); }
        catch (BasicException error) when (error.Message.Contains(fragment, StringComparison.OrdinalIgnoreCase)) { return; }
        throw new InvalidOperationException("Expected a catchable mathematics diagnostic.");
    }

    private static void Accuracy()
    {
        Near(Number("Pi"), Math.PI);
        Near(Number("Sqrt", 81L), 9);
        Near(Number("Abs", -3.5), 3.5);
        Near(Number("Floor", -2.5), -3);
        Near(Number("Ceiling", -2.5), -2);
        Near(Number("Round", 2.5), 2);
        Near(Number("Truncate", -2.5), -2);
        Near(Number("Min", 1L, 2.5), 1);
        Near(Number("Max", 1L, 2.5), 2.5);
        Near(Number("Sin", Math.PI / 6), 0.5);
        Near(Number("Atan2", 1L, 0L), Math.PI / 2);
        Near(Number("Hypot", 3e200, 4e200), 5e200);
        Near(Number("Root", -27L, 3L), -3);
        Near(Number("Expm1", 1e-14), 1.000000000000005e-14);
        Near(Number("Log1p", 1e-14), 9.99999999999995e-15);
        Near(Number("Gamma", 0.5), Math.Sqrt(Math.PI));
        Near(Number("Gamma", -0.5), -2 * Math.Sqrt(Math.PI));
        Near(Number("LogGamma", 10L), Math.Log(362880));
        Near(Number("Beta", 2L, 3L), 1d / 12);
        Near(Number("Erf", 1L), 0.8427007929497149);
        Near(Number("Erfc", 8L), 1.1224297172982928e-29);
        Near(Number("NormalPdf", 0L), 1 / Math.Sqrt(Math.Tau));
        Near(Number("NormalCdf", -10L), 7.61985302416047e-24);
        Near(Number("NormalCdf", 5L, 5L, 2L), 0.5);
        Near(Number("NormalQuantile", 0.975), 1.959963984540054);
        double tail = 1e-100;
        Near(Number("NormalCdf", Number("NormalQuantile", tail)), tail, 1e-11);
        Near(Number("StudentTPdf", 0L, 1L), 1 / Math.PI);
        Near(Number("StudentTCdf", 1L, 1L), 0.75);
        Near(Number("StudentTCdf", -1e200, 1L), 1e-200 / Math.PI);
        Near(Number("ChiSquarePdf", 0L, 2L), 0.5);
        Near(Number("ChiSquareCdf", 2L, 2L), 1 - Math.Exp(-1));
        Near(Number("BinomialPmf", 3L, 10L, 0.5), 120d / 1024);
        Near(Number("BinomialCdf", 3L, 10L, 0.5), 176d / 1024);
        Near(Number("BinomialPmf", 0L, 10L, 0L), 1);
        Near(Number("BinomialCdf", -1L, 10L, 0L), 0);
        Near(Number("BinomialCdf", 9L, 10L, 1L), 0);
        Near(Number("BinomialCdf", 0L, 2_000_000_000L, 1e-16), Math.Exp(-2e-7));
        Near(Number("PoissonPmf", 0L, 2L), Math.Exp(-2));
        Near(Number("PoissonCdf", 3L, 2L), Math.Exp(-2) * (1 + 2 + 2 + 4d / 3));
        Near(Number("PoissonCdf", 0L, 100L), Math.Exp(-100));
        Near(Number("PoissonPmf", 0L, 0L), 1);
        Equal(2432902008176640000L, Invoke("Factorial", 20L));
        Equal(7219428434016265740L, Invoke("Combinations", 66L, 33L));
        Equal(long.MaxValue, Invoke("Combinations", long.MaxValue, 1L));
        Equal(720L, Invoke("Permutations", 10L, 3L));
    }

    private static void Statistics()
    {
        var x = Integers(1, 2, 3, 4);
        var y = Doubles(3, 5, 7, 9);
        Near(Number("Sum", x), 10);
        Near(Number("Mean", x), 2.5);
        Near(Number("Median", x), 2.5);
        Near(Number("Minimum", x), 1);
        Near(Number("Maximum", x), 4);
        Near(Number("Variance", x), 5d / 3);
        Near(Number("PopulationVariance", x), 1.25);
        Near(Number("StdDev", x), Math.Sqrt(5d / 3));
        Near(Number("PopulationStdDev", x), Math.Sqrt(1.25));
        Near(Number("Skewness", x), 0);
        Near(Number("Kurtosis", x), -1.2);
        Near(Number("Quantile", x, 0.25), 1.75);
        Near(Number("Percentile", x, 75L), 3.25);
        Near(Number("GeometricMean", x), Math.Pow(24, 0.25));
        Near(Number("HarmonicMean", x), 1.92);
        Near(Number("Covariance", x, y), 10d / 3);
        Near(Number("PopulationCovariance", x, y), 2.5);
        Near(Number("Correlation", x, y), 1);
        Near(Number("Dot", x, y), 70);
        Near(Number("Slope", x, y), 2);
        Near(Number("Intercept", x, y), 1);
        var regression = (BasicArray)Invoke("LinearRegression", x, y);
        Near(regression.ReadDoubleAt(0), 2);
        Near(regression.ReadDoubleAt(1), 1);
        Near(regression.ReadDoubleAt(2), 1);
        // Test cancellation, native precision near the Integer limit, and scaled
        // moments that avoid overflow/underflow while keeping representable results.
        Near(Number("Sum", Doubles(1e16, 1, -1e16)), 1);
        Near(Number("Dot", Doubles(1e16, 1, -1e16), Doubles(1, 1, 1)), 1);
        Near(Number("Sum", Doubles(double.MaxValue, double.MaxValue, -double.MaxValue, -double.MaxValue, 1)), 1);
        Near(Number("Sum", Doubles(double.MaxValue, double.MaxValue, -double.MaxValue, -double.MaxValue, double.Epsilon)), double.Epsilon);
        Near(Number("Mean", Doubles(double.MaxValue, double.MaxValue)), double.MaxValue);
        Near(Number("Dot", Integers(long.MaxValue, long.MaxValue - 1), Integers(1, -1)), 1);
        Near(Number("Dot", Integers(long.MaxValue, long.MaxValue - 1), Doubles(1, -1)), 1);
        Near(Number("Median", Integers(long.MinValue, long.MaxValue)), -0.5);
        Near(Number("Variance", Integers(long.MaxValue - 2, long.MaxValue - 1, long.MaxValue)), 1);
        Near(Number("Variance", Doubles(1e16, 1e16 + 2, 1e16 + 4)), 4);
        Near(Number("StdDev", Doubles(1e-200, 2e-200, 3e-200)), 1e-200);
        Near(Number("StdDev", Doubles(-1e308, 1e308)), Math.Sqrt(2) * 1e308);
        Near(Number("Sum", Integers()), 0);
        // A large compact array follows the same numeric path and is never sorted
        // in place by median or quantile operations.
        var large = BasicArray.CreatePrimitiveDefaultArray("Integer", 100_000, Span);
        for (int i = 0; i < large.Length; i++) large.WriteIntegerAt(i, large.Length - i);
        Near(Number("Mean", large), 50_000.5);
        Near(Number("Median", large), 50_000.5);
        Equal(100_000L, large.ReadIntegerAt(0));
    }

    private static void NumericListSnapshots()
    {
        var integers = new BasicList("Integer");
        integers.AddInteger(long.MaxValue, Span);
        integers.AddInteger(long.MaxValue - 2, Span);
        Near(Number("Variance", integers), 2);
        Number("Median", integers);
        Equal(long.MaxValue, integers.ReadInteger(0, Span));
        integers.ElementAt(0, Span).AssignVmValue(VmValue.FromInteger(2));
        Equal(2L, integers.ReadInteger(0, Span));
        Near(Number("Minimum", integers), 2);

        var doubles = new BasicList("Double");
        doubles.AddInteger(1, Span);
        doubles.Invoke("Add", [3.0], Span);
        Near(Number("Mean", doubles), 2);
        doubles.ElementAt(0, Span).AssignVmValue(VmValue.FromDouble(double.NaN));
        Reject(() => Number("Mean", doubles), "finite numeric domain");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            MathLibrary.Invoke("Math.Sum", [integers], Span, cancelled.Token);
            throw new InvalidOperationException("Cancelled statistics call succeeded.");
        }
        catch (OperationCanceledException) { }

        // Integer aggregates only need the total and count. They should not
        // allocate storage proportional to the observation count.
        const int count = 4096;
        var sample = new BasicList("Integer");
        for (int i = 0; i < count; i++) sample.AddInteger(i, Span);
        Number("Sum", sample);
        long before = GC.GetAllocatedBytesForCurrentThread();
        double sum = Number("Sum", sample);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Near(sum, (long)count * (count - 1) / 2);
        if (allocated > 4096)
            throw new InvalidOperationException($"Integer list aggregate allocated {allocated} bytes for {count} observations.");

        var extremes = new BasicList("Integer");
        extremes.AddInteger(long.MaxValue, Span);
        extremes.AddInteger(long.MaxValue, Span);
        extremes.AddInteger(long.MinValue, Span);
        extremes.AddInteger(long.MinValue, Span);
        extremes.ElementAt(0, Span).AssignVmValue(VmValue.FromInteger(long.MaxValue));
        Near(Number("Sum", extremes), -2);
        Near(Number("Mean", extremes), -.5);
        var extremeArray = Integers(long.MaxValue, long.MaxValue, long.MinValue, long.MinValue);
        Near(Number("Sum", extremeArray), -2);
        Near(Number("Mean", extremeArray), -.5);
        Near(Number("Sum", new BasicList("Integer")), 0);
        Reject(() => Number("Mean", new BasicList("Integer")), "At least 1");
    }

    private static void IntegerRankSelection()
    {
        var random = new Random(4921);
        long[][] samples =
        [
            Enumerable.Range(-500, 1001).Select(value => (long)value).ToArray(),
            Enumerable.Range(-500, 1000).Reverse().Select(value => (long)value).ToArray(),
            Enumerable.Repeat(17L, 997).ToArray(),
            Enumerable.Range(0, 2000).Select(_ => (long)random.Next(-100, 101)).ToArray(),
            Enumerable.Range(0, 2048).Select(value => (long)Math.Min(value, 2048 - value)).ToArray(),
            Enumerable.Range(0, 1024).Select(value => (long)(value % 2 == 0 ? value : -value)).ToArray(),
        ];
        foreach (var sample in samples)
        {
            var input = Integers(sample);
            long[] sorted = sample.Order().ToArray();
            foreach (double probability in new[] { 0d, .001, .15, .25, .5, .73, .999, 1d })
            {
                double rank = (sample.Length - 1) * probability;
                int lower = (int)Math.Floor(rank), upper = (int)Math.Ceiling(rank);
                double expected = sorted[lower] + (sorted[upper] - sorted[lower]) * (rank - lower);
                double actual = Number("Quantile", input, probability);
                if (Math.Abs(actual - expected) > 1e-10)
                    throw new InvalidOperationException($"Expected rank {expected:R}, received {actual:R}.");
            }
            for (int i = 0; i < sample.Length; i++) Equal(sample[i], input.ReadIntegerAt(i));
        }

        var extremes = Integers(long.MinValue, long.MaxValue);
        Equal(-.5, Number("Median", extremes));
        Equal((double)long.MinValue, Number("Quantile", extremes, 0d));
        Equal((double)long.MaxValue, Number("Quantile", extremes, 1d));
        Equal(-.5, Number("Median", Integers(long.MaxValue, long.MinValue, long.MaxValue, long.MinValue)));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try
        {
            MathLibrary.Invoke("Math.Median", [Integers(samples[3])], Span, cancellation.Token);
            throw new InvalidOperationException("Cancelled median call succeeded.");
        }
        catch (OperationCanceledException) { }
    }

    private static void ErrorCases()
    {
        Reject(() => Invoke("Log", -1L));
        Reject(() => Invoke("Sqrt", -1L));
        Reject(() => Invoke("Root", 1L, 0L));
        Reject(() => Invoke("Factorial", 21L));
        Reject(() => Invoke("Combinations", 67L, 33L));
        Reject(() => Invoke("Variance", Integers(1)));
        Reject(() => Invoke("Mean", Integers()));
        Reject(() => Invoke("Mean", new object?[] { null }));
        Reject(() => Invoke("Mean", Doubles(1, double.NaN)));
        Reject(() => Invoke("Quantile", Integers(1, 2), 1.1));
        Reject(() => Invoke("GeometricMean", Integers(1, 0)));
        Reject(() => Invoke("Correlation", Integers(1, 1), Integers(2, 3)));
        Reject(() => Invoke("Covariance", Integers(1, 2), Integers(3, 4, 5)));
        Reject(() => Invoke("NormalQuantile", 0L));
        Reject(() => Invoke("NormalPdf", 1L, 0L, 0L));
        Reject(() => Invoke("Gamma", -1L));
        Reject(() => Invoke("LogGamma", -0.5));
        Reject(() => Invoke("ChiSquareCdf", 1L, 0L));
        Reject(() => Invoke("BinomialPmf", 1L, 3L, 2L));
        Reject(() => Invoke("PoissonPmf", 1L, -1L));
    }

    private static void ImportsAndBytecode()
    {
        Reject(() => BasicEngine.Check("Print Math.Cos(0)"));
        Reject(() => BasicEngine.Check("Import Math\nPrint Cos(0)"));
        Reject(() => BasicEngine.Check("Import Math\nPrint Math.Mean(\"text\")"));
        Reject(() => BasicEngine.Check("Import Math\nPrint Math.Sin(1, 2)"));
        var directory = Directory.CreateTempSubdirectory("geobasic-math-");
        try
        {
            string module = Path.Combine(directory.FullName, "Summary.bas");
            File.WriteAllText(module, """
                Module Summary
                Import Math
                Function Centre(values As Integer[]) As Double
                    Return Math.Mean(values)
                End Function
                End Module
                """);
            BasicEngine.CompileFile(module, Path.ChangeExtension(module, ".blc"));
            File.Delete(module);
            string source = Path.Combine(directory.FullName, "test.bas");
            File.WriteAllText(source, """
                Import Math
                Import Summary
                Dim values = New Integer[4]
                values[0] = 1
                values[1] = 2
                values[2] = 3
                values[3] = 4
                Dim observations = New List(Of Double)()
                observations.Add(1.0)
                observations.Add(3.0)
                Dim arithmetic As Double = Math.Mean(observations)
                Print arithmetic
                Print Summary.Centre(values)
                Transaction
                    Print Math.Factorial(5)
                    Print Math.Variance(values) > 1
                End Transaction
                Try
                    Print Math.Log(-1)
                Catch error
                    Print "domain error"
                End Try
                Print Math.NormalCdf(0)
                """);
            string compiled = Path.ChangeExtension(source, ".blc");
            BasicEngine.CompileFile(source, compiled);
            foreach (string entry in new[] { source, compiled })
            {
                using var output = new StringWriter();
                BasicEngine.RunFile(entry, output);
                string text = output.ToString().ReplaceLineEndings("\n");
                Equal("2\n2.5\n120\nTrue\ndomain error\n0.5\n", text);
            }
        }
        finally { directory.Delete(recursive: true); }
    }
}
