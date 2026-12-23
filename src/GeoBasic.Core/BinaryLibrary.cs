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

    private sealed record ReadSignature(string Result, params string[] Parameters);

    private static readonly Dictionary<string, ReadSignature> ReadSignatures = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BinaryByteAt"] = new("Integer", "BinaryData", "Integer"),
        ["BinaryInt32At"] = new("Integer", "BinaryData", "Integer"),
        ["BinarySlice"] = new("BinaryData", "BinaryData", "Integer", "Integer"),
        ["BinaryUtf8Text"] = new("String", "BinaryData"),
        ["BinaryEquals"] = new("Boolean", "BinaryData", "BinaryData")
    };

    internal static bool IsBuiltIn(string name) =>
        EncodingSignatures.ContainsKey(name) || ReadSignatures.ContainsKey(name) || name.ToUpperInvariant() is "READBINARY" or "MCPBINARY" or "MCPBINARYCOUNT";

    internal static string CheckCall(string name, IReadOnlyList<string> types, SourceSpan span)
    {
        if (ReadSignatures.TryGetValue(name, out var reader))
        {
            if (types.SequenceEqual(reader.Parameters))
                return reader.Result;
            throw new BasicException(span, $"{name} expects ({string.Join(", ", reader.Parameters)}).");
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
        if (ReadSignatures.ContainsKey(name))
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
