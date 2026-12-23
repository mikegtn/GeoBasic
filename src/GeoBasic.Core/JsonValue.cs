using System.Buffers;
using System.Text.Json;

namespace GeoBasic.Core;

/// <summary>An immutable JSON value, including a distinct JSON null.</summary>
internal sealed class JsonValue
{
    private JsonValue(JsonElement element) => Element = element.Clone();

    public JsonElement Element { get; }

    // The source element belongs to a validated JsonValue. Take independent ownership
    // when a typed JSON document contains a JsonValue member.
    internal static JsonValue FromElement(JsonElement element) => new(element);

    public static JsonValue Parse(ReadOnlyMemory<byte> utf8)
    {
        // Portable bytecode metadata permits syntax trees up to this depth.
        // Keep the general JSON reader bounded while accommodating those trees.
        using var document = JsonDocument.Parse(utf8, new JsonDocumentOptions { MaxDepth = 256 });
        Validate(document.RootElement);
        return new JsonValue(document.RootElement);
    }

    private static void Validate(JsonElement element)
    {
        try
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.String:
                    _ = element.GetString();
                    break;
                case JsonValueKind.Object:
                    var keys = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var property in element.EnumerateObject())
                    {
                        if (!keys.Add(property.Name))
                            throw new JsonException($"JSON object contains duplicate key '{property.Name}'.");
                        Validate(property.Value);
                    }
                    break;
                case JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray())
                        Validate(item);
                    break;
            }
        }
        catch (InvalidOperationException exception)
        {
            throw new JsonException("JSON contains an invalid Unicode string.", exception);
        }
    }

    public string ToJson() => Element.GetRawText();

    public string Kind => Element.ValueKind.ToString();

    public JsonValue Get(string key, SourceSpan span)
    {
        RequireKind(JsonValueKind.Object, "JsonGet", span);
        if (!Element.TryGetProperty(key, out var value))
            throw new BasicException(span, $"JSON object has no key '{key}'.");
        return new JsonValue(value);
    }

    public JsonValue At(long index, SourceSpan span)
    {
        RequireKind(JsonValueKind.Array, "JsonAt", span);
        int count = Element.GetArrayLength();
        if (index < 0 || index >= count)
            throw new BasicException(span, $"JSON array index {index} is out of bounds for length {count}.");
        return new JsonValue(Element[(int)index]);
    }

    public BasicArray Keys(SourceSpan span)
    {
        RequireKind(JsonValueKind.Object, "JsonKeys", span);
        var keys = Element.EnumerateObject().Select(property => (object?)property.Name)
            .Take(BasicArray.MaxLength + 1).ToArray();
        return BasicArray.FromValues("String", keys, span);
    }

    public long Length(SourceSpan span) => Element.ValueKind switch
    {
        JsonValueKind.Array => Element.GetArrayLength(),
        JsonValueKind.Object => Element.EnumerateObject().LongCount(),
        _ => throw new BasicException(span, $"JsonLength expects a JSON array or object, but received {Kind}.")
    };

    public string GetString(SourceSpan span)
    {
        RequireKind(JsonValueKind.String, "JsonString", span);
        // A parsed JSON string can contain an unpaired escaped surrogate. Report
        // its invalid representation as a language error at the calling routine.
        try
        {
            return Element.GetString()!;
        }
        catch (InvalidOperationException)
        {
            throw new BasicException(span, "JsonString encountered an invalid Unicode string.");
        }
    }

    public long GetInteger(SourceSpan span)
    {
        if (Element.ValueKind != JsonValueKind.Number || !Element.TryGetInt64(out long value))
            throw new BasicException(span, "JsonInt expects a JSON number representable as an Integer.");
        return value;
    }

    public double GetDouble(SourceSpan span)
    {
        if (Element.ValueKind != JsonValueKind.Number ||
            !Element.TryGetDouble(out double value) || !double.IsFinite(value))
            throw new BasicException(span, "JsonDbl expects a finite JSON number representable as a Double.");
        return value;
    }

    public bool GetBoolean(SourceSpan span) => Element.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw new BasicException(span, $"JsonBool expects a JSON Boolean, but received {Kind}.")
    };

    public static JsonValue Build(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            write(writer);
            writer.Flush();
        }
        return Parse(buffer.WrittenMemory);
    }

    public JsonValue Set(string key, JsonValue value, SourceSpan span)
    {
        RequireKind(JsonValueKind.Object, "JsonSet", span);
        return Build(writer =>
        {
            writer.WriteStartObject();
            bool replaced = false;
            foreach (var property in Element.EnumerateObject())
            {
                if (!property.NameEquals(key))
                {
                    property.WriteTo(writer);
                    continue;
                }
                writer.WritePropertyName(key);
                value.Element.WriteTo(writer);
                replaced = true;
            }
            if (!replaced)
            {
                writer.WritePropertyName(key);
                value.Element.WriteTo(writer);
            }
            writer.WriteEndObject();
        });
    }

    public JsonValue Append(JsonValue value, SourceSpan span)
    {
        RequireKind(JsonValueKind.Array, "JsonAppend", span);
        return Build(writer =>
        {
            writer.WriteStartArray();
            foreach (var item in Element.EnumerateArray())
                item.WriteTo(writer);
            value.Element.WriteTo(writer);
            writer.WriteEndArray();
        });
    }

    private void RequireKind(JsonValueKind expected, string routine, SourceSpan span)
    {
        if (Element.ValueKind != expected)
            throw new BasicException(span, $"{routine} expects a JSON {expected}, but received {Kind}.");
    }
}
