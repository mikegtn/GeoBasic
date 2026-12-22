using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using JsonValueNode = System.Text.Json.Nodes.JsonValue;

namespace GeoBasic.Core;

internal static partial class InferenceLibrary
{
    private static BasicInferenceStream StartStream(Dialect dialect, BasicApi api, string model, JsonArray messages,
        long? maxTokens, SourceSpan span, CancellationToken cancellation, Action<JsonValue>? onComplete = null,
        Action? onClosed = null)
    {
        var request = CreateRequest(dialect, model, messages, maxTokens, []);
        if (dialect != Dialect.Gemini) request["stream"] = true;
        if (dialect == Dialect.OpenAI) request["stream_options"] = new JsonObject { ["include_usage"] = true };
        string payload = request.ToJsonString();
        if (Encoding.UTF8.GetByteCount(payload) > MaxMessageBytes)
            throw new BasicException(span, "Inference conversation exceeds its 16 MiB request limit.");

        string path = dialect switch
        {
            Dialect.Anthropic => "messages",
            Dialect.Responses => "responses",
            Dialect.Gemini => "models/" + Uri.EscapeDataString(model.StartsWith("models/", StringComparison.Ordinal) ? model[7..] : model) +
                ":streamGenerateContent?alt=sse",
            _ => "chat/completions"
        };
        var timeout = TimeSpan.FromMinutes(5);
        long started = Stopwatch.GetTimestamp();
        using var openingDeadline = new CancellationTokenSource(timeout);
        HttpResponseMessage? response = null;
        bool transferred = false;
        try
        {
            // A Wait or Async sender can finish as soon as it opens the stream.
            // Its cancellation token is needed for opening, while subsequent reads
            // use their own caller's cancellation and the stream's shared deadline.
            using var opening = CancellationTokenSource.CreateLinkedTokenSource(cancellation, openingDeadline.Token);
            response = api.OpenEventStream(path, payload, MaxMessageBytes, span, opening.Token);
            var body = response.Content.ReadAsStreamAsync(opening.Token).GetAwaiter().GetResult();
            opening.Token.ThrowIfCancellationRequested();
            TimeSpan remaining = timeout - Stopwatch.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero) throw new BasicException(span, "Inference stream timed out while opening.");
            var stream = new BasicInferenceStream(response, body, remaining, MaxMessageBytes,
                new StreamingProtocol(dialect, model).Process, onComplete, onClosed);
            transferred = true;
            return stream;
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new BasicException(span, "Inference stream timed out while opening.");
        }
        catch (Exception error) when (error is IOException or HttpRequestException or InvalidOperationException or ArgumentException)
        {
            throw new BasicException(span, "Inference could not open the provider's response stream.");
        }
        finally
        {
            if (!transferred)
            {
                response?.Dispose();
            }
        }
    }

    /// <summary>Consumes provider events and constructs the final provider-format response.</summary>
    private sealed class StreamingProtocol(Dialect dialect, string model)
    {
        private readonly StringBuilder output = new();
        private readonly JsonObject envelope = new();
        private readonly JsonObject usage = new();
        private readonly SortedDictionary<long, StringBuilder> anthropicText = new();
        private readonly Dictionary<long, string> anthropicBlocks = new();
        private readonly HashSet<long> anthropicStopped = new();
        private string actualModel = model;
        private string? finish;
        private bool anthropicStarted;
        private JsonObject? geminiCandidate;

        internal InferenceStreamUpdate Process(InferenceEvent? item, SourceSpan span)
        {
            if (item is null)
            {
                if (dialect == Dialect.Compatible && finish is not null) return FinishChat();
                if (dialect == Dialect.Gemini && finish is not null) return FinishGemini();
                throw new BasicException(span, "Inference stream ended before the provider's completion event.");
            }
            if (item.Kind == "error") throw ProviderError(span);
            if (item.Kind == "ping") return new InferenceStreamUpdate();
            if (item.Data.Trim() == "[DONE]")
            {
                if (dialect is not (Dialect.OpenAI or Dialect.Compatible) || finish is null)
                    throw new BasicException(span, "Inference stream ended before the provider supplied its finish reason.");
                return FinishChat();
            }
            if (item.Data.Length == 0) return new InferenceStreamUpdate();
            var data = ParseObject(item.Data, "Inference stream received invalid event JSON.", span);
            if (data["error"] is not null || Text(data["type"]) == "error") throw ProviderError(span);
            return dialect switch
            {
                Dialect.Responses => ResponsesEvent(item, data, span),
                Dialect.Anthropic => AnthropicEvent(item, data, span),
                Dialect.Gemini => GeminiEvent(data, span),
                _ => ChatEvent(data, span)
            };
        }

        private InferenceStreamUpdate ChatEvent(JsonObject data, SourceSpan span)
        {
            actualModel = Text(data["model"]) ?? actualModel;
            CopyMetadata(data, "id", "created", "system_fingerprint", "service_tier");
            MergeUsage(data["usage"] as JsonObject);
            string? delta = null;
            foreach (var item in RequireArray(data["choices"], span))
            {
                var choice = RequireObject(item, span);
                if (Count(choice["index"]) is > 0) continue;
                if (choice["delta"] is JsonObject part)
                {
                    if (part["tool_calls"] is not (null or JsonArray { Count: 0 }) || part["function_call"] is not null)
                        throw UnexpectedTool(span);
                    if (part["content"] is JsonArray textParts)
                    {
                        delta = string.Concat(textParts.OfType<JsonObject>().Where(text => Text(text["type"]) == "text")
                            .Select(text => StreamText(text["text"], span)));
                    }
                    else delta = StreamText(part["content"], span) ?? StreamText(part["refusal"], span);
                }
                else if (choice["delta"] is not null) throw InvalidStreamingEvent(span);

                if (finish is not null && !string.IsNullOrEmpty(delta)) throw InvalidStreamingEvent(span);

                if (Text(choice["finish_reason"]) is { Length: > 0 } reason)
                {
                    if (reason is "tool_calls" or "function_call") throw UnexpectedTool(span);
                    finish = reason;
                }
                // The request asks for a single candidate. Never concatenate alternatives.
                break;
            }
            return Emit(delta);
        }

        private InferenceStreamUpdate FinishChat()
        {
            envelope["object"] = "chat.completion";
            envelope["model"] = actualModel;
            envelope["choices"] = new JsonArray(new JsonObject
            {
                ["index"] = 0, ["finish_reason"] = finish,
                ["message"] = Message("assistant", output.ToString())
            });
            envelope["usage"] = usage.DeepClone();
            return Complete(Usage(usage, "prompt_tokens", "completion_tokens", "total_tokens"));
        }

        private InferenceStreamUpdate ResponsesEvent(InferenceEvent item, JsonObject data, SourceSpan span)
        {
            string? type = Text(data["type"]) ?? item.Kind;
            switch (type)
            {
                case "response.output_text.delta":
                case "response.refusal.delta":
                    return Emit(Text(data["delta"]) ?? throw InvalidStreamingEvent(span));
                case "response.output_item.added":
                case "response.output_item.done":
                    if (data["item"] is JsonObject block && Text(block["type"]) is "function_call" or "custom_tool_call")
                        throw UnexpectedTool(span);
                    return new InferenceStreamUpdate();
                case "response.failed":
                case "response.cancelled":
                    throw ProviderError(span);
                case "response.completed":
                case "response.incomplete":
                    var final = ReadTurn(dialect, actualModel, RequireObject(data["response"], span), span);
                    if (final.Calls.Length != 0) throw UnexpectedTool(span);
                    if (!final.Text.StartsWith(output.ToString(), StringComparison.Ordinal))
                        throw new BasicException(span, "Inference stream final response disagrees with its text events.");
                    string remaining = final.Text[output.Length..];
                    string finishReason = final.FinishReason.Length != 0 ? final.FinishReason :
                        type == "response.completed" ? "completed" : "incomplete";
                    return new InferenceStreamUpdate(remaining.Length == 0 ? null : remaining,
                        new Reply(final.Text, final.Model, finishReason, final.Usage, [], final.Response).ToJson());
                case null: throw InvalidStreamingEvent(span);
                default: return new InferenceStreamUpdate(); // lifecycle, annotation and reasoning events
            }
        }

        private InferenceStreamUpdate AnthropicEvent(InferenceEvent item, JsonObject data, SourceSpan span)
        {
            string? type = Text(data["type"]) ?? item.Kind;
            switch (type)
            {
                case "message_start":
                    if (anthropicStarted) throw InvalidStreamingEvent(span);
                    var message = RequireObject(data["message"], span);
                    actualModel = Text(message["model"]) ?? actualModel;
                    CopyMetadata(message, "id", "type", "role", "stop_sequence");
                    MergeUsage(message["usage"] as JsonObject);
                    anthropicStarted = true;
                    break;
                case "content_block_start":
                    long index = AnthropicIndex(data, span);
                    var block = RequireObject(data["content_block"], span);
                    string blockType = Text(block["type"]) ?? throw InvalidStreamingEvent(span);
                    if (blockType is "tool_use" or "server_tool_use") throw UnexpectedTool(span);
                    if (!anthropicBlocks.TryAdd(index, blockType)) throw InvalidStreamingEvent(span);
                    if (blockType == "text")
                    {
                        string text = Text(block["text"]) ?? throw InvalidStreamingEvent(span);
                        anthropicText[index] = new StringBuilder(text);
                        return Emit(text);
                    }
                    break;
                case "content_block_delta":
                    long deltaIndex = AnthropicIndex(data, span);
                    var delta = RequireObject(data["delta"], span);
                    if (!anthropicBlocks.ContainsKey(deltaIndex) || anthropicStopped.Contains(deltaIndex)) throw InvalidStreamingEvent(span);
                    if (Text(delta["type"]) == "text_delta")
                    {
                        if (!anthropicText.TryGetValue(deltaIndex, out var builder)) throw InvalidStreamingEvent(span);
                        string text = Text(delta["text"]) ?? throw InvalidStreamingEvent(span);
                        builder.Append(text);
                        return Emit(text);
                    }
                    break;
                case "content_block_stop":
                    long stopIndex = AnthropicIndex(data, span);
                    if (!anthropicBlocks.ContainsKey(stopIndex) || !anthropicStopped.Add(stopIndex)) throw InvalidStreamingEvent(span);
                    break;
                case "message_delta":
                    if (!anthropicStarted) throw InvalidStreamingEvent(span);
                    var change = RequireObject(data["delta"], span);
                    finish = Text(change["stop_reason"]) ?? finish;
                    if (finish == "tool_use") throw UnexpectedTool(span);
                    CopyMetadata(change, "stop_sequence", "stop_details");
                    MergeUsage(data["usage"] as JsonObject);
                    break;
                case "message_stop":
                    if (!anthropicStarted || finish is null || anthropicBlocks.Count != anthropicStopped.Count)
                        throw InvalidStreamingEvent(span);
                    envelope["role"] = "assistant";
                    envelope["model"] = actualModel;
                    envelope["stop_reason"] = finish;
                    envelope["content"] = new JsonArray(anthropicText.Values.Select(text => (JsonNode?)new JsonObject
                    {
                        ["type"] = "text", ["text"] = text.ToString()
                    }).ToArray());
                    envelope["usage"] = usage.DeepClone();
                    return Complete(Usage(usage, "input_tokens", "output_tokens", null));
                case null: throw InvalidStreamingEvent(span);
            }
            return new InferenceStreamUpdate();
        }

        private long AnthropicIndex(JsonObject data, SourceSpan span) => anthropicStarted && Count(data["index"]) is long index ?
            index : throw InvalidStreamingEvent(span);

        private InferenceStreamUpdate GeminiEvent(JsonObject data, SourceSpan span)
        {
            actualModel = Text(data["modelVersion"]) ?? actualModel;
            CopyMetadata(data, "responseId", "promptFeedback", "modelStage", "createTime");
            MergeUsage(data["usageMetadata"] as JsonObject);
            if (data["candidates"] is null) return new InferenceStreamUpdate();
            foreach (var item in RequireArray(data["candidates"], span))
            {
                var candidate = RequireObject(item, span);
                if (Count(candidate["index"]) is > 0) continue;
                geminiCandidate = (JsonObject)candidate.DeepClone();
                string? reason = Text(candidate["finishReason"]);
                if (reason is { Length: > 0 } && reason != "FINISH_REASON_UNSPECIFIED") finish = reason;
                if (candidate["content"] is null) return new InferenceStreamUpdate();
                var parts = RequireArray(RequireObject(candidate["content"], span)["parts"], span);
                var delta = new StringBuilder();
                foreach (var partValue in parts)
                {
                    var part = RequireObject(partValue, span);
                    if (part["functionCall"] is not null) throw UnexpectedTool(span);
                    if (!(part["thought"] is JsonValueNode thought && thought.TryGetValue<bool>(out bool isThought) && isThought))
                        delta.Append(StreamText(part["text"], span));
                }
                return Emit(delta.ToString());
            }
            return new InferenceStreamUpdate();
        }

        private InferenceStreamUpdate FinishGemini()
        {
            var candidate = geminiCandidate ?? new JsonObject { ["index"] = 0 };
            candidate["finishReason"] = finish;
            candidate["content"] = GeminiContent("model", output.ToString());
            envelope["modelVersion"] = actualModel;
            envelope["candidates"] = new JsonArray(candidate);
            envelope["usageMetadata"] = usage.DeepClone();
            return Complete(Usage(usage, "promptTokenCount", "candidatesTokenCount", "totalTokenCount"));
        }

        private InferenceStreamUpdate Emit(string? delta)
        {
            if (string.IsNullOrEmpty(delta)) return new InferenceStreamUpdate();
            output.Append(delta);
            return new InferenceStreamUpdate(delta);
        }

        private InferenceStreamUpdate Complete(TokenUsage tokens) => new(Result:
            new Reply(output.ToString(), actualModel, finish!, tokens, [], envelope).ToJson());

        private void CopyMetadata(JsonObject data, params string[] keys)
        {
            foreach (string key in keys)
                if (data.ContainsKey(key)) envelope[key] = data[key]?.DeepClone();
        }

        private void MergeUsage(JsonObject? data)
        {
            if (data is null) return;
            foreach (var item in data) usage[item.Key] = item.Value?.DeepClone();
        }

        private static string? StreamText(JsonNode? value, SourceSpan span) => value is null ? null :
            Text(value) ?? throw InvalidStreamingEvent(span);

        private static BasicException ProviderError(SourceSpan span) => new(span, "Inference provider reported an unsuccessful streaming response.");
        private static BasicException InvalidStreamingEvent(SourceSpan span) => new(span, "Inference stream received an invalid provider event.");
        private static BasicException UnexpectedTool(SourceSpan span) => new(span, "Inference stream received a tool call without a tool allowlist.");
    }
}
