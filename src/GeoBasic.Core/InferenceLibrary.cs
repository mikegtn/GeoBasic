using System.Text.Json;
using System.Text.Json.Nodes;

namespace GeoBasic.Core;

/// <summary>Provider-neutral text inference and explicitly authorised MCP tools.</summary>
internal static partial class InferenceLibrary
{
    private enum Dialect { OpenAI, Responses, Compatible, Anthropic, Gemini }

    private static readonly Dictionary<string, string[][]> Signatures = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Inference.Query"] = [["String", "String", "String", "String"], ["String", "String", "String", "String", "String"]],
        ["Inference.QueryAt"] = [["String", "String", "String", "String", "String"], ["String", "String", "String", "String", "String", "String"]],
        ["Inference.Chat"] = [["String", "String", "String", "JsonValue"], ["String", "String", "String", "JsonValue", "Integer"]],
        ["Inference.ChatAt"] = [["String", "String", "String", "String", "JsonValue"], ["String", "String", "String", "String", "JsonValue", "Integer"]],
        ["Inference.ChatWithTools"] = [["String", "String", "String", "JsonValue", "MCPServer", "String[]"],
            ["String", "String", "String", "JsonValue", "MCPServer", "String[]", "Integer"]],
        ["Inference.ChatWithToolsAt"] = [["String", "String", "String", "String", "JsonValue", "MCPServer", "String[]"],
            ["String", "String", "String", "String", "JsonValue", "MCPServer", "String[]", "Integer"]],
        ["Inference.Stream"] = [["String", "String", "String", "JsonValue"], ["String", "String", "String", "JsonValue", "Integer"],
            ["String", "String", "String", "String"], ["String", "String", "String", "String", "String"]],
        ["Inference.StreamAt"] = [["String", "String", "String", "String", "JsonValue"], ["String", "String", "String", "String", "JsonValue", "Integer"],
            ["String", "String", "String", "String", "String"], ["String", "String", "String", "String", "String", "String"]],
        ["Inference.ChatJson"] = [["String", "String", "String", "JsonValue", "JsonValue"], ["String", "String", "String", "JsonValue", "JsonValue", "Integer"]],
        ["Inference.ChatJsonAt"] = [["String", "String", "String", "String", "JsonValue", "JsonValue"], ["String", "String", "String", "String", "JsonValue", "JsonValue", "Integer"]],
        ["Inference.QueryJson"] = [["String", "String", "String", "String", "JsonValue"], ["String", "String", "String", "String", "JsonValue", "String"]],
        ["Inference.QueryJsonAt"] = [["String", "String", "String", "String", "String", "JsonValue"], ["String", "String", "String", "String", "String", "JsonValue", "String"]],
        ["Inference.Models"] = [["String", "String"]],
        ["Inference.ModelsAt"] = [["String", "String", "String"]],
        ["Inference.Conversation"] = [["String", "String", "String"], ["String", "String", "String", "String"]],
        ["Inference.ConversationAt"] = [["String", "String", "String", "String"], ["String", "String", "String", "String", "String"]],
        ["Inference.RestoreConversation"] = [["String", "String", "String", "JsonValue"]],
        ["Inference.RestoreConversationAt"] = [["String", "String", "String", "String", "JsonValue"]],
        ["Inference.LocalHardware"] = [[]],
        ["Inference.LocalPrepare"] = [[], ["String"]],
        ["Inference.LocalModels"] = [[]],
        ["Inference.LocalDownload"] = [["String"], ["String", "String"]],
        ["Inference.LocalQuery"] = [["String", "String"], ["String", "String", "String"]],
        ["Inference.LocalChat"] = [["String", "JsonValue"], ["String", "JsonValue", "String"],
            ["String", "JsonValue", "Integer"], ["String", "JsonValue", "String", "Integer"]],
        ["Inference.LocalStream"] = [["String", "JsonValue"], ["String", "JsonValue", "String"],
            ["String", "JsonValue", "Integer"], ["String", "JsonValue", "String", "Integer"]]
    };

    internal static bool IsBuiltIn(string name) => Signatures.ContainsKey(name);

    private static bool IsConversationFactory(string upperName) => upperName is
        "INFERENCE.CONVERSATION" or "INFERENCE.CONVERSATIONAT" or "INFERENCE.RESTORECONVERSATION" or "INFERENCE.RESTORECONVERSATIONAT";

    internal static bool IsExternalOperation(string name) => IsBuiltIn(name) && !IsConversationFactory(name.ToUpperInvariant());

    internal static string CheckCall(string name, IReadOnlyList<string> arguments, SourceSpan span)
    {
        if (!Signatures[name].Any(signature => signature.SequenceEqual(arguments)))
            throw new BasicException(span, $"'{name}' expects {string.Join(" or ", Signatures[name].Select(signature => string.Join(", ", signature)))}.");
        string operation = name.ToUpperInvariant();
        if (IsConversationFactory(operation)) return InferenceBindings.ConversationType;
        if (operation is "INFERENCE.STREAM" or "INFERENCE.STREAMAT" or "INFERENCE.LOCALSTREAM") return InferenceBindings.StreamType;
        return operation is "INFERENCE.QUERY" or "INFERENCE.QUERYAT" or "INFERENCE.LOCALQUERY" ? "String" : "JsonValue";
    }

