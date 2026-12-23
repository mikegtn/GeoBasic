namespace GeoBasic.Core;

/// <summary>File and MCP binary data routines.</summary>
internal static class BinaryLibrary
{
    internal static bool IsBuiltIn(string name) =>
        name.ToUpperInvariant() is "READBINARY" or "MCPBINARY" or "MCPBINARYCOUNT";

    internal static string CheckCall(string name, IReadOnlyList<string> types, SourceSpan span)
    {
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
        if (name.Equals("ReadBinary", StringComparison.OrdinalIgnoreCase))
            return BasicBinaryData.Read((string)args[0]!, args.Count == 2 ? (string)args[1]! : null, span);

        var result = args[0] as JsonValue ?? throw new BasicException(span, "Cannot extract MCP binary content from Nothing.");
        if (name.Equals("MCPBinaryCount", StringComparison.OrdinalIgnoreCase))
            return BasicBinaryData.CountMcpContent(result, span);
        return BasicBinaryData.FromMcpContent(result, args.Count == 2 ? (long)args[1]! : 0L, span);
    }
}
