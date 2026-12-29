using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GeoBasic.Core;

internal static partial class InferenceLibrary
{
    private static JsonValue SendStructured(Dialect dialect, BasicApi api, string model, JsonArray messages,
        JsonValue schema, long? maxTokens, SourceSpan span, CancellationToken cancellation)
    {
        var validation = new JsonSchemaValidator(schema.Element, span, cancellation);
        var formatSchema = validation.ProviderSchema(dialect != Dialect.Gemini, portableConstraints: dialect == Dialect.Anthropic);
        // OpenAI's schema mode requires an object at its root. Wrap other JSON
        // shapes before dispatch, then extract the exact requested value.
        bool wrap = dialect != Dialect.Gemini && (Text(formatSchema["type"]) != "object" || formatSchema.ContainsKey("anyOf"));
        if (wrap)
        {
            formatSchema = new JsonObject
            {
                ["type"] = "object", ["properties"] = new JsonObject { ["value"] = formatSchema },
                ["required"] = new JsonArray("value"), ["additionalProperties"] = false
            };
        }
        var request = CreateRequest(dialect, model, messages, maxTokens, []);
        var format = new JsonObject { ["type"] = "json_schema", ["schema"] = formatSchema };
        if (dialect == Dialect.Gemini)
        {
            format.Remove("schema");
            var config = request["generationConfig"] as JsonObject;
            if (config is null) request["generationConfig"] = config = new JsonObject();
            config["responseMimeType"] = "application/json";
            config["responseJsonSchema"] = formatSchema;
        }
        else if (dialect == Dialect.Anthropic)
        {
            request["output_config"] = new JsonObject { ["format"] = format };
        }
        else
        {
            // Strict mode has extra requirements on required properties and
            // closed objects. Non-strict schema mode still receives the schema;
            // both modes must pass the same independent local validation.
            format["strict"] = JsonSchemaValidator.SupportsStrictFormat(formatSchema);
            format["name"] = "geobasic_output";
            if (dialect == Dialect.Responses)
                request["text"] = new JsonObject { ["format"] = format };
            else
            {
                format.Remove("type");
                request["response_format"] = new JsonObject { ["type"] = "json_schema", ["json_schema"] = format };
            }
        }

        var reply = SendConversation(api, dialect, model, request, null, [], span, cancellation);
        RequireStructuredCompletion(dialect, reply, span);
        try
        {
            var result = JsonValue.Parse(Encoding.UTF8.GetBytes(reply.Text));
            if (wrap)
            {
                if (result.Element.ValueKind != JsonValueKind.Object || result.Element.EnumerateObject().Count() != 1 ||
                    !result.Element.TryGetProperty("value", out var value))
                    throw new BasicException(span, "Inference structured response failed JSON schema validation.");
                result = JsonValue.FromElement(value);
            }
            validation.Validate(result);
            return result;
        }
        catch (JsonException)
        {
            throw new BasicException(span, "Inference received an invalid structured JSON response.");
        }
    }

    private static void RequireStructuredCompletion(Dialect dialect, Reply reply, SourceSpan span)
    {
        bool complete = dialect switch
        {
            Dialect.Responses => reply.FinishReason == "completed",
            Dialect.Anthropic => reply.FinishReason == "end_turn",
            Dialect.Gemini => reply.FinishReason == "STOP",
            _ => reply.FinishReason == "stop"
        };
        if (!complete)
            throw new BasicException(span, "Inference structured response did not complete successfully.");

        bool refusal = false;
        if (dialect == Dialect.Responses && reply.Response["output"] is JsonArray output)
            refusal = output.OfType<JsonObject>().Any(item => item["content"] is JsonArray content &&
                content.OfType<JsonObject>().Any(part => Text(part["type"]) == "refusal"));
        if (dialect is Dialect.OpenAI or Dialect.Compatible)
        {
            var message = FirstObject(reply.Response["choices"], span)["message"] as JsonObject;
            refusal = message?["refusal"] is not null || (message?["content"] is JsonArray parts &&
                parts.OfType<JsonObject>().Any(part => Text(part["type"]) == "refusal"));
        }
        if (refusal) throw new BasicException(span, "Inference structured response was refused by the provider.");
    }
}
