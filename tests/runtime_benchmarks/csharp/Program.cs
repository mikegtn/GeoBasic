using System.Diagnostics;
using System.Globalization;

internal static class Program
{
    private static void Main(string[] args)
    {
        if (args.Length != 3)
            throw new ArgumentException("Expected benchmark, warm-up count and repetition count.");

        Func<long> work = args[0] switch
        {
            "integer_arithmetic" => Benchmarks.IntegerArithmetic,
            "string_operations" => Benchmarks.StringOperations,
            "string_split_join" => Benchmarks.StringSplitJoin,
            "array_fill_sum" => Benchmarks.ArrayFillSum,
            "list_append_lookup" => Benchmarks.ListAppendLookup,
            "dictionary_insert_lookup" => Benchmarks.DictionaryInsertLookup,
            "object_allocate" => Benchmarks.ObjectAllocate,
            "virtual_dispatch" => Benchmarks.VirtualDispatch,
            "complex_object_routine" => Benchmarks.ComplexObjectRoutine,
            _ => throw new ArgumentException($"Unknown benchmark {args[0]}.")
        };
        int warmups = int.Parse(args[1], CultureInfo.InvariantCulture);
        int repetitions = int.Parse(args[2], CultureInfo.InvariantCulture);
        long checksum = 0;
        for (int i = 0; i < warmups; i++)
            checksum = work();
        checksum = 0;
        var stopwatch = Stopwatch.StartNew();
        for (int i = 0; i < repetitions; i++)
            checksum += work();
        stopwatch.Stop();
        Console.WriteLine(checksum.ToString(CultureInfo.InvariantCulture));
        Console.WriteLine((stopwatch.Elapsed.TotalMilliseconds / repetitions).ToString("R", CultureInfo.InvariantCulture));
    }
}
