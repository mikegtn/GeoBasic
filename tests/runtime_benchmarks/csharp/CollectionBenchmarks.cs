internal static partial class Benchmarks
{
    public static long ArrayFillSum()
    {
        const long size = 4096;
        var values = new long[size];
        checked
        {
            for (long i = 0; i < size; i++)
                values[i] = i * 3 + 1;
            for (long i = 0; i < size; i++)
                values[i] = values[i] + 2;
            long total = 0;
            for (long i = 0; i < size; i++)
                total = total + values[i];
            return total;
        }
    }

    public static long ListAppendLookup()
    {
        const long size = 4096;
        var values = new List<long>();
        checked
        {
            for (long i = 0; i < size; i++)
                values.Add(i * 3 + 1);
            for (long i = 0; i < size; i++)
                values[(int)i] = values[(int)i] + 2;
            long total = 0;
            for (long i = 0; i < size; i++)
                total = total + values[(int)i];
            return total;
        }
    }

    public static long DictionaryInsertLookup()
    {
        const long size = 4096;
        var values = new Dictionary<long, long>();
        checked
        {
            for (long i = 0; i < size; i++)
                values.Add(i, i * 3 + 1);
            for (long i = 0; i < size; i++)
                values[i] = values[i] + 2;
            long total = 0;
            for (long i = 0; i < size; i++)
                total = total + values[i];
            return total;
        }
    }
}
