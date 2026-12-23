using System.Buffers.Binary;
using System.Text;

namespace GeoBasic.Core;

/// <summary>Immutable binary data construction, encoding, file and MCP routines.</summary>
internal static class BinaryLibrary
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private static readonly Dictionary<string, string> EncodingSignatures = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BinaryByte"] = "Integer",
        ["BinaryInt32"] = "Integer",
        ["BinaryInt64"] = "Integer",
        ["BinaryDouble"] = "Double",
        ["BinaryUtf8"] = "String",
        ["BinaryConcat"] = "BinaryData[]",
        ["BinarySha256"] = "BinaryData"
    };

    private sealed record TypedSignature(string Result, params string[] Parameters);

    private static readonly Dictionary<string, TypedSignature> TypedSignatures = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BinaryByteAt"] = new("Integer", "BinaryData", "Integer"),
        ["BinaryInt32At"] = new("Integer", "BinaryData", "Integer"),
        ["BinarySlice"] = new("BinaryData", "BinaryData", "Integer", "Integer"),
        ["BinaryUtf8Text"] = new("String", "BinaryData"),
        ["BinaryEquals"] = new("Boolean", "BinaryData", "BinaryData"),
        ["BinaryPack"] = new("BinaryData", "String", "Integer", "Integer[]", "Double[]", "String?[]")
    };

    internal static bool IsBuiltIn(string name) =>
        EncodingSignatures.ContainsKey(name) || TypedSignatures.ContainsKey(name) || name.ToUpperInvariant() is "READBINARY" or "MCPBINARY" or "MCPBINARYCOUNT";

    internal static string CheckCall(string name, IReadOnlyList<string> types, SourceSpan span)
    {
        if (TypedSignatures.TryGetValue(name, out var signature))
        {
            if (types.SequenceEqual(signature.Parameters))
                return signature.Result;
            throw new BasicException(span, $"{name} expects ({string.Join(", ", signature.Parameters)}).");
        }
        if (EncodingSignatures.TryGetValue(name, out var expected))
        {
            if (types.Count == 1 && (types[0] == expected || expected == "Double" && types[0] == "Integer"))
                return McpBindings.BinaryType;
            throw new BasicException(span, $"{name} expects ({expected}).");
        }

        var operation = name.ToUpperInvariant();
        if (operation == "READBINARY")
        {
            if (types.Count is 1 or 2 && types.All(type => type == "String"))
                return McpBindings.BinaryType;
            throw new BasicException(span, "ReadBinary expects (String) or (String, String).");
        }
        if (operation == "MCPBINARYCOUNT")
        {
            if (types.Count == 1 && types[0] == "JsonValue")
                return "Integer";
            throw new BasicException(span, "MCPBinaryCount expects (JsonValue).");
        }
        if (types.Count is 1 or 2 && types[0] == "JsonValue" &&
            (types.Count == 1 || types[1] == "Integer"))
            return McpBindings.BinaryType;
        throw new BasicException(span, "MCPBinary expects (JsonValue) or (JsonValue, Integer).");
    }

    internal static object Invoke(string name, IReadOnlyList<object?> args, SourceSpan span)
    {
        if (name.Equals("BinaryPack", StringComparison.OrdinalIgnoreCase))
            return Pack((string)args[0]!, (long)args[1]!,
                PackArray(args[2], "Integer", "integers", span),
                PackArray(args[3], "Double", "numbers", span),
                PackArray(args[4], "String?", "strings", span), span);
        if (TypedSignatures.ContainsKey(name))
        {
            var data = args[0] as BasicBinaryData ?? throw new BasicException(span, $"{name} requires a BinaryData value.");
            return name.ToUpperInvariant() switch
            {
                "BINARYBYTEAT" => data.ByteAt((long)args[1]!, span),
                "BINARYINT32AT" => data.Int32At((long)args[1]!, span),
                "BINARYSLICE" => data.Slice((long)args[1]!, (long)args[2]!, span),
                "BINARYUTF8TEXT" => data.Utf8Text(span),
                "BINARYEQUALS" => data.ContentEquals(args[1] as BasicBinaryData ??
                    throw new BasicException(span, "BinaryEquals requires two BinaryData values.")),
                _ => throw new InvalidOperationException($"Unknown binary reader '{name}'.")
            };
        }
        if (EncodingSignatures.ContainsKey(name))
            return Encode(name.ToUpperInvariant(), args[0], span);
        if (name.Equals("ReadBinary", StringComparison.OrdinalIgnoreCase))
            return BasicBinaryData.Read((string)args[0]!, args.Count == 2 ? (string)args[1]! : null, span);

        var result = args[0] as JsonValue ?? throw new BasicException(span, "Cannot extract MCP binary content from Nothing.");
        if (name.Equals("MCPBinaryCount", StringComparison.OrdinalIgnoreCase))
            return BasicBinaryData.CountMcpContent(result, span);
        return BasicBinaryData.FromMcpContent(result, args.Count == 2 ? (long)args[1]! : 0L, span);
    }

    private static BasicArray PackArray(object? value, string type, string parameter, SourceSpan span) =>
        value is BasicArray array && array.ElementType.Equals(type, StringComparison.OrdinalIgnoreCase)
            ? array : throw new BasicException(span, $"BinaryPack expects an allocated {type}[] for '{parameter}'.");

    // Pack homogeneous records from three typed streams. Strings are nullable
    // UTF-8 values with a signed little-endian byte length (-1 for Nothing).
    private static BasicBinaryData Pack(string layout, long records, BasicArray integers,
        BasicArray numbers, BasicArray strings, SourceSpan span)
    {
        if (layout.Length == 0)
            throw new BasicException(span, "BinaryPack requires a nonempty layout.");
        if (records < 0)
            throw new BasicException(span, "BinaryPack expects a non-negative record count.");

        int integerFields = 0, numberFields = 0, stringFields = 0;
        long fixedBytes = 0;
        foreach (char field in layout)
        {
            switch (field)
            {
                case 'b': integerFields++; fixedBytes++; break;
                case 'i': integerFields++; fixedBytes += sizeof(int); break;
                case 'q': integerFields++; fixedBytes += sizeof(long); break;
                case 'd': numberFields++; fixedBytes += sizeof(double); break;
                case 's': stringFields++; fixedBytes += sizeof(int); break;
                default: throw new BasicException(span, $"BinaryPack layout contains an unknown field '{field}'.");
            }
        }

        // Every nonempty record consumes at least one array element. Reject
        // impossible counts before multiplying field widths or allocating.
        if (records > BasicArray.MaxLength || integers.Length != integerFields * records ||
            numbers.Length != numberFields * records || strings.Length != stringFields * records)
            throw new BasicException(span, "BinaryPack array lengths must match the layout and record count.");

        long length = fixedBytes * records;
        if (length > BasicBinaryData.MaxBytes)
            throw new BasicException(span, BasicBinaryData.SizeLimitMessage);

        // Read every mutable array element exactly once. Primitive VM storage
        // provides typed accessors, and string references are immutable.
        var integerValues = new long[(int)integers.Length];
        for (int i = 0; i < integerValues.Length; i++)
            integerValues[i] = integers.ReadIntegerAt(i);
        var numberValues = new double[(int)numbers.Length];
        for (int i = 0; i < numberValues.Length; i++)
            numberValues[i] = numbers.ReadDoubleAt(i);
        var textValues = new string?[(int)strings.Length];
        var textLengths = new int[textValues.Length];
        for (int i = 0; i < textValues.Length; i++)
        {
            var text = (string?)strings.ReadVmValueAt(i, copy: false).ToObject();
            textValues[i] = text;
            if (text is null)
            {
                textLengths[i] = -1;
                continue;
            }
            if (text.Length > BasicBinaryData.MaxBytes - length)
                throw new BasicException(span, BasicBinaryData.SizeLimitMessage);
            try { textLengths[i] = Utf8.GetByteCount(text); }
            catch (EncoderFallbackException)
            { throw new BasicException(span, "BinaryPack strings must contain valid UTF-16."); }
            length += textLengths[i];
            if (length > BasicBinaryData.MaxBytes)
                throw new BasicException(span, BasicBinaryData.SizeLimitMessage);
        }

        var result = new byte[(int)length];
        int offset = 0, integerIndex = 0, numberIndex = 0, stringIndex = 0;
        for (int record = 0; record < records; record++)
        {
            foreach (char field in layout)
            {
                switch (field)
                {
                    case 'b':
                        long byteValue = integerValues[integerIndex++];
                        if (byteValue is < byte.MinValue or > byte.MaxValue)
                            throw new BasicException(span, "BinaryPack byte fields require an Integer between 0 and 255.");
                        result[offset++] = (byte)byteValue;
                        break;
                    case 'i':
                        long intValue = integerValues[integerIndex++];
                        if (intValue is < int.MinValue or > int.MaxValue)
                            throw new BasicException(span, "BinaryPack int32 fields require an Integer in the signed 32-bit range.");
                        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(offset), (int)intValue);
                        offset += sizeof(int);
                        break;
                    case 'q':
                        BinaryPrimitives.WriteInt64LittleEndian(result.AsSpan(offset), integerValues[integerIndex++]);
                        offset += sizeof(long);
                        break;
                    case 'd':
                        BinaryPrimitives.WriteDoubleLittleEndian(result.AsSpan(offset), numberValues[numberIndex++]);
                        offset += sizeof(double);
                        break;
                    case 's':
                        int textLength = textLengths[stringIndex];
                        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(offset), textLength);
                        offset += sizeof(int);
                        if (textLength > 0)
                        {
                            Utf8.GetBytes(textValues[stringIndex].AsSpan(), result.AsSpan(offset, textLength));
                            offset += textLength;
                        }
                        stringIndex++;
                        break;
                }
            }
        }
        return BasicBinaryData.FromOwnedBytes(result, span);
    }

    private static BasicBinaryData Encode(string operation, object? value, SourceSpan span)
    {
        switch (operation)
        {
            case "BINARYBYTE":
                if ((long)value! is < byte.MinValue or > byte.MaxValue)
                    throw new BasicException(span, "BinaryByte expects an Integer between 0 and 255.");
                return BasicBinaryData.FromOwnedBytes([(byte)(long)value!], span);
            case "BINARYINT32":
                if ((long)value! is < int.MinValue or > int.MaxValue)
                    throw new BasicException(span, "BinaryInt32 expects an Integer in the signed 32-bit range.");
                byte[] int32 = new byte[sizeof(int)];
                BinaryPrimitives.WriteInt32LittleEndian(int32, (int)(long)value!);
                return BasicBinaryData.FromOwnedBytes(int32, span);
            case "BINARYINT64":
                byte[] int64 = new byte[sizeof(long)];
                BinaryPrimitives.WriteInt64LittleEndian(int64, (long)value!);
                return BasicBinaryData.FromOwnedBytes(int64, span);
            case "BINARYDOUBLE":
                byte[] number = new byte[sizeof(double)];
                double doubleValue = value is long integer ? integer : (double)value!;
                BinaryPrimitives.WriteDoubleLittleEndian(number, doubleValue);
                return BasicBinaryData.FromOwnedBytes(number, span);
            case "BINARYUTF8":
                string text = (string)value!;
                if (Utf8.GetByteCount(text) > BasicBinaryData.MaxBytes)
                    throw new BasicException(span, BasicBinaryData.SizeLimitMessage);
                return BasicBinaryData.FromOwnedBytes(Utf8.GetBytes(text), span);
            case "BINARYCONCAT":
                return BasicBinaryData.Concatenate(value as BasicArray ??
                    throw new BasicException(span, "BinaryConcat expects an allocated BinaryData array."), span);
            case "BINARYSHA256":
                return (value as BasicBinaryData ??
                    throw new BasicException(span, "BinarySha256 expects a BinaryData value.")).Sha256(span);
            default:
                throw new InvalidOperationException($"Unknown binary routine '{operation}'.");
        }
    }
}
