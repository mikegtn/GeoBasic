namespace GeoBasic.Core;

/// <summary>Language-visible names and members of the native MCP values.</summary>
internal static class McpBindings
{
    internal const string ServerType = "MCPServer";
    internal const string ToolType = "MCPTool";
    internal const string PromptType = "MCPPrompt";
    internal const string ResourceType = "MCPResource";
    internal const string HeadersType = "Dictionary(Of String,String)";
    internal static readonly string[] TypeNames = [ServerType, ToolType, PromptType, ResourceType];

    internal static string? CanonicalType(string name) =>
        TypeNames.FirstOrDefault(type => type.Equals(name, StringComparison.OrdinalIgnoreCase));

    internal static bool IsType(string name) => CanonicalType(name) is not null;

    internal static string? PropertyType(string type, string name) => (type, name.ToUpperInvariant()) switch
    {
        (ServerType, "URL" or "SERVERNAME") => "String",
        (ServerType, "ISCLOSED") => "Boolean",
        (ServerType, "TOOLS") => ToolType + "[]",
        (ServerType, "PROMPTS" or "SKILLS") => PromptType + "[]",
        (ServerType, "RESOURCES") => ResourceType + "[]",
        (ToolType or PromptType or ResourceType, "NAME" or "DESCRIPTION") => "String",
        (ToolType, "INPUTSCHEMA") => "JsonValue",
        (PromptType, "ARGUMENTS") => "JsonValue",
        (ResourceType, "URI" or "MIMETYPE") => "String",
        _ => null
    };
}

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        private object CreateMcpServer(object?[] arguments, SourceSpan span)
        {
            RejectTransactionEffect("creating MCPServer", span);
            IReadOnlyDictionary<string, string>? headers = arguments.Length == 2 && arguments[1] is BasicDictionary dictionary
                ? dictionary.Entries.ToDictionary(entry => (string)entry.Key, entry => (string)entry.Value.Value!, StringComparer.Ordinal)
                : null;
            return nativeLifetime.Track(new BasicMcpServer((string)arguments[0]!, headers, span));
        }

        private object ReadMcpMember(object receiver, string name, SourceSpan span)
        {
            string property = name.ToUpperInvariant();
            // Discovery properties perform network calls, including their first access.
            if (InTransaction && receiver is BasicMcpServer && property is not ("URL" or "ISCLOSED"))
                RejectTransactionEffect("MCPServer." + name, span);
            return (receiver, property) switch
            {
                (BasicMcpServer server, "URL") => server.Url,
                (BasicMcpServer server, "SERVERNAME") => server.ServerName(span, ActiveCancellation),
                (BasicMcpServer server, "ISCLOSED") => server.IsClosed,
                (BasicMcpServer server, "TOOLS") => BasicArray.FromValues(McpBindings.ToolType, server.ListTools(span, ActiveCancellation), span),
                (BasicMcpServer server, "PROMPTS" or "SKILLS") => BasicArray.FromValues(McpBindings.PromptType, server.ListPrompts(span, ActiveCancellation), span),
                (BasicMcpServer server, "RESOURCES") => BasicArray.FromValues(McpBindings.ResourceType, server.ListResources(span, ActiveCancellation), span),
                (BasicMcpTool tool, "NAME") => tool.Name,
                (BasicMcpTool tool, "DESCRIPTION") => tool.Description,
                (BasicMcpTool tool, "INPUTSCHEMA") => tool.InputSchema,
                (BasicMcpPrompt prompt, "NAME") => prompt.Name,
                (BasicMcpPrompt prompt, "DESCRIPTION") => prompt.Description,
                (BasicMcpPrompt prompt, "ARGUMENTS") => prompt.Arguments,
                (BasicMcpResource resource, "NAME") => resource.Name,
                (BasicMcpResource resource, "DESCRIPTION") => resource.Description,
                (BasicMcpResource resource, "URI") => resource.Uri,
                (BasicMcpResource resource, "MIMETYPE") => resource.MimeType,
                _ => throw new InvalidOperationException($"Unresolved MCP member '{name}'.")
            };
        }

        private object? CallMcpMethod(BasicMcpServer server, string name, object?[] arguments, SourceSpan span)
        {
            if (InTransaction)
                RejectTransactionEffect("MCPServer." + name, span);
            switch (name.ToUpperInvariant())
            {
                case "CLOSE":
                    server.Close(span, ActiveCancellation);
                    nativeLifetime.Forget(server);
                    return null;
                case "LISTTOOLS":
                    return ReadMcpMember(server, "Tools", span);
                case "LISTPROMPTS":
                case "LISTSKILLS":
                    return ReadMcpMember(server, "Prompts", span);
                case "LISTRESOURCES":
                    return ReadMcpMember(server, "Resources", span);
                case "CALL":
                    return server.Call((string)arguments[0]!, arguments.Length == 2 ? (JsonValue?)arguments[1] : null, span, ActiveCancellation);
                case "CALLTEXT":
                    return server.CallText((string)arguments[0]!, arguments.Length == 2 ? (JsonValue?)arguments[1] : null, span, ActiveCancellation);
                case "GETPROMPT":
                    return server.GetPrompt((string)arguments[0]!, arguments.Length == 2 ? (JsonValue?)arguments[1] : null, span, ActiveCancellation);
                case "READRESOURCE":
                    return server.ReadResource((string)arguments[0]!, span, ActiveCancellation);
                default:
                    bool namedArguments = arguments.Length == 1 && arguments[0] is JsonValue json &&
                        json.Element.ValueKind == System.Text.Json.JsonValueKind.Object;
                    var jsonArguments = arguments.Select(argument => argument as JsonValue ??
                        JsonValue.Parse(System.Text.Encoding.UTF8.GetBytes(SerializeTypedJson(argument, span)))).ToArray();
                    return server.InvokeNamed(name, jsonArguments, namedArguments, span, ActiveCancellation);
            }
        }
    }
}
