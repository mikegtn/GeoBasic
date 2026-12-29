using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using JsonValueNode = System.Text.Json.Nodes.JsonValue;

namespace GeoBasic.Core;

/// <summary>Bounded local JSON Schema validation for tool inputs and structured model output.</summary>
public sealed class JsonSchemaValidator
{
    private const int MaxSchemaNodes = 4000;
    private const int MaxSchemaDepth = 32;
    private const int MaxChecks = 1_000_000;
    private static readonly HashSet<string> Types = new(StringComparer.Ordinal)
        { "object", "array", "string", "integer", "number", "boolean", "null" };
    private static readonly HashSet<string> Annotations = new(StringComparer.Ordinal)
        { "title", "description", "default", "examples", "$comment", "$schema", "deprecated", "readOnly", "writeOnly" };
    private static readonly HashSet<string> Counts = new(StringComparer.Ordinal)
        { "minLength", "maxLength", "minItems", "maxItems", "minProperties", "maxProperties" };
    private static readonly HashSet<string> Bounds = new(StringComparer.Ordinal)
        { "minimum", "maximum", "exclusiveMinimum", "exclusiveMaximum", "multipleOf" };
    private readonly JsonObject schema;
    private readonly SourceSpan span;
    private readonly CancellationToken cancellation;
    private int nodes;
    private int expandedBytes;

    public JsonSchemaValidator(JsonElement schema, CancellationToken cancellation = default)
        : this(schema, new SourceSpan(1, 1), cancellation) { }

    internal JsonSchemaValidator(JsonElement schema, SourceSpan span, CancellationToken cancellation)
    {
        this.span = span;
        this.cancellation = cancellation;
        string json = schema.GetRawText();
        if (Encoding.UTF8.GetByteCount(json) > 1024 * 1024 || JsonNode.Parse(json) is not JsonObject root)
            throw SchemaError("expected a JSON schema object of at most 1 MiB");
        this.schema = Expand(root, root, [], 0);
        // Resolve references once, without fetching anything outside this document.
        if (Encoding.UTF8.GetByteCount(this.schema.ToJsonString()) > 1024 * 1024)
            throw SchemaError("expanded schema exceeds 1 MiB");
    }

    internal JsonObject ProviderSchema(bool closeObjects, bool portableConstraints = false) =>
        Project(schema, closeObjects, portableConstraints);

