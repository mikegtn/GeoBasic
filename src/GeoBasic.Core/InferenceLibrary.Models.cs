using System.Text;
using System.Text.Json.Nodes;
using JsonValueNode = System.Text.Json.Nodes.JsonValue;

namespace GeoBasic.Core;

internal static partial class InferenceLibrary
{
    private const int MaxModelPages = 128;
    private const int MaxModelCount = 10_000;

    private static JsonValue DiscoverModels(Dialect dialect, BasicApi api, string provider, SourceSpan span,
        CancellationToken cancellation)
    {
        string providerName = dialect switch
        {
            Dialect.OpenAI => "OpenAI",
            Dialect.Responses => "OpenAIResponses",
            Dialect.Anthropic => "Anthropic",
            Dialect.Gemini => "Gemini",
            _ => provider.Trim().Equals("Ollama", StringComparison.OrdinalIgnoreCase) ? "Ollama" : "Compatible"
        };
        string cursorParameter = dialect switch
        {
            Dialect.Anthropic => "after_id",
            Dialect.Gemini => "pageToken",
            _ => "after"
        };
        var catalog = new JsonArray();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        int responseBytes = 0;
        for (int page = 0; page < MaxModelPages; page++)
        {
            cancellation.ThrowIfCancellationRequested();
            string path = cursor is null ? "models" : $"models?{cursorParameter}={Uri.EscapeDataString(cursor)}";
            var response = api.Request("GET", path, null, null, span, cancellation, MaxMessageBytes);
            if (!response.IsSuccess)
                throw new BasicException(span, $"Inference model discovery failed: HTTP {response.StatusCode}.");
            responseBytes += Encoding.UTF8.GetByteCount(response.Body);
            if (responseBytes > MaxMessageBytes)
                throw new BasicException(span, "Inference model discovery exceeds its 16 MiB catalog limit.");
            var result = ParseObject(response.Body, "Inference received an invalid model discovery response.", span);
            var models = result[dialect == Dialect.Gemini ? "models" : "data"] as JsonArray;
            if (models is null)
                throw new BasicException(span, "Inference received an invalid model discovery response.");
            foreach (var entry in models)
            {
                cancellation.ThrowIfCancellationRequested();
                if (entry is not JsonObject model || Text(model[dialect == Dialect.Gemini ? "name" : "id"]) is not { Length: > 0 } id ||
                    string.IsNullOrWhiteSpace(id) || id.Any(char.IsControl))
                    throw new BasicException(span, "Inference received an invalid model descriptor.");
                if (!ids.Add(id)) continue;
                if (ids.Count > MaxModelCount)
                    throw new BasicException(span, "Inference model discovery exceeds its 10,000 model limit.");
                catalog.Add(new JsonObject
                {
                    ["id"] = id,
                    ["name"] = Text(model["displayName"]) ?? Text(model["display_name"]) ?? Text(model["name"]) ?? id,
                    ["description"] = Text(model["description"]) ?? "",
                    ["provider"] = providerName,
                    ["raw"] = model.DeepClone()
                });
            }
            cursor = ReadModelCursor(dialect, result, span);
            if (cursor is null)
            {
                byte[] serialized = Encoding.UTF8.GetBytes(catalog.ToJsonString());
                if (serialized.Length > MaxMessageBytes)
                    throw new BasicException(span, "Inference model discovery exceeds its 16 MiB catalog limit.");
                return JsonValue.Parse(serialized);
            }
            if (cursor.Length > 4096 || !cursors.Add(cursor))
                throw new BasicException(span, "Inference received an invalid or repeated model discovery cursor.");
        }
        throw new BasicException(span, "Inference model discovery exceeds its 128 page limit.");
    }

    private static string? ReadModelCursor(Dialect dialect, JsonObject result, SourceSpan span)
    {
        if (dialect == Dialect.Gemini)
        {
            if (result["nextPageToken"] is null) return null;
            if (Text(result["nextPageToken"]) is not { } token || token.Any(char.IsControl))
                throw new BasicException(span, "Inference received an invalid model discovery cursor.");
            return token.Length == 0 ? null : token;
        }
        if (result["has_more"] is null) return null;
        if (result["has_more"] is not JsonValueNode value || !value.TryGetValue<bool>(out bool hasMore))
            throw new BasicException(span, "Inference received an invalid model discovery cursor.");
        if (!hasMore) return null;
        if (Text(result["last_id"]) is not { Length: > 0 } cursor || cursor.Any(char.IsControl))
            throw new BasicException(span, "Inference model discovery is missing a required continuation cursor.");
        return cursor;
    }
}