#if !GEOBASIC_BROWSER
    internal static object Invoke(string name, IReadOnlyList<object?> arguments, SourceSpan span, CancellationToken cancellation)
    {
        string operation = name.ToUpperInvariant();
        if (IsConversationFactory(operation)) return CreateConversation(name, arguments, span);
        if (operation.StartsWith("INFERENCE.LOCAL", StringComparison.Ordinal))
            return InvokeLocal(operation["INFERENCE.LOCAL".Length..], arguments, span, cancellation);
        bool explicitEndpoint = operation.EndsWith("AT", StringComparison.Ordinal);
        bool query = operation.StartsWith("INFERENCE.QUERY", StringComparison.Ordinal);
        bool structured = operation is "INFERENCE.CHATJSON" or "INFERENCE.CHATJSONAT" or "INFERENCE.QUERYJSON" or "INFERENCE.QUERYJSONAT";
        bool stream = operation is "INFERENCE.STREAM" or "INFERENCE.STREAMAT";
        bool models = operation is "INFERENCE.MODELS" or "INFERENCE.MODELSAT";
        bool usesTools = operation.StartsWith("INFERENCE.CHATWITHTOOLS", StringComparison.Ordinal);
        string provider = (string)arguments[0]!;
        var dialect = ParseProvider(provider, span);
        int index = 1;
        string endpoint = explicitEndpoint ? (string)arguments[index++]! : DefaultEndpoint(provider, dialect, span);
        string model = models ? "" : (string)arguments[index++]!;
        string token = (string)arguments[index++]!;
        if (!models && (string.IsNullOrWhiteSpace(model) || model.Length > 512 || model.Any(char.IsControl)))
            throw new BasicException(span, "Inference requires a valid model name.");
        if (dialect != Dialect.Compatible && string.IsNullOrWhiteSpace(token))
            throw new BasicException(span, "Inference requires an API credential for this provider.");

        var api = ConfigureApi(dialect, endpoint, token, span);
        if (models)
        {
            using var discoveryDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            discoveryDeadline.CancelAfter(TimeSpan.FromMinutes(5));
            try { return DiscoverModels(dialect, api, provider, span, discoveryDeadline.Token); }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            { throw new BasicException(span, "Inference model discovery timed out."); }
        }

        JsonValue? schema = null;
        JsonArray messages;
        bool promptMode = query || stream && arguments[index] is string;
        if (promptMode)
        {
            string prompt = (string)arguments[index++]!;
            if (structured) schema = arguments[index++] as JsonValue ?? throw new BasicException(span, "Inference requires a JSON schema.");
            string? system = index < arguments.Count ? (string)arguments[index++]! : null;
            messages = [];
            if (!string.IsNullOrEmpty(system)) messages.Add(Message("system", system));
            messages.Add(Message("user", prompt));
        }
        else
        {
            if (arguments[index++] is not JsonValue value)
                throw new BasicException(span, "Inference chat messages must be a JSON array.");
            messages = ReadMessages(value, span);
            if (structured) schema = arguments[index++] as JsonValue ?? throw new BasicException(span, "Inference requires a JSON schema.");
        }

        BasicMcpServer? server = null;
        BasicArray? allowed = null;
        if (usesTools)
        {
            server = arguments[index++] as BasicMcpServer ?? throw new BasicException(span, "Inference requires a non-null MCP server.");
            allowed = arguments[index++] as BasicArray ?? throw new BasicException(span, "Inference requires an explicit MCP tool allowlist.");
        }
        long? maxTokens = !promptMode && index < arguments.Count ? (long)arguments[index]! : null;
        if (maxTokens is <= 0 or > 1_000_000)
            throw new BasicException(span, "Inference maxTokens must be between 1 and 1,000,000.");

        if (stream) return StartStream(dialect, api, model, messages, maxTokens, span, cancellation);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            if (structured) return SendStructured(dialect, api, model, messages, schema!, maxTokens, span, deadline.Token);
            Tool[] tools = server is null ? [] : ReadTools(server, allowed!, span, deadline.Token);
            var request = CreateRequest(dialect, model, messages, maxTokens, tools);
            var result = SendConversation(api, dialect, model, request, server, tools, span, deadline.Token);
            return query ? result.Text : result.ToJson();
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new BasicException(span, "Inference timed out.");
        }
    }

    private static Dialect ParseProvider(string provider, SourceSpan span) => provider.Trim().ToUpperInvariant() switch
    {
        "OPENAI" => Dialect.OpenAI,
        "OPENAIRESPONSES" or "OPENAI-RESPONSES" or "RESPONSES" => Dialect.Responses,
        "COMPATIBLE" or "OPENAI-COMPATIBLE" or "OLLAMA" => Dialect.Compatible,
        "ANTHROPIC" or "CLAUDE" => Dialect.Anthropic,
        "GEMINI" or "GOOGLE" => Dialect.Gemini,
        _ => throw new BasicException(span, "Inference provider must be OpenAI, OpenAIResponses, Compatible, Ollama, Anthropic or Gemini.")
    };

    private static string DefaultEndpoint(string provider, Dialect dialect, SourceSpan span) => dialect switch
    {
        Dialect.OpenAI or Dialect.Responses => "https://api.openai.com/v1/",
        Dialect.Anthropic => "https://api.anthropic.com/v1/",
        Dialect.Gemini => "https://generativelanguage.googleapis.com/v1beta/",
        Dialect.Compatible when provider.Trim().Equals("Ollama", StringComparison.OrdinalIgnoreCase) => "http://localhost:11434/v1/",
        _ => throw new BasicException(span, "A compatible inference provider requires an explicit endpoint. Use the corresponding At routine.")
    };

    private static BasicApi ConfigureApi(Dialect dialect, string endpoint, string token, SourceSpan span)
    {
        var api = new BasicApi(endpoint.TrimEnd('/') + "/", span);
        if (dialect is Dialect.OpenAI or Dialect.Responses or Dialect.Compatible)
        {
            if (token.Length != 0)
            {
                api.WriteMember("AuthType", "Bearer", span);
                api.WriteMember("AuthToken", token, span);
            }
        }
        else
        {
            api.WriteMember("AuthType", "ApiKey", span);
            api.WriteMember("AuthHeader", dialect == Dialect.Anthropic ? "x-api-key" : "x-goog-api-key", span);
            api.WriteMember("AuthToken", token, span);
            if (dialect == Dialect.Anthropic) api.SetHeader("anthropic-version", "2023-06-01", span);
        }
        return api;
    }

    private static JsonObject Message(string role, string text) => new() { ["role"] = role, ["content"] = text };

    private static JsonArray ReadMessages(JsonValue value, SourceSpan span)
    {
        if (value.Element.ValueKind != JsonValueKind.Array || value.Element.GetArrayLength() is 0 or > 10_000)
            throw new BasicException(span, "Inference messages must be a non-empty JSON array of at most 10,000 messages.");
        var messages = new JsonArray();
        bool conversationStarted = false;
        foreach (var item in value.Element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("role", out var roleValue) ||
                roleValue.ValueKind != JsonValueKind.String || !item.TryGetProperty("content", out var contentValue) ||
                contentValue.ValueKind != JsonValueKind.String)
                throw new BasicException(span, "Inference messages require string role and content properties.");
            string role = roleValue.GetString()!;
            if (role is not ("system" or "user" or "assistant") || role == "system" && conversationStarted)
                throw new BasicException(span, "Inference supports system messages followed by user and assistant messages.");
            conversationStarted |= role != "system";
            messages.Add(Message(role, contentValue.GetString()!));
        }
        if (!conversationStarted)
            throw new BasicException(span, "Inference requires at least one conversation message.");
        return messages;
    }
#endif
}
