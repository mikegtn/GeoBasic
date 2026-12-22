using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GeoBasic.Core;

/// <summary>A provider-independent history of committed conversation turns.</summary>
internal sealed class BasicInferenceConversation
{
    private const int MaxHistoryMessages = 10_000;
    private const int MaxHistoryBytes = 16 * 1024 * 1024;
    private const int MaxToolAudit = 32;
    private readonly object gate = new();
    private readonly string provider;
    private readonly string model;
    private readonly BasicApi api;
    private JsonArray history;
    private PendingTurn? pending;

    private sealed record PendingTurn(string Prompt, JsonArray Messages);

    internal BasicInferenceConversation(string provider, string model, BasicApi api, JsonArray history, SourceSpan span)
    {
        this.provider = provider.Trim();
        this.model = model;
        this.api = api;
        CheckHistorySize(history, span);
        this.history = history;
    }

    internal object ReadMember(string name, SourceSpan span)
    {
        lock (gate)
        {
            return name.ToUpperInvariant() switch
            {
                "PROVIDER" => provider,
                "MODEL" => model,
                "TURNCOUNT" => (long)history.Count(message => Role(message!) == "user"),
                "HISTORY" => Snapshot(history, span),
                _ => throw new InvalidOperationException($"Unknown InferenceConversation member '{name}'.")
            };
        }
    }

    internal object? CallMethod(string name, object?[] arguments, SourceSpan span, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        string operation = name.ToUpperInvariant();
        if (operation == "RESET")
        {
            lock (gate)
            {
                RequireIdle(span);
                history = new JsonArray(history.Where(message => Role(message!) == "system").Select(message => message!.DeepClone()).ToArray());
            }
            return null;
        }

        if (arguments[0] is not string prompt)
            throw new BasicException(span, "InferenceConversation requires a prompt String.");

        BasicMcpServer? server = null;
        BasicArray? allowed = null;
        JsonValue? schema = null;
        int index = 1;
        if (operation == "ASKWITHTOOLS")
        {
            server = arguments[index++] as BasicMcpServer ?? throw new BasicException(span, "Inference requires a non-null MCP server.");
            allowed = arguments[index++] as BasicArray ?? throw new BasicException(span, "Inference requires an explicit MCP tool allowlist.");
        }
        else if (operation == "ASKJSON")
        {
            schema = arguments[index++] as JsonValue ?? throw new BasicException(span, "Inference requires a non-null JSON schema.");
        }

        long? maxTokens = index < arguments.Length ? (long)arguments[index]! : null;
        if (maxTokens is <= 0 or > 1_000_000)
            throw new BasicException(span, "Inference maxTokens must be between 1 and 1,000,000.");

        var turn = Begin(prompt, span);
        if (operation == "STREAM")
        {
            try
            {
                return InferenceLibrary.StartConversationStream(provider, api, model, turn.Messages, maxTokens, span, cancellation,
                    result => CommitReply(turn, result, span, CancellationToken.None), () => Release(turn));
            }
            catch
            {
                Release(turn);
                throw;
            }
        }

        try
        {
            if (operation == "ASKJSON")
            {
                var result = InferenceLibrary.SendConversationJson(provider, api, model, turn.Messages, schema!, maxTokens, span, cancellation);
                Commit(turn, result.ToJson(), null, span, cancellation);
                return result;
            }
            if (operation is "ASK" or "ASKWITHTOOLS")
            {
                var result = InferenceLibrary.SendConversationTurn(provider, api, model, turn.Messages, server, allowed, maxTokens, span, cancellation);
                CommitReply(turn, result, span, cancellation);
                return result;
            }
            throw new InvalidOperationException($"Unknown InferenceConversation method '{name}'.");
        }
        finally { Release(turn); }
    }

    private void RequireIdle(SourceSpan span)
    {
        if (pending is not null)
            throw new BasicException(span, "InferenceConversation already has a pending request or stream. Complete or close it first.");
    }

    private PendingTurn Begin(string prompt, SourceSpan span)
    {
        lock (gate)
        {
            RequireIdle(span);
            if (history.Count + 2 > MaxHistoryMessages)
                throw new BasicException(span, "InferenceConversation exceeds its history message limit. Reset or restore a shorter history.");

            var messages = new JsonArray();
            foreach (JsonObject saved in history.OfType<JsonObject>())
            {
                string text = (string)saved["content"]!;
                // Carry the past tool results as portable context, without issuing new
                // tool requests or sending provider-specific function-call identifiers.
                if (saved["toolCalls"] is JsonArray { Count: > 0 } toolCalls)
                    text += "\n\n[MCP tool calls and results from this completed turn]\n" + toolCalls.ToJsonString();
                messages.Add(Message(Role(saved), text));
            }
            messages.Add(Message("user", prompt));
            CheckHistorySize(messages, span);
            var turn = new PendingTurn(prompt, messages);
            pending = turn;
            return turn;
        }
    }

