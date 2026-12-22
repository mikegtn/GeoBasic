internal static partial class Benchmarks
{
    public static long IntegerArithmetic()
    {
        long state = 7;
        long total = 0;
        for (long i = 0; i < 10000; i++)
        {
            state = (state * 17 + i) % 65521;
            total += state;
        }
        return total;
    }
}