    private JsonObject Expand(JsonObject source, JsonObject root, HashSet<string> references, int depth)
    {
        cancellation.ThrowIfCancellationRequested();
        if (++nodes > MaxSchemaNodes || depth > MaxSchemaDepth)
            throw SchemaError("schema is too complex");
        if (source.TryGetPropertyValue("$ref", out var reference))
        {
            string pointer = String(reference, "$ref");
            if (source.Any(pair => pair.Key is not ("$ref" or "$defs" or "definitions") && !Annotations.Contains(pair.Key)))
                throw SchemaError("$ref with sibling constraints is unsupported");
            if (!pointer.StartsWith("#/", StringComparison.Ordinal) || !references.Add(pointer))
                throw SchemaError("only nonrecursive local $ref pointers are supported");
            JsonNode? target = root;
            foreach (string part in pointer[2..].Split('/'))
            {
                string property = Uri.UnescapeDataString(part).Replace("~1", "/").Replace("~0", "~");
                target = target is JsonObject obj ? obj[property] : null;
            }
            if (target is not JsonObject referenced) throw SchemaError("unresolved local $ref pointer");
            var expanded = Expand(referenced, root, references, depth + 1);
            references.Remove(pointer);
            foreach (var annotation in source.Where(pair => pair.Key is "title" or "description"))
            {
                string metadata = String(annotation.Value, annotation.Key);
                Charge(metadata);
                expanded[annotation.Key] = metadata;
            }
            return expanded;
        }
        var result = new JsonObject();
        foreach (var (keyword, value) in source)
        {
            Charge(keyword);
            if (Annotations.Contains(keyword))
            {
                // Metadata that isn't useful in the native format can be excluded
                // without weakening validation of the returned JSON value.
                if (keyword is "title" or "description")
                {
                    string metadata = String(value, keyword);
                    Charge(metadata);
                    result[keyword] = metadata;
                }
                continue;
            }
            if (Counts.Contains(keyword))
            {
                if (value is not JsonValueNode count || !count.TryGetValue<int>(out int n) || n < 0)
                    throw SchemaError($"{keyword} must be a nonnegative Integer");
                result[keyword] = n;
                continue;
            }
            if (Bounds.Contains(keyword))
            {
                if (value is null || !TryExactDecimal(JsonSerializer.SerializeToElement(value), out decimal bound) || keyword == "multipleOf" && bound <= 0)
                    throw SchemaError($"{keyword} must be a finite decimal number in the supported range");
                result[keyword] = value.DeepClone();
                continue;
            }
            switch (keyword)
            {
                case "$defs":
                case "definitions":
                    if (value is not JsonObject definitions || definitions.Any(pair => pair.Value is not JsonObject))
                        throw SchemaError($"{keyword} must map names to schema objects");
                    break;
                case "type":
                    var types = value is JsonArray union ? Strings(union, keyword) : [String(value, keyword)];
                    if (types.Length == 0 || types.Any(type => !Types.Contains(type))) throw SchemaError("unrecognised JSON type");
                    result[keyword] = value!.DeepClone();
                    break;
                case "properties":
                    if (value is not JsonObject properties) throw SchemaError("properties must map names to schema objects");
                    var fields = new JsonObject();
                    foreach (var field in properties)
                    {
                        Charge(field.Key);
                        fields[field.Key] = ExpandChild(field.Value, root, references, depth, keyword);
                    }
                    result[keyword] = fields;
                    break;
                case "required":
                    if (value is not JsonArray required) throw SchemaError("required must be a string array");
                    Strings(required, keyword);
                    Charge(required.ToJsonString());
                    result[keyword] = required.DeepClone();
                    break;
                case "additionalProperties":
                    result[keyword] = value is JsonValueNode flag && flag.TryGetValue<bool>(out _) ? value.DeepClone() :
                        ExpandChild(value, root, references, depth, keyword);
                    break;
                case "items":
                case "not":
                    result[keyword] = ExpandChild(value, root, references, depth, keyword);
                    break;
                case "anyOf":
                case "allOf":
                case "oneOf":
                    if (value is not JsonArray alternatives || alternatives.Count == 0) throw SchemaError($"{keyword} must be a nonempty schema array");
                    result[keyword] = new JsonArray(alternatives.Select(child => (JsonNode?)ExpandChild(child, root, references, depth, keyword)).ToArray());
                    break;
                case "enum":
                    if (value is not JsonArray values || values.Count == 0) throw SchemaError("enum must be a nonempty JSON array");
                    Charge(values.ToJsonString());
                    result[keyword] = values.DeepClone();
                    break;
                case "const":
                    Charge(value?.ToJsonString() ?? "null");
                    result[keyword] = value?.DeepClone();
                    break;
                case "uniqueItems":
                    if (value is not JsonValueNode unique || !unique.TryGetValue<bool>(out _)) throw SchemaError("uniqueItems must be Boolean");
                    result[keyword] = unique.DeepClone();
                    break;
                case "pattern":
                    string pattern = String(value, keyword);
                    if (pattern.Length > 1024) throw SchemaError("pattern exceeds 1024 characters");
                    Charge(pattern);
                    try { _ = new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)); }
                    catch (ArgumentException) { throw SchemaError("invalid regular expression in pattern"); }
                    result[keyword] = pattern;
                    break;
                default: throw SchemaError($"unsupported JSON schema keyword '{keyword}'");
            }
        }
        return result;
    }

    private JsonObject ExpandChild(JsonNode? child, JsonObject root, HashSet<string> references, int depth, string keyword) =>
        child is JsonObject obj ? Expand(obj, root, references, depth + 1) : throw SchemaError($"{keyword} requires schema objects");

    private string String(JsonNode? value, string keyword) =>
        value is JsonValueNode node && node.TryGetValue<string>(out var text) ? text : throw SchemaError($"{keyword} must be a String");

    private string[] Strings(JsonArray value, string keyword)
    {
        string[] strings = value.Select(item => String(item, keyword)).ToArray();
        if (strings.Distinct(StringComparer.Ordinal).Count() != strings.Length) throw SchemaError($"{keyword} contains duplicate entries");
        return strings;
    }

    private BasicException SchemaError(string reason) => new(span, $"Invalid or unsupported JSON schema ({reason}).");

    private void Charge(string text)
    {
        expandedBytes += Encoding.UTF8.GetByteCount(text);
        if (expandedBytes > 1024 * 1024) throw SchemaError("expanded schema exceeds 1 MiB");
    }

    private static bool TryExactDecimal(JsonElement value, out decimal number)
    {
        number = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out number) &&
            JsonElement.DeepEquals(value, JsonSerializer.SerializeToElement(number));
    }

    private static JsonObject Project(JsonObject original, bool closeObjects, bool portableConstraints)
    {
        var result = (JsonObject)original.DeepClone();
        foreach (var key in new[] { "items", "additionalProperties", "not" })
            if (result[key] is JsonObject child) result[key] = Project(child, closeObjects, portableConstraints);
        foreach (var key in new[] { "allOf", "anyOf", "oneOf" })
            if (result[key] is JsonArray branches)
                result[key] = new JsonArray(branches.OfType<JsonObject>().Select(child => (JsonNode?)Project(child, closeObjects, portableConstraints)).ToArray());
        if (result["properties"] is JsonObject properties)
            foreach (var field in properties.ToArray()) properties[field.Key] = Project((JsonObject)field.Value!, closeObjects, portableConstraints);
        if (closeObjects && IsObject(result) && !result.ContainsKey("additionalProperties")) result["additionalProperties"] = false;

        if (portableConstraints)
        {
            // Older Anthropic and compatible model schemas may reject numeric,
            // regex, and cardinality keywords. Keep these constraints in the
            // descriptive instructions and enforce them against the actual reply.
            var projected = new JsonObject();
            foreach (string keyword in Counts.Concat(Bounds).Concat(["pattern", "uniqueItems", "not"]))
            {
                if (!result.TryGetPropertyValue(keyword, out var value)) continue;
                projected[keyword] = value?.DeepClone();
                result.Remove(keyword);
            }
            if (result["oneOf"] is JsonArray alternatives && !result.ContainsKey("anyOf"))
            {
                result.Remove("oneOf");
                result["anyOf"] = alternatives;
            }
            if (projected.Count != 0)
                result["description"] = (Text(result["description"]) ?? "") + " Output must satisfy the following constraints: " + projected.ToJsonString();
        }
        return result;
    }

    private static string? Text(JsonNode? node) => node is JsonValueNode value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool IsObject(JsonObject schema) => Text(schema["type"]) == "object" || schema["properties"] is JsonObject ||
        schema["type"] is JsonArray types && types.Any(type => Text(type) == "object");

    internal static bool SupportsStrictFormat(JsonObject schema)
    {
        if (schema.Any(pair => pair.Key is "allOf" or "oneOf" or "not" or "uniqueItems" or "minProperties" or "maxProperties" or "multipleOf"))
            return false;
        if (IsObject(schema))
        {
            if (schema["additionalProperties"] is not JsonValueNode additional || !additional.TryGetValue<bool>(out bool allowed) || allowed)
                return false;
            var fields = schema["properties"] as JsonObject ?? new JsonObject();
            var required = (schema["required"] as JsonArray)?.Select(node => Text(node)!).ToHashSet(StringComparer.Ordinal) ?? [];
            if (!required.SetEquals(fields.Select(field => field.Key))) return false;
            if (fields.Any(field => !SupportsStrictFormat((JsonObject)field.Value!))) return false;
        }
        if (schema["items"] is JsonObject items && !SupportsStrictFormat(items)) return false;
        return schema["anyOf"] is not JsonArray branches || branches.OfType<JsonObject>().All(SupportsStrictFormat);
    }

    internal void Validate(JsonValue result)
    {
        if (ValidationError(result.Element, cancellation) is not null)
            throw new BasicException(span, "Inference structured response failed JSON schema validation.");
    }

    /// <summary>Return a diagnostic using declared field names only, or null for valid input.</summary>
    public string? ValidationError(JsonElement value, CancellationToken cancellation = default) =>
        new Validation(span, cancellation).Check(value, schema, "$");

    // A compiled schema can be shared across requests. The work budget, cancellation
    // token and failure location belong to one validation, including all alternatives.
    private sealed class Validation(SourceSpan span, CancellationToken cancellation)
    {
        private int checks;

        private void CheckBudget()
        {
            cancellation.ThrowIfCancellationRequested();
            if (++checks > MaxChecks) throw new BasicException(span, "JSON schema validation exceeds its complexity limit.");
        }

        internal string? Check(JsonElement value, JsonObject rule, string path)
        {
            CheckBudget();
            if (rule["type"] is JsonArray types && !types.Any(type => MatchesType(value, Text(type)!)))
                return $"{path} has the wrong JSON type.";
            if (Text(rule["type"]) is { } typeName && !MatchesType(value, typeName))
                return $"{path} must have JSON type {typeName}.";
            if (rule.TryGetPropertyValue("const", out var constant) && !JsonElement.DeepEquals(value, JsonSerializer.SerializeToElement(constant)))
                return $"{path} must match the declared constant.";
            if (rule["enum"] is JsonArray values && !values.Any(option => MatchesEnum(value, option)))
                return $"{path} is outside the allowed set.";
            if (rule["anyOf"] is JsonArray any && !any.OfType<JsonObject>().Any(branch => Check(value, branch, path) is null))
                return $"{path} must match one of the declared alternatives.";
            if (rule["allOf"] is JsonArray all)
                foreach (var branch in all.OfType<JsonObject>())
                    if (Check(value, branch, path) is { } error) return error;
            if (rule["oneOf"] is JsonArray one && one.OfType<JsonObject>().Count(branch => Check(value, branch, path) is null) != 1)
                return $"{path} must match exactly one alternative.";
            if (rule["not"] is JsonObject negated && Check(value, negated, path) is null)
                return $"{path} matches an excluded value.";

            return value.ValueKind switch
            {
                JsonValueKind.Object => CheckObject(value, rule, path),
                JsonValueKind.Array => CheckArray(value, rule, path),
                JsonValueKind.String => CheckString(value.GetString()!, rule, path),
                JsonValueKind.Number when !MatchesNumber(value, rule) => $"{path} violates a numeric constraint.",
                _ => null
            };
        }

        private bool MatchesEnum(JsonElement value, JsonNode? option)
        {
            CheckBudget();
            return JsonElement.DeepEquals(value, JsonSerializer.SerializeToElement(option));
        }

        private static string Field(string path, string name) =>
            name.Length is > 0 and <= 64 && name.All(c => char.IsLetterOrDigit(c) || c is '_' or '-')
                ? $"{path}.{name}" : $"{path}.*";

        private string? CheckObject(JsonElement value, JsonObject rule, string path)
        {
            if (rule["required"] is JsonArray required)
            {
                foreach (var name in required)
                {
                    CheckBudget();
                    string key = Text(name)!;
                    if (!value.TryGetProperty(key, out _)) return $"{Field(path, key)} is required.";
                }
            }
            int count = 0;
            foreach (var property in value.EnumerateObject())
            {
                CheckBudget();
                count++;
                if ((rule["properties"] as JsonObject)?[property.Name] is JsonObject field)
                {
                    if (Check(property.Value, field, Field(path, property.Name)) is { } error) return error;
                }
                else if (rule["additionalProperties"] is JsonObject additional)
                {
                    if (Check(property.Value, additional, $"{path}.*") is { } error) return error;
                }
                else if (rule["additionalProperties"] is JsonValueNode flag && flag.TryGetValue<bool>(out bool allowed) && !allowed)
                    return $"{path} contains an unexpected property.";
            }
            return Within(count, rule, "minProperties", "maxProperties") ? null : $"{path} has the wrong number of properties.";
        }

        private string? CheckArray(JsonElement value, JsonObject rule, string path)
        {
            if (!Within(value.GetArrayLength(), rule, "minItems", "maxItems")) return $"{path} has the wrong number of items.";
            if (rule["items"] is JsonObject itemRule)
            {
                int index = 0;
                foreach (var item in value.EnumerateArray())
                    if (Check(item, itemRule, $"{path}[{index++}]") is { } error) return error;
            }
            if (rule["uniqueItems"] is JsonValueNode flag && flag.TryGetValue<bool>(out bool unique) && unique)
            {
                var seen = new List<JsonElement>();
                foreach (var item in value.EnumerateArray())
                {
                    foreach (var previous in seen)
                    {
                        CheckBudget();
                        if (JsonElement.DeepEquals(previous, item)) return $"{path} must contain unique items.";
                    }
                    seen.Add(item);
                }
            }
            return null;
        }

        private string? CheckString(string value, JsonObject rule, string path)
        {
            int length = 0;
            foreach (var rune in value.EnumerateRunes()) length++;
            if (!Within(length, rule, "minLength", "maxLength")) return $"{path} has an invalid string length.";
            if (Text(rule["pattern"]) is not { } pattern) return null;
            try
            {
                return Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))
                    ? null : $"{path} does not match the required pattern.";
            }
            catch (RegexMatchTimeoutException) { throw new BasicException(span, "JSON schema pattern exceeded its evaluation limit."); }
        }
    }

    private static bool Within(int size, JsonObject rule, string min, string max) =>
        (rule[min] is null || size >= rule[min]!.GetValue<int>()) && (rule[max] is null || size <= rule[max]!.GetValue<int>());

    private static bool MatchesType(JsonElement value, string type) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => value.ValueKind == JsonValueKind.Null,
        "number" => value.ValueKind == JsonValueKind.Number,
        "integer" => value.ValueKind == JsonValueKind.Number && IntegerNumber(value.GetRawText()),
        _ => false
    };

    private static bool IntegerNumber(string raw)
    {
        int exponentIndex = raw.IndexOfAny(['e', 'E']);
        string significand = exponentIndex < 0 ? raw : raw[..exponentIndex];
        int dot = significand.IndexOf('.');
        long fractionDigits = dot < 0 ? 0 : significand.Length - dot - 1;
        int trailingZeros = 0;
        for (int i = significand.Length - 1; i >= 0; i--)
        {
            if (significand[i] == '.') continue;
            if (significand[i] != '0') break;
            trailingZeros++;
        }
        if (!significand.Any(character => character is >= '1' and <= '9')) return true;
        long exponent = 0;
        if (exponentIndex >= 0 && !long.TryParse(raw.AsSpan(exponentIndex + 1), System.Globalization.CultureInfo.InvariantCulture, out exponent))
            return raw[exponentIndex + 1] != '-';
        return exponent >= fractionDigits - trailingZeros;
    }

    private static bool MatchesNumber(JsonElement value, JsonObject rule)
    {
        if (!Bounds.Any(rule.ContainsKey)) return true;
        // Decimal-bound comparisons are exact. Fail validation if a provider
        // produces an out-of-range number or more precision than can be tested.
        if (!TryExactDecimal(value, out decimal number)) return false;
        foreach (string keyword in Bounds)
        {
            if (rule[keyword] is not { } constraint) continue;
            if (!TryExactDecimal(JsonSerializer.SerializeToElement(constraint), out decimal bound)) return false;
            bool valid = keyword switch
            {
                "minimum" => number >= bound,
                "maximum" => number <= bound,
                "exclusiveMinimum" => number > bound,
                "exclusiveMaximum" => number < bound,
                _ => number % bound == 0
            };
            if (!valid) return false;
        }
        return true;
    }
}
