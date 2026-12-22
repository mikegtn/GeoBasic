internal static partial class Benchmarks
{
    private class AccumulatorBase
    {
        protected long seed;
        public long Value { get; set; }

        protected AccumulatorBase(long seed)
        {
            this.seed = seed;
            Value = seed % 7;
        }

        public virtual long Adjust(long input)
        {
            return (seed + input + Value) % 97;
        }

        public long Process(long batch)
        {
            long checksum = 0;
            for (long stepIndex = 0; stepIndex < 16; stepIndex++)
            {
                if ((stepIndex + batch) % 2 == 0)
                    Value = (Value + 3 + stepIndex) % 251;
                else
                    Value = (Value + batch + 1) % 251;
                long adjusted = Adjust((stepIndex + batch) % 19);
                Value = (Value + adjusted) % 251;
                checksum = checksum + adjusted + Value;
            }
            return checksum;
        }
    }

    private class AccumulatorA : AccumulatorBase
    {
        public AccumulatorA(long seed) : base(seed)
        {
        }

        public override long Adjust(long input)
        {
            return (seed * 2 + input + Value) % 97;
        }
    }

    private class AccumulatorB : AccumulatorBase
    {
        public AccumulatorB(long seed) : base(seed)
        {
        }

        public override long Adjust(long input)
        {
            return (seed + input * 2 + Value) % 97;
        }
    }

    public static long ComplexObjectRoutine()
    {
        var items = new AccumulatorBase[64];
        for (long i = 0; i < items.LongLength; i++)
        {
            if (i % 2 == 0)
                items[i] = new AccumulatorA(i + 5);
            else
                items[i] = new AccumulatorB(i + 5);
        }

        long checksum = 0;
        for (long roundIndex = 0; roundIndex < 8; roundIndex++)
        {
            for (long i = 0; i < items.LongLength; i++)
                checksum = checksum + items[i].Process((i + roundIndex) % 17);
        }
        return checksum;
    }
}
