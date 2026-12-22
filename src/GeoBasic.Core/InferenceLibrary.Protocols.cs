using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using JsonValueNode = System.Text.Json.Nodes.JsonValue;

namespace GeoBasic.Core;

internal static partial class InferenceLibrary
{
    private const int MaxToolRounds = 8;
    private const int MaxToolCalls = 32;
    private const int MaxMessageBytes = 16 * 1024 * 1024;
    private const int MaxToolResultBytes = 1024 * 1024;

    private sealed record Tool(string Name, string McpName, string Description, JsonObject Schema);
    private sealed record ToolCall(string Name, string? Id, JsonObject Arguments);
    private sealed record ToolResult(ToolCall Call, JsonValue Result);
    private sealed record ProviderTurn(string Text, string Model, string FinishReason, TokenUsage Usage,
        JsonObject Response, JsonNode Assistant, ToolCall[] Calls);

    private sealed record TokenUsage(long? Input, long? Output, long? Total)
    {
        public TokenUsage Add(TokenUsage other) => new(Sum(Input, other.Input), Sum(Output, other.Output), Sum(Total, other.Total));

        private static long? Sum(long? left, long? right) => left.HasValue && right.HasValue ? checked(left.Value + right.Value) : null;

        public JsonObject ToJson() => new() { ["inputTokens"] = Input, ["outputTokens"] = Output, ["totalTokens"] = Total };
    }

    private sealed record Reply(string Text, string Model, string FinishReason, TokenUsage Usage, JsonArray ToolCalls, JsonObject Response)
    {
        public JsonValue ToJson() => JsonValue.Parse(Encoding.UTF8.GetBytes(new JsonObject
        {
            ["text"] = Text, ["model"] = Model, ["finishReason"] = FinishReason, ["usage"] = Usage.ToJson(),
            ["toolCalls"] = ToolCalls.DeepClone(), ["response"] = Response.DeepClone()
        }.ToJsonString()));
    }

    private static Tool[] ReadTools(BasicMcpServer server, BasicArray allowlist, SourceSpan span, CancellationToken cancellationToken)
    {
        if (allowlist.Length > 64)
            throw new BasicException(span, "Inference accepts at most 64 explicitly allowed MCP tools.");
        var requested = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in allowlist.Values)
        {
            if (value is not string name || string.IsNullOrWhiteSpace(name) || !requested.Add(name))
                throw new BasicException(span, "Inference requires a list of distinct, nonempty MCP tool names.");
        }
        if (requested.Count == 0) return [];

