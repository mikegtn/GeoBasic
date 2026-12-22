internal static partial class Benchmarks
{
    private class CounterItem
    {
        private long identifier;
        public long Value { get; set; }

        public CounterItem(long identifier)
        {
            this.identifier = identifier;
            Value = identifier * 3;
        }

        public void Add(long delta)
        {
            Value += delta;
        }

        public long Score(long weight)
        {
            return identifier * weight + Value;
        }
    }

    public static long ObjectAllocate()
    {
        var items = new CounterItem[800];
        for (long i = 0; i < items.LongLength; i++)
            items[i] = new CounterItem(i);

        long checksum = 0;
        for (long i = 0; i < items.LongLength; i++)
        {
            var item = items[i];
            item.Add(i % 7);
            item.Value += 1;
            checksum = checksum + item.Score(2) + item.Value;
        }
        return checksum;
    }

    private class DispatchBase
    {
        protected long initialValue;
        public long Adjustment { get; set; }

        protected DispatchBase(long initialValue)
        {
            this.initialValue = initialValue;
            Adjustment = initialValue % 7;
        }

        public virtual long Compute(long value)
        {
            return initialValue + value + Adjustment;
        }
    }

    private class DispatchA : DispatchBase
    {
        public DispatchA(long initialValue) : base(initialValue)
        {
        }

        public override long Compute(long value)
        {
            return initialValue + value * 2 + Adjustment;
        }
    }

    private class DispatchB : DispatchBase
    {
        public DispatchB(long initialValue) : base(initialValue)
        {
        }

        public override long Compute(long value)
        {
            return initialValue * 2 + value + Adjustment;
        }
    }

    public static long VirtualDispatch()
    {
        var items = new DispatchBase[96];
        for (long i = 0; i < items.LongLength; i++)
        {
            if (i % 2 == 0)
                items[i] = new DispatchA(i + 5);
            else
                items[i] = new DispatchB(i + 5);
        }

        long checksum = 0;
        for (long roundIndex = 0; roundIndex < 40; roundIndex++)
        {
            for (long i = 0; i < items.LongLength; i++)
            {
                var item = items[i];
                item.Adjustment = (item.Adjustment + roundIndex) % 17;
                checksum += item.Compute((i + roundIndex) % 19);
            }
        }
        return checksum;
    }
}