    private void CommitReply(PendingTurn turn, JsonValue result, SourceSpan span, CancellationToken cancellation)
    {
        var text = result.Get("text", span).GetString(span);
        var audit = result.Get("toolCalls", span).Element;
        Commit(turn, text, ReadToolAudit(audit, span), span, cancellation);
    }

    private void Commit(PendingTurn turn, string text, JsonArray? toolCalls, SourceSpan span, CancellationToken cancellation)
    {
        lock (gate)
        {
            if (!ReferenceEquals(turn, pending))
                throw new BasicException(span, "InferenceConversation request is no longer pending.");
            cancellation.ThrowIfCancellationRequested();
            var updated = (JsonArray)history.DeepClone();
            updated.Add(Message("user", turn.Prompt));
            var assistant = Message("assistant", text);
            if (toolCalls is { Count: > 0 }) assistant["toolCalls"] = toolCalls;
            updated.Add(assistant);
            _ = Snapshot(updated, span); // Every committed history must remain exportable.
            cancellation.ThrowIfCancellationRequested();
            history = updated;
        }
    }

    private void Release(PendingTurn turn)
    {
        lock (gate)
            if (ReferenceEquals(pending, turn)) pending = null;
    }

    internal static JsonArray ReadHistory(JsonValue saved, SourceSpan span)
    {
        if (saved.Element.ValueKind != JsonValueKind.Array || saved.Element.GetArrayLength() > MaxHistoryMessages)
            throw InvalidHistory(span);

        var messages = new JsonArray();
        bool conversationStarted = false;
        string expected = "user";
        foreach (var item in saved.Element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("role", out var roleValue) ||
                roleValue.ValueKind != JsonValueKind.String || !item.TryGetProperty("content", out var contentValue) ||
                contentValue.ValueKind != JsonValueKind.String)
                throw InvalidHistory(span);

            string role = roleValue.GetString()!;
            if (role == "system" && !conversationStarted)
            {
                if (item.TryGetProperty("toolCalls", out _)) throw InvalidHistory(span);
            }
            else
            {
                conversationStarted = true;
                if (role != expected) throw InvalidHistory(span);
                expected = role == "user" ? "assistant" : "user";
            }

            var message = Message(role, contentValue.GetString()!);
            if (item.TryGetProperty("toolCalls", out var calls))
            {
                if (role != "assistant") throw InvalidHistory(span);
                var audit = ReadToolAudit(calls, span);
                if (audit.Count > 0) message["toolCalls"] = audit;
            }
            messages.Add(message);
        }
        if (expected != "user") throw InvalidHistory(span);
        CheckHistorySize(messages, span);
        return messages;
    }

    private static JsonArray ReadToolAudit(JsonElement calls, SourceSpan span)
    {
        if (calls.ValueKind != JsonValueKind.Array || calls.GetArrayLength() > MaxToolAudit) throw InvalidHistory(span);
        var audited = new JsonArray();
        foreach (var item in calls.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(name.GetString()) || !item.TryGetProperty("id", out var id) || id.ValueKind is not (JsonValueKind.String or JsonValueKind.Null) ||
                !item.TryGetProperty("arguments", out var arguments) || arguments.ValueKind != JsonValueKind.Object || !item.TryGetProperty("result", out var result))
                throw InvalidHistory(span);
            audited.Add(new JsonObject
            {
                ["name"] = name.GetString(), ["id"] = id.GetString(), ["arguments"] = JsonNode.Parse(arguments.GetRawText()),
                ["result"] = JsonNode.Parse(result.GetRawText())
            });
        }
        return audited;
    }

    private static JsonObject Message(string role, string text) => new() { ["role"] = role, ["content"] = text };
    private static string Role(JsonNode message) => (string)message["role"]!;
    private static JsonValue Snapshot(JsonArray messages, SourceSpan span)
    {
        try { return JsonValue.Parse(Encoding.UTF8.GetBytes(HistoryText(messages, span))); }
        catch (JsonException) { throw new BasicException(span, "InferenceConversation history exceeds the supported JSON structure limit."); }
    }

    private static void CheckHistorySize(JsonArray history, SourceSpan span) => _ = HistoryText(history, span);

    private static string HistoryText(JsonArray history, SourceSpan span)
    {
        try
        {
            string text = history.ToJsonString();
            if (Encoding.UTF8.GetByteCount(text) > MaxHistoryBytes)
                throw new BasicException(span, "InferenceConversation exceeds its 16 MiB history limit. Reset or restore a shorter history.");
            return text;
        }
        catch (JsonException) { throw new BasicException(span, "InferenceConversation history exceeds the supported JSON structure limit."); }
    }

    private static BasicException InvalidHistory(SourceSpan span) =>
        new(span, "InferenceConversation history requires optional system messages followed by complete user and assistant pairs, with valid tool-call audit data.");
}
