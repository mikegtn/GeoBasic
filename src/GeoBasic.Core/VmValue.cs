namespace GeoBasic.Core;

internal enum VmValueKind { Reference, Integer, Boolean, Double, ArrayAddress, DictionaryIntegerAddress, CollectionMethod, ObjectMethod, ObjectFieldAddress }

internal enum VmBinaryOperator
{
    Unknown, Equal, NotEqual, LessThan, LessThanOrEqual, GreaterThan, GreaterThanOrEqual,
    Add, Subtract, Multiply, Divide, IntegerDivide, Remainder, Concatenate
}

/// <summary>Operand value with scalars stored directly and other values represented by references.</summary>
internal readonly struct VmValue
{
    private readonly object? reference;
    private readonly long bits;

    private VmValue(VmValueKind kind, long bits, object? reference = null)
    {
        Kind = kind;
        this.bits = bits;
        this.reference = reference;
    }

    public VmValueKind Kind { get; }
    public long IntegerValue => bits;
    public bool BooleanValue => bits != 0;
    public double DoubleValue => BitConverter.Int64BitsToDouble(bits);
    internal long PrimitiveBits => bits;

    public static VmValue FromInteger(long value) => new(VmValueKind.Integer, value);
    public static VmValue FromBoolean(bool value) => new(VmValueKind.Boolean, value ? 1 : 0);
    public static VmValue FromDouble(double value) => new(VmValueKind.Double, BitConverter.DoubleToInt64Bits(value));
    internal static VmValue FromPrimitiveBits(VmValueKind kind, long value) => new(kind, value);

    // An lvalue is checked and captured before its right-hand side runs. Keep
    // the array identity and element index without allocating a Cell wrapper.
    internal static VmValue FromArrayAddress(BasicArray array, int index) =>
        new(VmValueKind.ArrayAddress, index, array);

    internal bool TryStoreArrayAddress(VmValue value)
    {
        if (Kind != VmValueKind.ArrayAddress)
            return false;
        ((BasicArray)reference!).AssignVmValueAt((int)bits, value);
        return true;
    }

    // Like an array address, capture a normalized key before evaluating the RHS.
    // A dictionary assignment may insert a key, so store through the dictionary,
    // even when the key happened to exist when the address was evaluated.
    internal static VmValue FromDictionaryIntegerAddress(BasicDictionary dictionary, long key) =>
        new(VmValueKind.DictionaryIntegerAddress, key, dictionary);

    internal bool TryStoreDictionaryIntegerAddress(VmValue value, SourceSpan span)
    {
        if (Kind != VmValueKind.DictionaryIntegerAddress)
            return false;
        ((BasicDictionary)reference!).SetVmValue(FromInteger(bits), value, span);
        return true;
    }

    // Capture the receiver and its fixed storage slot before evaluating the RHS.
    internal static VmValue FromObjectFieldAddress(Interpreter.ObjectInstance instance, int slot) =>
        new(VmValueKind.ObjectFieldAddress, slot, instance);

    internal bool TryStoreObjectFieldAddress(VmValue value)
    {
        if (Kind != VmValueKind.ObjectFieldAddress)
            return false;
        ((Interpreter.ObjectInstance)reference!).AssignFieldVm((int)bits, value);
        return true;
    }

    internal static VmValue FromCollectionMethod(object receiver, CollectionMethod method) =>
        new(VmValueKind.CollectionMethod, (int)method, receiver);

    internal bool TryGetCollectionMethod(out object? receiver, out CollectionMethod method)
    {
        receiver = Kind == VmValueKind.CollectionMethod ? reference : null;
        method = (CollectionMethod)bits;
        return receiver is not null;
    }

    // The object layout owns an immutable dispatch table. Capture the receiver
    // and the resolved slot before arguments are evaluated, without allocating
    // a call descriptor for each invocation.
    internal static VmValue FromObjectMethod(object receiver, int slot) =>
        new(VmValueKind.ObjectMethod, slot, receiver);

    internal bool TryGetObjectMethod(out object? receiver, out int slot)
    {
        receiver = Kind == VmValueKind.ObjectMethod ? reference : null;
        slot = (int)bits;
        return receiver is not null;
    }

    public static VmValue FromObject(object? value) => value switch
    {
        long integer => FromInteger(integer),
        bool boolean => FromBoolean(boolean),
        double number => FromDouble(number),
        _ => new VmValue(VmValueKind.Reference, 0, value)
    };

    public object? ToObject() => Kind switch
    {
        VmValueKind.Integer => IntegerValue,
        VmValueKind.Boolean => BooleanValue,
        VmValueKind.Double => DoubleValue,
        VmValueKind.ArrayAddress => throw new InvalidOperationException("An array address cannot be used as a value."),
        VmValueKind.DictionaryIntegerAddress => throw new InvalidOperationException("A dictionary address cannot be used as a value."),
        VmValueKind.ObjectFieldAddress => throw new InvalidOperationException("An object field address cannot be used as a value."),
        VmValueKind.CollectionMethod => throw new InvalidOperationException("A prepared collection method cannot be used as a value."),
        VmValueKind.ObjectMethod => throw new InvalidOperationException("A prepared object method cannot be used as a value."),
        _ => reference
    };

    public VmValue Copy() => reference is BasicRecord record
        ? new VmValue(VmValueKind.Reference, 0, record.Copy())
        : this;

    public static VmBinaryOperator DecodeBinary(string operation) => operation switch
    {
        "=" => VmBinaryOperator.Equal,
        "<>" => VmBinaryOperator.NotEqual,
        "<" => VmBinaryOperator.LessThan,
        "<=" => VmBinaryOperator.LessThanOrEqual,
        ">" => VmBinaryOperator.GreaterThan,
        ">=" => VmBinaryOperator.GreaterThanOrEqual,
        "+" => VmBinaryOperator.Add,
        "-" => VmBinaryOperator.Subtract,
        "*" => VmBinaryOperator.Multiply,
        "/" => VmBinaryOperator.Divide,
        "\\" => VmBinaryOperator.IntegerDivide,
        "MOD" => VmBinaryOperator.Remainder,
        "&" => VmBinaryOperator.Concatenate,
        _ => VmBinaryOperator.Unknown
    };

    public static bool TryBinary(VmBinaryOperator op, VmValue left, VmValue right, out VmValue result)
    {
        if (left.Kind == VmValueKind.Integer && right.Kind == VmValueKind.Integer)
        {
            long a = left.IntegerValue;
            long b = right.IntegerValue;
            switch (op)
            {
                case VmBinaryOperator.Equal:
                    result = FromBoolean(a == b);
                    return true;
                case VmBinaryOperator.NotEqual:
                    result = FromBoolean(a != b);
                    return true;
                case VmBinaryOperator.LessThan:
                    result = FromBoolean(a < b);
                    return true;
                case VmBinaryOperator.LessThanOrEqual:
                    result = FromBoolean(a <= b);
                    return true;
                case VmBinaryOperator.GreaterThan:
                    result = FromBoolean(a > b);
                    return true;
                case VmBinaryOperator.GreaterThanOrEqual:
                    result = FromBoolean(a >= b);
                    return true;
                case VmBinaryOperator.Add:
                    result = FromInteger(checked(a + b));
                    return true;
                case VmBinaryOperator.Subtract:
                    result = FromInteger(checked(a - b));
                    return true;
                case VmBinaryOperator.Multiply:
                    result = FromInteger(checked(a * b));
                    return true;
                case VmBinaryOperator.IntegerDivide:
                    result = FromInteger(checked(a / b));
                    return true;
                case VmBinaryOperator.Remainder:
                    result = FromInteger(b == -1 ? 0L : a % b);
                    return true;
            }
        }

        if (left.Kind is VmValueKind.Integer or VmValueKind.Double &&
            right.Kind is VmValueKind.Integer or VmValueKind.Double)
        {
            double a = left.Kind == VmValueKind.Integer ? left.IntegerValue : left.DoubleValue;
            double b = right.Kind == VmValueKind.Integer ? right.IntegerValue : right.DoubleValue;
            switch (op)
            {
                case VmBinaryOperator.Equal:
                    result = FromBoolean(a == b);
                    return true;
                case VmBinaryOperator.NotEqual:
                    result = FromBoolean(a != b);
                    return true;
                case VmBinaryOperator.LessThan:
                    result = FromBoolean(a < b);
                    return true;
                case VmBinaryOperator.LessThanOrEqual:
                    result = FromBoolean(a <= b);
                    return true;
                case VmBinaryOperator.GreaterThan:
                    result = FromBoolean(a > b);
                    return true;
                case VmBinaryOperator.GreaterThanOrEqual:
                    result = FromBoolean(a >= b);
                    return true;
                case VmBinaryOperator.Add:
                    result = FromDouble(a + b);
                    return true;
                case VmBinaryOperator.Subtract:
                    result = FromDouble(a - b);
                    return true;
                case VmBinaryOperator.Multiply:
                    result = FromDouble(a * b);
                    return true;
                case VmBinaryOperator.Divide:
                    if (b == 0)
                        throw new DivideByZeroException();
                    result = FromDouble(a / b);
                    return true;
            }
        }

        if (left.Kind == VmValueKind.Boolean && right.Kind == VmValueKind.Boolean)
        {
            if (op == VmBinaryOperator.Equal)
            {
                result = FromBoolean(left.BooleanValue == right.BooleanValue);
                return true;
            }
            if (op == VmBinaryOperator.NotEqual)
            {
                result = FromBoolean(left.BooleanValue != right.BooleanValue);
                return true;
            }
        }

        if (left.reference is string first && right.reference is string second)
        {
            switch (op)
            {
                case VmBinaryOperator.Equal:
                    result = FromBoolean(string.Equals(first, second, StringComparison.Ordinal));
                    return true;
                case VmBinaryOperator.NotEqual:
                    result = FromBoolean(!string.Equals(first, second, StringComparison.Ordinal));
                    return true;
                case VmBinaryOperator.LessThan:
                    result = FromBoolean(string.CompareOrdinal(first, second) < 0);
                    return true;
                case VmBinaryOperator.LessThanOrEqual:
                    result = FromBoolean(string.CompareOrdinal(first, second) <= 0);
                    return true;
                case VmBinaryOperator.GreaterThan:
                    result = FromBoolean(string.CompareOrdinal(first, second) > 0);
                    return true;
                case VmBinaryOperator.GreaterThanOrEqual:
                    result = FromBoolean(string.CompareOrdinal(first, second) >= 0);
                    return true;
                case VmBinaryOperator.Concatenate:
                    result = FromObject(string.Concat(first, second));
                    return true;
            }
        }

        result = default;
        return false;
    }
}
