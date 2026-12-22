namespace GeoBasic.Core;

internal enum VmValueKind { Reference, Integer, Boolean, Double, ArrayAddress }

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

        result = default;
        return false;
    }
}
