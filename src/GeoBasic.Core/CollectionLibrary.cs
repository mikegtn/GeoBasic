namespace GeoBasic.Core;

/// <summary>Collection routines operating on the language's invariant typed arrays.</summary>
internal static class CollectionLibrary
{
    private static readonly Dictionary<string, int> ArgumentCounts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ArrayLen"] = 1,
        ["ArrayCopy"] = 1,
        ["ArrayFilter"] = 2,
        ["ArrayMap"] = 2,
        ["ArrayAny"] = 2,
        ["ArrayAll"] = 2,
        ["ArraySlice"] = 3,
        ["ArrayAppend"] = 2,
        ["ArrayInsert"] = 3,
        ["ArrayRemoveAt"] = 2,
        ["ArrayConcat"] = 2,
        ["ArrayReverse"] = 1,
        ["ArraySort"] = 1,
        ["ArrayIndexOf"] = 2,
        ["ArrayContains"] = 2,
        ["Split"] = 2,
        ["Join"] = 2,
        ["Sum"] = 1,
        ["Average"] = 1
    };

    internal static bool IsCallback(string name) => name.Equals("ArrayFilter", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("ArrayMap", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("ArrayAny", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("ArrayAll", StringComparison.OrdinalIgnoreCase);

    internal static bool IsBuiltIn(string name) => ArgumentCounts.ContainsKey(name);

    internal static string CheckCall(string name, IReadOnlyList<string> argumentTypes, SourceSpan span,
        Func<string, string, bool> isAssignable)
    {
        int expectedCount = ArgumentCounts[name];
        if (argumentTypes.Count != expectedCount)
            throw new BasicException(span,
                $"'{name}' expects {expectedCount} arguments, but received {argumentTypes.Count}.");

        string operation = name.ToUpperInvariant();
        if (operation == "ARRAYLEN")
        {
            string type = argumentTypes[0];
            if (type != "Nothing" && !type.EndsWith("[]", StringComparison.Ordinal))
                throw new BasicException(span, $"'{name}' expects an array or Nothing, but received {type}.");
            return "Integer?";
        }
        if (operation == "SPLIT")
        {
            RequireType(name, argumentTypes, 0, "String", span);
            RequireType(name, argumentTypes, 1, "String", span);
            return "String[]";
        }

        if (operation == "JOIN")
        {
            RequireType(name, argumentTypes, 0, "String[]", span);
            RequireType(name, argumentTypes, 1, "String", span);
            return "String";
        }

        string arrayType = argumentTypes[0];
        if (!arrayType.EndsWith("[]", StringComparison.Ordinal))
            throw new BasicException(span, $"'{name}' expects an array for argument 1, but received {arrayType}.");

        string elementType = arrayType[..^2];
        switch (operation)
        {
            case "ARRAYSLICE":
                RequireType(name, argumentTypes, 1, "Integer", span);
                RequireType(name, argumentTypes, 2, "Integer", span);
                break;
            case "ARRAYREMOVEAT":
                RequireType(name, argumentTypes, 1, "Integer", span);
                break;
            case "ARRAYINSERT":
                RequireType(name, argumentTypes, 1, "Integer", span);
                RequireAssignable(name, argumentTypes, 2, elementType, span, isAssignable);
                break;
            case "ARRAYAPPEND":
            case "ARRAYINDEXOF":
            case "ARRAYCONTAINS":
                RequireAssignable(name, argumentTypes, 1, elementType, span, isAssignable);
                break;
            case "ARRAYCONCAT":
                RequireType(name, argumentTypes, 1, arrayType, span);
                break;
            case "ARRAYSORT":
                if (elementType is not ("Integer" or "Double" or "Decimal" or "String" or "DateTime" or "Duration"))
                    throw new BasicException(span, $"'{name}' cannot sort an array of {elementType}.");
                break;
            case "SUM":
            case "AVERAGE":
                if (elementType is not ("Integer" or "Double" or "Decimal"))
                    throw new BasicException(span, $"'{name}' expects a numeric array, but received {arrayType}.");
                break;
        }

        return operation switch
        {
            "ARRAYINDEXOF" => "Integer",
            "ARRAYCONTAINS" => "Boolean",
            "SUM" => elementType,
            "AVERAGE" => elementType == "Decimal" ? "Decimal" : "Double",
            _ => arrayType
        };
    }

    private static void RequireType(string name, IReadOnlyList<string> argumentTypes, int index,
        string expected, SourceSpan span)
    {
        if (!string.Equals(expected, argumentTypes[index], StringComparison.OrdinalIgnoreCase))
            throw new BasicException(span,
                $"'{name}' expects {expected} for argument {index + 1}, but received {argumentTypes[index]}." + OptionalValues.Advice(expected, argumentTypes[index]));
    }

    private static void RequireAssignable(string name, IReadOnlyList<string> argumentTypes, int index,
        string elementType, SourceSpan span, Func<string, string, bool> isAssignable)
    {
        if (!isAssignable(elementType, argumentTypes[index]))
            throw new BasicException(span,
                $"'{name}' expects a value assignable to {elementType} for argument {index + 1}, but received {argumentTypes[index]}." + OptionalValues.Advice(elementType, argumentTypes[index]));
    }

    internal static object? Invoke(string name, IReadOnlyList<object?> arguments, SourceSpan span)
    {
        string operation = name.ToUpperInvariant();
        if (operation == "ARRAYLEN")
            return arguments[0] is null ? null : RequireArray(name, arguments[0], span).Length;
        if (operation == "SPLIT")
            return Split((string)arguments[0]!, (string)arguments[1]!, span);

        var array = RequireArray(name, arguments[0], span);
        return operation switch
        {
            "ARRAYCOPY" => FromElements(array, array.Values, span),
            "ARRAYSLICE" => Slice(array, (long)arguments[1]!, (long)arguments[2]!, span),
            "ARRAYAPPEND" => Insert(array, array.Length, arguments[1], span),
            "ARRAYINSERT" => Insert(array, (long)arguments[1]!, arguments[2], span),
            "ARRAYREMOVEAT" => RemoveAt(array, (long)arguments[1]!, span),
            "ARRAYCONCAT" => Concat(array, RequireArray(name, arguments[1], span), span),
            "ARRAYREVERSE" => FromElements(array, array.Values.Reverse(), span),
            "ARRAYSORT" => Sort(array, span),
            "ARRAYINDEXOF" => IndexOf(array, arguments[1]),
            "ARRAYCONTAINS" => IndexOf(array, arguments[1]) >= 0,
            "JOIN" => Join(name, array, (string)arguments[1]!, span),
            "SUM" => Sum(array),
            "AVERAGE" => Average(array, span),
            _ => throw new InvalidOperationException($"Unknown collection routine '{name}'.")
        };
    }

    private static BasicArray RequireArray(string name, object? value, SourceSpan span) =>
        value as BasicArray ?? throw new BasicException(span, $"'{name}' cannot operate on an array that is Nothing.");

    private static BasicArray FromElements(BasicArray array, IEnumerable<object?> elements, SourceSpan span) =>
        BasicArray.FromValues(array.ElementType, elements.ToArray(), span);

    private static void RequireLength(long length, SourceSpan span)
    {
        if (length > BasicArray.MaxLength)
            throw new BasicException(span, $"Array length cannot exceed {BasicArray.MaxLength}.");
    }

    private static BasicArray Slice(BasicArray array, long start, long count, SourceSpan span)
    {
        if (start < 0 || count < 0 || start > array.Length || count > array.Length - start)
            throw new BasicException(span, $"ArraySlice start {start} and count {count} are out of bounds for length {array.Length}.");

        return FromElements(array, array.Values.Skip((int)start).Take((int)count), span);
    }

    private static BasicArray Insert(BasicArray array, long index, object? value, SourceSpan span)
    {
        if (index < 0 || index > array.Length)
            throw new BasicException(span, $"ArrayInsert index {index} is out of bounds for length {array.Length}.");
        RequireLength(array.Length + 1, span);

        var elements = array.Values.Take((int)index)
            .Append(value)
            .Concat(array.Values.Skip((int)index));
        return FromElements(array, elements, span);
    }

    private static BasicArray RemoveAt(BasicArray array, long index, SourceSpan span)
    {
        if (index < 0 || index >= array.Length)
            throw new BasicException(span, $"ArrayRemoveAt index {index} is out of bounds for length {array.Length}.");

        var elements = array.Values.Take((int)index).Concat(array.Values.Skip((int)index + 1));
        return FromElements(array, elements, span);
    }

    private static BasicArray Concat(BasicArray first, BasicArray second, SourceSpan span)
    {
        RequireLength(first.Length + second.Length, span);
        return FromElements(first, first.Values.Concat(second.Values), span);
    }

    private static BasicArray Sort(BasicArray array, SourceSpan span)
    {
        IEnumerable<object?> ordered = array.ElementType switch
        {
            "Integer" => array.Values.OrderBy(value => (long)value!),
            "Decimal" => array.Values.OrderBy(value => (decimal)value!),
            "Double" => array.Values.OrderBy(value => (double)value!),
            "String" => array.Values.OrderBy(value => (string)value!, StringComparer.Ordinal),
            "DateTime" => array.Values.OrderBy(value => (DateTimeOffset)value!),
            "Duration" => array.Values.OrderBy(value => (TimeSpan)value!),
            _ => throw new BasicException(span, $"ArraySort cannot sort an array of {array.ElementType}.")
        };
        return FromElements(array, ordered, span);
    }

    private static long IndexOf(BasicArray array, object? value)
    {
        long index = 0;
        foreach (var element in array.Values)
        {
            if (RuntimeValues.AreEqual(element, value))
                return index;
            index++;
        }
        return -1;
    }

    internal static string Join(string name, BasicArray? array, string separator, SourceSpan span) =>
        string.Join(separator, RequireArray(name, array, span).StringValues());

    internal static BasicArray Split(string text, string separator, SourceSpan span) =>
        BasicArray.FromOwnedStrings(SplitToStrings(text, separator, span), span);

    // A confined CLR routine can retain the owned array directly.
    internal static string[] SplitToStrings(string text, string separator, SourceSpan span)
    {
        if (separator.Length == 0)
            throw new BasicException(span, "Split requires a nonempty separator.");

        string[] pieces = text.Split(separator, BasicArray.MaxLength + 1, StringSplitOptions.None);
        RequireLength(pieces.LongLength, span);
        return pieces;
    }

    private static object Sum(BasicArray array)
    {
        if (array.ElementType == "Integer")
        {
            long total = 0;
            foreach (long element in array.Values.Cast<long>())
                total = checked(total + element);
            return total;
        }

        if (array.ElementType == "Decimal")
        {
            try { return array.Values.Cast<decimal>().Sum(); }
            catch (OverflowException) { throw new DecimalSupport.DecimalOverflowException(); }
        }

        double result = 0;
        foreach (double element in array.Values.Cast<double>())
            result += element;
        return result;
    }

    private static object Average(BasicArray array, SourceSpan span)
    {
        if (array.Length == 0)
            throw new BasicException(span, "Average cannot operate on an empty array.");

        if (array.ElementType == "Decimal")
            return (decimal)Sum(array) / array.Length;
        double total = 0;
        bool allFinite = true;
        foreach (var element in array.Values)
        {
            double number = element is long integer ? integer : (double)element!;
            total += number;
            allFinite &= double.IsFinite(number);
        }

        if (double.IsFinite(total) || !allFinite)
            return total / array.Length;

        // For finite input, the mean is representable even if its total overflowed.
        // Scale before summing in that case, keeping the ordinary path unscaled.
        double average = 0;
        foreach (var element in array.Values)
        {
            double number = element is long integer ? integer : (double)element!;
            average += number / array.Length;
        }
        return double.IsInfinity(average) ? Math.CopySign(double.MaxValue, average) : average;
    }
}