        var advertised = server.ListTools(span, cancellationToken).ToLookup(tool => tool.Name, StringComparer.Ordinal);
        var names = requested.Where(ValidToolName).ToHashSet(StringComparer.Ordinal);
        var tools = new List<Tool>(requested.Count);
        int sequence = 0;
        foreach (string name in requested)
        {
            var matches = advertised[name].ToArray();
            if (matches.Length != 1)
                throw new BasicException(span, "An allowed MCP tool is absent or ambiguous in server discovery.");
            var discovered = matches[0];
            var schema = ParseObject(discovered.InputSchema.ToJson(), "Inference received an invalid MCP tool schema.", span);
            if (Text(schema["type"]) != "object")
                throw new BasicException(span, "Inference requires MCP tools with an object input schema.");
            string alias = name;
            if (!ValidToolName(name))
            {
                do { alias = "geobasic_tool_" + (++sequence).ToString(System.Globalization.CultureInfo.InvariantCulture); }
                while (!names.Add(alias));
            }
            tools.Add(new Tool(alias, name, discovered.Description, schema));
        }
        return tools.ToArray();
    }

    private static bool ValidToolName(string name) => name.Length is > 0 and <= 64 &&
        (char.IsAsciiLetter(name[0]) || name[0] == '_') &&
        name.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');

    private static JsonObject CreateRequest(Dialect dialect, string model, JsonArray messages, long? maxTokens, Tool[] tools)
    {
        if (dialect == Dialect.Responses)
        {
            var request = new JsonObject
            {
                ["model"] = model, ["input"] = messages.DeepClone(), ["store"] = false,
                ["include"] = new JsonArray(JsonValueNode.Create("reasoning.encrypted_content"))
            };
            if (maxTokens.HasValue) request["max_output_tokens"] = maxTokens.Value;
            if (tools.Length != 0)
                request["tools"] = new JsonArray(tools.Select(tool =>
                {
                    var declaration = ToolDescription(tool, "parameters");
                    declaration["type"] = "function";
                    declaration["strict"] = false;
                    return (JsonNode?)declaration;
                }).ToArray());
            return request;
        }
        if (dialect is Dialect.OpenAI or Dialect.Compatible)
        {
            var request = new JsonObject { ["model"] = model, ["messages"] = messages.DeepClone() };
            if (maxTokens.HasValue) request[dialect == Dialect.OpenAI ? "max_completion_tokens" : "max_tokens"] = maxTokens.Value;
            if (tools.Length != 0)
                request["tools"] = new JsonArray(tools.Select(tool => (JsonNode?)new JsonObject
                {
                    ["type"] = "function", ["function"] = ToolDescription(tool, "parameters")
                }).ToArray());
            return request;
        }

        string system = string.Join("\n\n", messages.OfType<JsonObject>().Where(message => Text(message["role"]) == "system")
            .Select(message => Text(message["content"])));
        var conversation = messages.OfType<JsonObject>().Where(message => Text(message["role"]) != "system");
        if (dialect == Dialect.Anthropic)
        {
            var request = new JsonObject
            {
                ["model"] = model, ["messages"] = new JsonArray(conversation.Select(message => message.DeepClone()).ToArray()),
                ["max_tokens"] = maxTokens ?? 1024
            };
            if (system.Length != 0) request["system"] = system;
            if (tools.Length != 0)
                request["tools"] = new JsonArray(tools.Select(tool => (JsonNode?)ToolDescription(tool, "input_schema")).ToArray());
            return request;
        }

        var gemini = new JsonObject
        {
            ["contents"] = new JsonArray(conversation.Select(message => (JsonNode?)GeminiContent(
                Text(message["role"]) == "assistant" ? "model" : "user", Text(message["content"])!)).ToArray())
        };
        if (system.Length != 0) gemini["systemInstruction"] = new JsonObject { ["parts"] = TextParts(system) };
        if (maxTokens.HasValue) gemini["generationConfig"] = new JsonObject { ["maxOutputTokens"] = maxTokens.Value };
        if (tools.Length != 0)
            gemini["tools"] = new JsonArray(new JsonObject
            {
                ["functionDeclarations"] = new JsonArray(tools.Select(tool => (JsonNode?)ToolDescription(tool, "parametersJsonSchema")).ToArray())
            });
        return gemini;
    }

    private static JsonObject ToolDescription(Tool tool, string schemaName) => new()
    {
        ["name"] = tool.Name, ["description"] = tool.Description, [schemaName] = tool.Schema.DeepClone()
    };

    private static JsonArray TextParts(string text) => new(new JsonObject { ["text"] = text });
    private static JsonObject GeminiContent(string role, string text) => new() { ["role"] = role, ["parts"] = TextParts(text) };

    private static Reply SendConversation(BasicApi api, Dialect dialect, string model, JsonObject request, BasicMcpServer? server,
        Tool[] tools, SourceSpan span, CancellationToken cancellationToken)
    {
        string path = dialect switch
        {
            Dialect.Anthropic => "messages",
            Dialect.Gemini => "models/" + Uri.EscapeDataString(model.StartsWith("models/", StringComparison.Ordinal) ? model[7..] : model) + ":generateContent",
            Dialect.Responses => "responses",
            _ => "chat/completions"
        };
        var allowed = tools.ToDictionary(tool => tool.Name, StringComparer.Ordinal);
        var audit = new JsonArray();
        var callIds = new HashSet<string>(StringComparer.Ordinal);
        TokenUsage? total = null;
        for (int round = 0; ; round++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string payload = request.ToJsonString();
            if (Encoding.UTF8.GetByteCount(payload) > MaxMessageBytes)
                throw new BasicException(span, "Inference conversation exceeds its 16 MiB request limit.");
            var response = api.Request("POST", path, payload, "application/json", span, cancellationToken, MaxMessageBytes);
            if (!response.IsSuccess)
                throw new BasicException(span, $"Inference request failed: HTTP {response.StatusCode}.");
            var turn = ReadTurn(dialect, model, ParseObject(response.Body, "Inference received invalid JSON.", span), span);
            try { total = total is null ? turn.Usage : total.Add(turn.Usage); }
            catch (OverflowException) { throw new BasicException(span, "Inference received token usage beyond the Integer range."); }
            if (turn.Calls.Length == 0)
                return new Reply(turn.Text, turn.Model, turn.FinishReason, total, audit, turn.Response);
            if (server is null || round >= MaxToolRounds || audit.Count + turn.Calls.Length > MaxToolCalls)
                throw new BasicException(span, "Inference exceeded its permitted MCP tool-call budget or no MCP tools were supplied.");

            // Check the complete batch before executing any calls. A model can only
            // use tools explicitly allowed by the caller and their advertised names.
            foreach (var call in turn.Calls)
            {
                if (!allowed.ContainsKey(call.Name))
                    throw new BasicException(span, "Inference requested an MCP tool outside the explicit allowlist.");
                if (call.Id is not null && !callIds.Add(call.Id))
                    throw new BasicException(span, "Inference received a duplicate tool-call identifier.");
            }
            var results = new List<ToolResult>(turn.Calls.Length);
            foreach (var call in turn.Calls)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var tool = allowed[call.Name];
                var args = JsonValue.Parse(Encoding.UTF8.GetBytes(call.Arguments.ToJsonString()));
                var result = server.Call(tool.McpName, args, span, cancellationToken);
                if (Encoding.UTF8.GetByteCount(result.ToJson()) > MaxToolResultBytes)
                    throw new BasicException(span, "Inference MCP tool result exceeds its 1 MiB forwarding limit.");
                results.Add(new ToolResult(call, result));
                audit.Add(new JsonObject
                {
                    ["name"] = tool.McpName, ["id"] = call.Id, ["arguments"] = call.Arguments.DeepClone(),
                    ["result"] = JsonNode.Parse(result.ToJson())
                });
            }
            AppendToolResults(dialect, request, turn.Assistant, results);
        }
    }

    private static ProviderTurn ReadTurn(Dialect dialect, string model, JsonObject response, SourceSpan span)
    {
        try
        {
            if (dialect == Dialect.Responses) return ReadResponsesTurn(model, response, span);
            if (dialect is Dialect.OpenAI or Dialect.Compatible)
                return ReadOpenAiTurn(model, response, span);
            return dialect == Dialect.Anthropic ? ReadAnthropicTurn(model, response, span) : ReadGeminiTurn(model, response, span);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or JsonException or OverflowException)
        {
            throw new BasicException(span, "Inference received an invalid provider response.");
        }
    }

    private static ProviderTurn ReadResponsesTurn(string model, JsonObject response, SourceSpan span)
    {
        var output = RequireArray(response["output"], span);
        var text = new StringBuilder();
        var calls = new List<ToolCall>();
        foreach (var item in output)
        {
            var block = RequireObject(item, span);
            switch (Text(block["type"]))
            {
                case "message":
                    foreach (var part in RequireArray(block["content"], span).OfType<JsonObject>())
                    {
                        if (Text(part["type"]) == "output_text") text.Append(Text(part["text"]));
                        if (Text(part["type"]) == "refusal") text.Append(Text(part["refusal"]));
                    }
                    break;
                case "function_call":
                    calls.Add(new ToolCall(RequiredText(block["name"], span), RequiredText(block["call_id"], span),
                        ParseObject(RequiredText(block["arguments"], span), "Inference received invalid tool arguments.", span)));
                    break;
                case "custom_tool_call": throw InvalidToolCall(span);
            }
        }
        string status = Text(response["status"]) ?? "";
        if (status is "failed" or "cancelled") throw new BasicException(span, "Inference provider reported an unsuccessful response.");
        string finish = Text((response["incomplete_details"] as JsonObject)?["reason"]) ?? status;
        return new ProviderTurn(text.ToString(), Text(response["model"]) ?? model, finish,
            Usage(response["usage"] as JsonObject, "input_tokens", "output_tokens", "total_tokens"), response, output.DeepClone(), calls.ToArray());
    }

    private static ProviderTurn ReadOpenAiTurn(string model, JsonObject response, SourceSpan span)
    {
        var choice = FirstObject(response["choices"], span);
        var message = RequireObject(choice["message"], span);
        var calls = new List<ToolCall>();
        if (message["tool_calls"] is JsonArray toolCalls)
        {
            foreach (var item in toolCalls)
            {
                var call = RequireObject(item, span);
                if (Text(call["type"]) != "function") throw InvalidToolCall(span);
                var function = RequireObject(call["function"], span);
                string name = RequiredText(function["name"], span);
                string id = RequiredText(call["id"], span);
                var arguments = ParseObject(RequiredText(function["arguments"], span), "Inference received invalid tool arguments.", span);
                calls.Add(new ToolCall(name, id, arguments));
            }
        }
        else if (message["tool_calls"] is not null) throw InvalidToolCall(span);
        if (message["function_call"] is not null) throw InvalidToolCall(span);
        var assistant = (JsonObject)message.DeepClone();
        assistant["role"] = "assistant";
        var usage = response["usage"] as JsonObject;
        string text = Text(message["content"]) ?? (message["content"] is JsonArray parts ?
            string.Concat(parts.OfType<JsonObject>().Where(part => Text(part["type"]) == "text").Select(part => Text(part["text"]))) :
            Text(message["refusal"]) ?? "");
        return new ProviderTurn(text, Text(response["model"]) ?? model,
            Text(choice["finish_reason"]) ?? "", Usage(usage, "prompt_tokens", "completion_tokens", "total_tokens"), response, assistant, calls.ToArray());
    }

    private static ProviderTurn ReadAnthropicTurn(string model, JsonObject response, SourceSpan span)
    {
        var content = RequireArray(response["content"], span);
        var text = new StringBuilder();
        var calls = new List<ToolCall>();
        foreach (var item in content)
        {
            var block = RequireObject(item, span);
            switch (Text(block["type"]))
            {
                case "text": text.Append(Text(block["text"])); break;
                case "tool_use":
                    calls.Add(new ToolCall(RequiredText(block["name"], span), RequiredText(block["id"], span), RequireObject(block["input"], span)));
                    break;
            }
        }
        var assistant = new JsonObject { ["role"] = "assistant", ["content"] = content.DeepClone() };
        return new ProviderTurn(text.ToString(), Text(response["model"]) ?? model, Text(response["stop_reason"]) ?? "",
            Usage(response["usage"] as JsonObject, "input_tokens", "output_tokens", null), response, assistant, calls.ToArray());
    }

    private static ProviderTurn ReadGeminiTurn(string model, JsonObject response, SourceSpan span)
    {
        var candidate = FirstObject(response["candidates"], span);
        var content = RequireObject(candidate["content"], span);
        var parts = RequireArray(content["parts"], span);
        var text = new StringBuilder();
        var calls = new List<ToolCall>();
        foreach (var item in parts)
        {
            var part = RequireObject(item, span);
            if (!(part["thought"] is JsonValueNode thought && thought.TryGetValue<bool>(out bool isThought) && isThought))
                text.Append(Text(part["text"]));
            if (part["functionCall"] is JsonObject call)
                calls.Add(new ToolCall(RequiredText(call["name"], span), Text(call["id"]),
                    call["args"] is null ? new JsonObject() : RequireObject(call["args"], span)));
            else if (part["functionCall"] is not null) throw InvalidToolCall(span);
        }
        // Keep the complete model content, including opaque thought signatures,
        // when sending tool outputs back to the provider.
        var assistant = (JsonObject)content.DeepClone();
        assistant["role"] = "model";
        return new ProviderTurn(text.ToString(), Text(response["modelVersion"]) ?? model, Text(candidate["finishReason"]) ?? "",
            Usage(response["usageMetadata"] as JsonObject, "promptTokenCount", "candidatesTokenCount", "totalTokenCount"), response, assistant, calls.ToArray());
    }

    private static void AppendToolResults(Dialect dialect, JsonObject request, JsonNode assistant, List<ToolResult> results)
    {
        if (dialect == Dialect.Responses)
        {
            var input = (JsonArray)request["input"]!;
            foreach (var item in (JsonArray)assistant) input.Add(item?.DeepClone());
            foreach (var result in results)
                input.Add(new JsonObject { ["type"] = "function_call_output", ["call_id"] = result.Call.Id, ["output"] = result.Result.ToJson() });
            return;
        }
        var history = (JsonArray)request[dialect == Dialect.Gemini ? "contents" : "messages"]!;
        history.Add(assistant);
        if (dialect is Dialect.OpenAI or Dialect.Compatible)
        {
            foreach (var result in results)
                history.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = result.Call.Id, ["content"] = result.Result.ToJson() });
            return;
        }
        var blocks = new JsonArray();
        foreach (var result in results)
        {
            if (dialect == Dialect.Anthropic)
            {
                bool isError = result.Result.Element.TryGetProperty("isError", out var error) && error.ValueKind == JsonValueKind.True;
                blocks.Add(new JsonObject
                {
                    ["type"] = "tool_result", ["tool_use_id"] = result.Call.Id, ["content"] = result.Result.ToJson(), ["is_error"] = isError
                });
            }
            else
            {
                var functionResponse = new JsonObject { ["name"] = result.Call.Name, ["response"] = JsonNode.Parse(result.Result.ToJson()) };
                if (result.Call.Id is not null) functionResponse["id"] = result.Call.Id;
                blocks.Add(new JsonObject { ["functionResponse"] = functionResponse });
            }
        }
        history.Add(new JsonObject { ["role"] = "user", [dialect == Dialect.Gemini ? "parts" : "content"] = blocks });
    }

    private static TokenUsage Usage(JsonObject? usage, string inputField, string outputField, string? totalField)
    {
        long? input = Count(usage?[inputField]), output = Count(usage?[outputField]);
        long? total = totalField is null ? null : Count(usage?[totalField]);
        if (!total.HasValue && input.HasValue && output.HasValue) total = checked(input.Value + output.Value);
        return new TokenUsage(input, output, total);
    }

    private static long? Count(JsonNode? node) => node is JsonValueNode value && value.TryGetValue<long>(out long count) && count >= 0 ? count : null;
    private static string? Text(JsonNode? node) => node is JsonValueNode value && value.TryGetValue<string>(out string? text) ? text : null;

    private static string RequiredText(JsonNode? node, SourceSpan span) => Text(node) is { Length: > 0 } text ? text : throw InvalidToolCall(span);
    private static JsonObject RequireObject(JsonNode? node, SourceSpan span) => node as JsonObject ?? throw InvalidToolCall(span);
    private static JsonArray RequireArray(JsonNode? node, SourceSpan span) => node as JsonArray ?? throw InvalidToolCall(span);

    private static JsonObject FirstObject(JsonNode? node, SourceSpan span) =>
        node is JsonArray { Count: > 0 } array && array[0] is JsonObject first ? first :
            throw new BasicException(span, "Inference received no response candidate from the provider.");

    private static BasicException InvalidToolCall(SourceSpan span) => new(span, "Inference received an invalid response or tool call.");

    private static JsonObject ParseObject(string json, string errorMessage, SourceSpan span)
    {
        try
        {
            var checkedJson = JsonValue.Parse(Encoding.UTF8.GetBytes(json));
            return JsonNode.Parse(checkedJson.ToJson()) as JsonObject ?? throw new BasicException(span, errorMessage);
        }
        catch (JsonException) { throw new BasicException(span, errorMessage); }
    }
}
