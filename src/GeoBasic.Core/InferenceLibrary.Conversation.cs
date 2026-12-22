using System.Text.Json.Nodes;

namespace GeoBasic.Core;

internal static partial class InferenceLibrary
{
    internal static BasicInferenceConversation CreateConversation(string name, IReadOnlyList<object?> arguments, SourceSpan span)
    {
        string operation = name.ToUpperInvariant();
        bool explicitEndpoint = operation.EndsWith("AT", StringComparison.Ordinal);
        bool restore = operation.StartsWith("INFERENCE.RESTORECONVERSATION", StringComparison.Ordinal);
        string provider = (string)arguments[0]!;
        var dialect = ParseProvider(provider, span);
        int index = 1;
        string endpoint = explicitEndpoint ? (string)arguments[index++]! : DefaultEndpoint(provider, dialect, span);
        string model = (string)arguments[index++]!;
        string token = (string)arguments[index++]!;

        if (string.IsNullOrWhiteSpace(model) || model.Length > 512 || model.Any(char.IsControl))
            throw new BasicException(span, "Inference requires a valid model name.");
        if (dialect != Dialect.Compatible && string.IsNullOrWhiteSpace(token))
            throw new BasicException(span, "Inference requires an API credential for this provider.");

        JsonArray history = [];
        if (restore)
        {
            if (arguments[index] is not JsonValue saved)
                throw new BasicException(span, "Inference conversation history must be a JSON array.");
            history = BasicInferenceConversation.ReadHistory(saved, span);
        }
        else if (index < arguments.Count && arguments[index] is string system && system.Length != 0)
        {
            history.Add(Message("system", system));
        }

        return new BasicInferenceConversation(provider, model, ConfigureApi(dialect, endpoint, token, span), history, span);
    }

    internal static JsonValue SendConversationTurn(string provider, BasicApi api, string model, JsonArray messages,
        BasicMcpServer? server, BasicArray? allowed, long? maxTokens, SourceSpan span, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            var dialect = ParseProvider(provider, span);
            var tools = server is null ? [] : ReadTools(server, allowed!, span, deadline.Token);
            var request = CreateRequest(dialect, model, messages, maxTokens, tools);
            return SendConversation(api, dialect, model, request, server, tools, span, deadline.Token).ToJson();
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new BasicException(span, "Inference timed out.");
        }
    }

    internal static JsonValue SendConversationJson(string provider, BasicApi api, string model, JsonArray messages,
        JsonValue schema, long? maxTokens, SourceSpan span, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        try { return SendStructured(ParseProvider(provider, span), api, model, messages, schema, maxTokens, span, deadline.Token); }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new BasicException(span, "Inference timed out.");
        }
    }

    internal static BasicInferenceStream StartConversationStream(string provider, BasicApi api, string model, JsonArray messages,
        long? maxTokens, SourceSpan span, CancellationToken cancellation, Action<JsonValue> onComplete, Action onClosed) =>
        StartStream(ParseProvider(provider, span), api, model, messages, maxTokens, span, cancellation, onComplete, onClosed);
}
