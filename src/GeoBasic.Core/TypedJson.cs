using System.Globalization;
using System.Text;
using System.Text.Json;

namespace GeoBasic.Core;

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        private const int MaxTypedJsonDepth = 64;
        private static readonly Encoding TypedJsonUtf8 = new UTF8Encoding(false, true);

        private string SerializeTypedJson(object? value, SourceSpan span)
        {
            try
            {
                var ancestors = new HashSet<object>(ReferenceEqualityComparer.Instance);
                return JsonValue.Build(writer => WriteTypedJson(writer, value, "$", 0, ancestors, span)).ToJson();
            }
            catch (JsonException error)
            {
                throw TypedJsonError(span, "$", $"Cannot serialise JSON: {error.Message}");
            }
        }

        private void WriteTypedJson(Utf8JsonWriter writer, object? value, string path, int depth,
            HashSet<object> ancestors, SourceSpan span)
        {
            CheckAsyncCancellation();
            CheckTypedJsonDepth(depth, span, path);
            switch (value)
            {
                case null:
                    writer.WriteNullValue();
                    return;
                case long integer:
                    writer.WriteNumberValue(integer);
                    return;
                case double number when double.IsFinite(number):
                    writer.WriteNumberValue(number);
                    return;
                case double:
                    throw TypedJsonError(span, path, "JSON requires a finite Double.");
                case bool boolean:
                    writer.WriteBooleanValue(boolean);
                    return;
                case string text:
                    CheckTypedJsonText(text, span, path);
                    writer.WriteStringValue(text);
                    return;
                case DateTimeOffset date:
                    writer.WriteStringValue(date.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture));
                    return;
                case TimeSpan duration:
                    writer.WriteStringValue(duration.ToString("c", CultureInfo.InvariantCulture));
                    return;
                case BasicEnum enumeration:
                    writer.WriteStringValue(enumeration.MemberName);
                    return;
                case JsonValue json:
                    json.Element.WriteTo(writer);
                    return;
            }

            if (!ancestors.Add(value))
                throw TypedJsonError(span, path, "A cyclic reference cannot be serialised.");

            try
            {
                switch (value)
                {
                    case BasicArray array:
                        WriteJsonSequence(writer, array.Values, path, depth, ancestors, span);
                        break;
                    case BasicList list:
                        WriteJsonSequence(writer, list.Values, path, depth, ancestors, span);
                        break;
                    case BasicDictionary dictionary when dictionary.KeyType.Equals("String", StringComparison.OrdinalIgnoreCase):
                        writer.WriteStartObject();
                        foreach (var entry in dictionary.Entries)
                        {
                            string key = (string)entry.Key;
                            string memberPath = JsonMemberPath(path, key);
                            CheckTypedJsonText(key, span, memberPath);
                            writer.WritePropertyName(key);
                            WriteTypedJson(writer, entry.Value.Value, memberPath, depth + 1, ancestors, span);
                        }
                        writer.WriteEndObject();
                        break;
                    case BasicDictionary:
                        throw TypedJsonError(span, path, "JSON dictionaries require String keys.");
                    case BasicRecord record:
                        writer.WriteStartObject();
                        foreach (var field in record.Fields)
                        {
                            writer.WritePropertyName(field.Key);
                            WriteTypedJson(writer, field.Value.Value, JsonMemberPath(path, field.Key), depth + 1, ancestors, span);
                        }
                        writer.WriteEndObject();
                        break;
                    case ObjectInstance instance:
                        writer.WriteStartObject();
                        var scope = new Scope();
                        foreach (var member in JsonPublicMembers(classes[instance.TypeName]))
                        {
                            writer.WritePropertyName(member.Name);
                            var memberValue = ReadMember(instance, member.Name, false, scope, span, span);
                            WriteTypedJson(writer, memberValue, JsonMemberPath(path, member.Name), depth + 1, ancestors, span);
                        }
                        writer.WriteEndObject();
                        break;
                    default:
                        throw TypedJsonError(span, path, $"Type '{ValueTypeName(value)}' is not supported by typed JSON.");
                }
            }
            finally
            {
                // A shared acyclic object can appear at multiple positions in a JSON tree.
                ancestors.Remove(value);
            }
        }

        private void WriteJsonSequence(Utf8JsonWriter writer, IEnumerable<object?> values, string path, int depth,
            HashSet<object> ancestors, SourceSpan span)
        {
            writer.WriteStartArray();
            int index = 0;
            foreach (var item in values)
            {
                WriteTypedJson(writer, item, $"{path}[{index}]", depth + 1, ancestors, span);
                index++;
            }
            writer.WriteEndArray();
        }

        private object? DeserializeTypedJson(string targetType, object? source, SourceSpan span)
        {
            JsonValue json;
            try
            {
                json = source switch
                {
                    string text => JsonValue.Parse(TypedJsonUtf8.GetBytes(text)),
                    JsonValue value => value,
                    _ => throw TypedJsonError(span, "$", "JsonDeserialize requires JSON text or a JsonValue.")
                };
            }
            catch (JsonException error)
            {
                throw TypedJsonError(span, "$", $"Invalid JSON: {error.Message}");
            }
            catch (EncoderFallbackException)
            {
                throw TypedJsonError(span, "$", "JSON text contains invalid Unicode.");
            }

            return ReadTypedJson(json.Element, CanonicalTypeName(targetType), "$", 0, span);
        }

        private object? ReadTypedJson(JsonElement element, string targetType, string path, int depth, SourceSpan span)
        {
            CheckAsyncCancellation();
            CheckTypedJsonDepth(depth, span, path);
            if (targetType == "JsonValue")
                return JsonValue.FromElement(element);

            if (element.ValueKind == JsonValueKind.Null)
            {
                if (targetType is "Integer?" or "String?" || classes.ContainsKey(targetType) || interfaces.ContainsKey(targetType) ||
                    targetType.EndsWith("[]", StringComparison.Ordinal) || targetType is "CsvTable" or "DataSnapshot" or "DataCursor" or "Exception" or "HttpResponse" ||
                    IsJsonCollection(targetType))
                    return null;

                throw TypedJsonError(span, path, $"JSON null cannot be assigned to '{targetType}'.");
            }

            switch (targetType)
            {
                case "Integer":
                case "Integer?":
                    if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out long integer))
                        return integer;
                    throw JsonTypeMismatch(span, path, targetType);
                case "Double":
                    if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out double number) && double.IsFinite(number))
                        return number;
                    throw JsonTypeMismatch(span, path, targetType);
                case "Boolean":
                    if (element.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        return element.GetBoolean();
                    throw JsonTypeMismatch(span, path, targetType);
                case "String":
                case "String?":
                    if (element.ValueKind == JsonValueKind.String)
                        return element.GetString()!;
                    throw JsonTypeMismatch(span, path, targetType);
                case "DateTime":
                case "Duration":
                    return ReadJsonTemporal(element, targetType, path, span);
            }

            if (enums.TryGetValue(targetType, out var enumeration))
                return ReadJsonEnum(element, enumeration, path, span);

            if (targetType.EndsWith("[]", StringComparison.Ordinal))
                return BasicArray.FromValues(targetType[..^2], ReadJsonSequence(element, targetType[..^2], path, depth, span), span);

            if (GenericTypeNames.TryParse(targetType, out var definition, out var arguments))
            {
                if (definition.Equals("List", StringComparison.OrdinalIgnoreCase))
                {
                    var list = new BasicList(arguments[0]);
                    foreach (var value in ReadJsonSequence(element, arguments[0], path, depth, span))
                        list.Invoke("Add", [value], span);
                    return list;
                }
                if (definition.Equals("Dictionary", StringComparison.OrdinalIgnoreCase))
                    return ReadJsonDictionary(element, arguments, path, depth, span);
            }

            if (records.TryGetValue(targetType, out var record))
                return ReadJsonRecord(element, record, path, depth, span);
            if (classes.TryGetValue(targetType, out var declaration))
                return ReadJsonClass(element, declaration, path, depth, span);
            if (interfaces.ContainsKey(targetType))
                throw TypedJsonError(span, path, $"Cannot construct interface '{targetType}' from JSON; use a concrete class.");

            throw TypedJsonError(span, path, $"Type '{targetType}' is not supported by typed JSON.");
        }

        private static object? ReadJsonTemporal(JsonElement element, string targetType, string path, SourceSpan span)
        {
            if (element.ValueKind != JsonValueKind.String)
                throw JsonTypeMismatch(span, path, targetType);

            string parser = targetType == "DateTime" ? "ParseDateTime" : "ParseDuration";
            try
            {
                return DateTimeLibrary.Invoke(parser, [element.GetString()!], span);
            }
            catch (BasicException)
            {
                throw JsonTypeMismatch(span, path, targetType);
            }
        }

        private static BasicEnum ReadJsonEnum(JsonElement element, EnumDecl declaration, string path, SourceSpan span)
        {
            EnumMemberDecl? member = null;
            if (element.ValueKind == JsonValueKind.String)
            {
                string name = element.GetString()!;
                member = declaration.Members.FirstOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            }
            else if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out var number))
                member = declaration.Members.FirstOrDefault(item => item.Value == number);

            return member is not null
                ? EnumValue(declaration, member)
                : throw JsonTypeMismatch(span, path, declaration.Name);
        }

        private object?[] ReadJsonSequence(JsonElement element, string elementType, string path, int depth, SourceSpan span)
        {
            if (element.ValueKind != JsonValueKind.Array)
                throw TypedJsonError(span, path, "Expected a JSON array.");
            int length = element.GetArrayLength();
            CheckTypedJsonCollectionLength(length, span, path);

            var result = new object?[length];
            int index = 0;
            foreach (var item in element.EnumerateArray())
            {
                result[index] = ReadTypedJson(item, elementType, $"{path}[{index}]", depth + 1, span);
                index++;
            }
            return result;
        }

        private BasicDictionary ReadJsonDictionary(JsonElement element, IReadOnlyList<string> arguments,
            string path, int depth, SourceSpan span)
        {
            if (!arguments[0].Equals("String", StringComparison.OrdinalIgnoreCase))
                throw TypedJsonError(span, path, "JSON dictionaries require String keys.");
            RequireJsonObject(element, path, span);
            var dictionary = new BasicDictionary("String", arguments[1]);
            foreach (var entry in element.EnumerateObject())
            {
                var value = ReadTypedJson(entry.Value, arguments[1], JsonMemberPath(path, entry.Name), depth + 1, span);
                dictionary.Set(entry.Name, value, span);
            }
            return dictionary;
        }

        private BasicRecord ReadJsonRecord(JsonElement element, RecordDecl declaration, string path, int depth, SourceSpan span)
        {
            RequireJsonObject(element, path, span);
            var record = CreateRecord(declaration);
            var assigned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in element.EnumerateObject())
            {
                if (!record.Fields.TryGetValue(property.Name, out var field))
                    continue;
                string memberPath = JsonMemberPath(path, property.Name);
                CheckJsonMemberOnce(assigned, property.Name, memberPath, span);
                field.Assign(ReadTypedJson(property.Value, CanonicalTypeName(field.TypeName), memberPath, depth + 1, span));
            }
            return record;
        }

        private ObjectInstance ReadJsonClass(JsonElement element, ClassDecl declaration, string path, int depth, SourceSpan span)
        {
            RequireJsonObject(element, path, span);
            if (declaration.IsAbstract)
                throw TypedJsonError(span, path, $"Cannot construct abstract class '{declaration.Name}' from JSON.");

            var constructor = FindConstructor(declaration);
            if (constructor is not null && (constructor.Access != Access.Public || constructor.Parameters.Count != 0))
                throw TypedJsonError(span, path, $"Class '{declaration.Name}' requires a public parameterless constructor for JSON deserialisation.");

            var writable = JsonPublicMembers(declaration)
                .Where(member => member is not PropertyDecl { IsReadOnly: true })
                .ToDictionary(member => member.Name, StringComparer.OrdinalIgnoreCase);
            var assigned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pending = new List<(MemberDecl Member, object? Value)>();
            foreach (var property in element.EnumerateObject())
            {
                if (!writable.TryGetValue(property.Name, out var member))
                    continue;
                string memberPath = JsonMemberPath(path, property.Name);
                CheckJsonMemberOnce(assigned, property.Name, memberPath, span);
                string memberType = member is FieldDecl field ? field.TypeName : ((PropertyDecl)member).TypeName;
                var value = ReadTypedJson(property.Value, CanonicalTypeName(memberType), memberPath, depth + 1, span);
                pending.Add((member, value));
            }

            // Complete the member conversions before invoking the constructor and setters
            // of this object. Invalid input must not cause a partially populated instance.
            var instance = (ObjectInstance)CreateInstance(declaration.Name, [], span);
            var scope = new Scope();
            foreach (var (member, value) in pending)
                Store(MemberAddress(instance, member.Name, false, scope, span, span), value);
            return instance;
        }

        private IEnumerable<MemberDecl> JsonPublicMembers(ClassDecl declaration)
        {
            var members = new Dictionary<string, MemberDecl>(StringComparer.OrdinalIgnoreCase);
            foreach (var owner in GetHierarchy(declaration))
            {
                // API connection configuration is native state. It must not be
                // copied into JSON or database data by ordinary object mapping.
                if (owner.IsNativeApi) continue;
                foreach (var member in owner.Members)
                    members[member.Name] = member;
            }

            return members.Values.Where(member => member.Access == Access.Public && member is FieldDecl or PropertyDecl);
        }

        private static bool IsJsonCollection(string targetType) =>
            GenericTypeNames.TryParse(targetType, out var definition, out _) &&
            definition is "List" or "Dictionary" or "KeyValuePair";

        private static void RequireJsonObject(JsonElement element, string path, SourceSpan span)
        {
            if (element.ValueKind != JsonValueKind.Object)
                throw TypedJsonError(span, path, "Expected a JSON object.");
            CheckTypedJsonCollectionLength(element.EnumerateObject().Count(), span, path);
        }

        private static void CheckJsonMemberOnce(HashSet<string> assigned, string name, string path, SourceSpan span)
        {
            if (!assigned.Add(name))
                throw TypedJsonError(span, path, "JSON contains multiple properties matching the same typed member.");
        }

        private static void CheckTypedJsonCollectionLength(int count, SourceSpan span, string path)
        {
            if (count > BasicArray.MaxLength)
                throw TypedJsonError(span, path, $"JSON collection cannot contain more than {BasicArray.MaxLength} entries.");
        }

        private static void CheckTypedJsonDepth(int depth, SourceSpan span, string path)
        {
            if (depth > MaxTypedJsonDepth)
                throw TypedJsonError(span, path, $"JSON exceeds the maximum depth of {MaxTypedJsonDepth}.");
        }

        private static void CheckTypedJsonText(string value, SourceSpan span, string path)
        {
            try
            {
                _ = TypedJsonUtf8.GetByteCount(value);
            }
            catch (EncoderFallbackException)
            {
                throw TypedJsonError(span, path, "Text contains invalid Unicode.");
            }
        }

        private static string JsonMemberPath(string path, string member) => $"{path}.{member}";

        private static BasicException JsonTypeMismatch(SourceSpan span, string path, string targetType) =>
            TypedJsonError(span, path, $"JSON value cannot be assigned to '{targetType}'.");

        private static BasicException TypedJsonError(SourceSpan span, string path, string message) =>
            new(span, $"Typed JSON at {path}: {message}");
    }
}
