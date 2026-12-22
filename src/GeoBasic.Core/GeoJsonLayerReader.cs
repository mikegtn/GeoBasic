using System.Text;
using System.Text.Json;

namespace GeoBasic.Core;

internal sealed class GeoJsonLayerReader
{
    internal const int MaxBytes = 16 * 1024 * 1024;
    internal const int MaxFeatures = 100_000;
    internal const int MaxCoordinates = 1_000_000;
    private readonly string source;
    private readonly SourceSpan span;
    private int coordinateCount;
    private readonly List<IReadOnlyList<MapPrimitive>> features = new();

    private GeoJsonLayerReader(string source, SourceSpan span)
    {
        this.source = source;
        this.span = span;
    }

    internal static (JsonValue, IReadOnlyList<MapFeature>) Read(JsonValue data, string? sourceCrs, SourceSpan span)
    {
        if (Encoding.UTF8.GetByteCount(data.ToJson()) > MaxBytes)
            throw new BasicException(span, "GeoJSON exceeds the maximum layer size of 16 MiB.");
        var reader = new GeoJsonLayerReader(MapProjection.Normalize(sourceCrs ?? MapProjection.Geographic, span), span);
        JsonValue normalized = JsonValue.Build(writer => reader.WriteCollection(data.Element, writer));
        var result = new List<MapFeature>(reader.features.Count);
        int index = 0;
        foreach (var feature in normalized.Element.GetProperty("features").EnumerateArray())
        {
            result.Add(new(index, feature, reader.features[index]));
            index++;
        }
        return (normalized, result);
    }

    private void WriteCollection(JsonElement root, Utf8JsonWriter writer)
    {
        string type = Type(root);
        writer.WriteStartObject();
        writer.WriteString("type", "FeatureCollection");
        writer.WriteStartArray("features");
        if (type == "FeatureCollection")
        {
            foreach (var feature in Array(Property(root, "features")))
            {
                if (Type(feature) != "Feature") throw Error("FeatureCollection members must be Features.");
                WriteFeature(feature, true, writer);
            }
        }
        else WriteFeature(root, type == "Feature", writer);
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private void WriteFeature(JsonElement input, bool isFeature, Utf8JsonWriter writer)
    {
        if (features.Count == MaxFeatures) throw Error("GeoJSON exceeds 100,000 features per layer.");
        var primitives = new List<MapPrimitive>();
        writer.WriteStartObject();
        writer.WriteString("type", "Feature");
        if (isFeature && input.TryGetProperty("id", out var id))
        {
            if (id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))
                throw Error("A GeoJSON feature id must be a string or number.");
            writer.WritePropertyName("id");
            id.WriteTo(writer);
        }
        writer.WritePropertyName("properties");
        if (isFeature && input.TryGetProperty("properties", out var properties))
        {
            if (properties.ValueKind is not (JsonValueKind.Null or JsonValueKind.Object))
                throw Error("GeoJSON feature properties must be an object or null.");
            properties.WriteTo(writer);
        }
        else writer.WriteNullValue();
        if (isFeature)
            foreach (var property in input.EnumerateObject())
                if (property.Name is not ("id" or "type" or "geometry" or "properties" or "bbox" or "crs"))
                    property.WriteTo(writer);
        writer.WritePropertyName("geometry");
        WriteGeometry(isFeature ? Property(input, "geometry") : input, writer, primitives, 0);
        writer.WriteEndObject();
        features.Add(primitives);
    }

    private void WriteGeometry(JsonElement geometry, Utf8JsonWriter writer, List<MapPrimitive> primitives, int depth)
    {
        if (depth > 16) throw Error("GeoJSON geometry collection nesting exceeds 16 levels.");
        if (geometry.ValueKind == JsonValueKind.Null)
        {
            writer.WriteNullValue();
            return;
        }
        string type = Type(geometry);
        writer.WriteStartObject();
        writer.WriteString("type", type);
        if (type == "GeometryCollection")
        {
            writer.WriteStartArray("geometries");
            foreach (var child in Array(Property(geometry, "geometries")))
            {
                if (child.ValueKind == JsonValueKind.Null)
                    throw Error("GeometryCollection members must be geometries.");
                WriteGeometry(child, writer, primitives, depth + 1);
            }
            writer.WriteEndArray();
        }
        else WriteCoordinates(type, Property(geometry, "coordinates"), writer, primitives);
        writer.WriteEndObject();
    }

    private void WriteCoordinates(string type, JsonElement coordinates, Utf8JsonWriter writer, List<MapPrimitive> primitives)
    {
        writer.WritePropertyName("coordinates");
        switch (type)
        {
            case "Point":
                primitives.Add(new(MapPrimitiveKind.Point, [[WritePosition(coordinates, writer)]]));
                break;
            case "MultiPoint":
                writer.WriteStartArray();
                foreach (var position in Array(coordinates))
                    primitives.Add(new(MapPrimitiveKind.Point, [[WritePosition(position, writer)]]));
                writer.WriteEndArray();
                break;
            case "LineString":
                WriteLine(coordinates, writer, primitives);
                break;
            case "MultiLineString":
                writer.WriteStartArray();
                foreach (var line in Array(coordinates)) WriteLine(line, writer, primitives);
                writer.WriteEndArray();
                break;
            case "Polygon":
                WritePolygon(coordinates, writer, primitives);
                break;
            case "MultiPolygon":
                writer.WriteStartArray();
                foreach (var polygon in Array(coordinates)) WritePolygon(polygon, writer, primitives);
                writer.WriteEndArray();
                break;
            default:
                throw Error($"Unsupported GeoJSON geometry type '{type}'.");
        }
    }

    private void WriteLine(JsonElement line, Utf8JsonWriter writer, List<MapPrimitive> primitives)
    {
        var path = WritePath(line, writer, false);
        if (path.Length != 0) primitives.Add(new(MapPrimitiveKind.Line, [path]));
    }

    private void WritePolygon(JsonElement polygon, Utf8JsonWriter writer, List<MapPrimitive> primitives)
    {
        writer.WriteStartArray();
        var rings = new List<MapCoordinate[]>();
        foreach (var ring in Array(polygon))
        {
            var path = WritePath(ring, writer, true);
            if (path.Length == 0) throw Error("GeoJSON polygon rings may not be empty.");
            rings.Add(path);
        }
        writer.WriteEndArray();
        if (rings.Count != 0) primitives.Add(new(MapPrimitiveKind.Polygon, rings.ToArray()));
    }

    private MapCoordinate[] WritePath(JsonElement positions, Utf8JsonWriter writer, bool ring)
    {
        writer.WriteStartArray();
        var path = new List<MapCoordinate>();
        foreach (var position in Array(positions)) path.Add(WritePosition(position, writer));
        writer.WriteEndArray();
        if (path.Count == 0) return [];
        if (ring && (path.Count < 4 || path[0] != path[^1]))
            throw Error("GeoJSON polygon rings require at least four positions and matching endpoints.");
        if (!ring && path.Count < 2) throw Error("GeoJSON lines require at least two positions.");
        return path.ToArray();
    }

    private MapCoordinate WritePosition(JsonElement element, Utf8JsonWriter writer)
    {
        _ = Array(element);
        if (element.GetArrayLength() < 2 || element.GetArrayLength() > 16)
            throw Error("GeoJSON positions require two to sixteen finite coordinates.");
        if (++coordinateCount > MaxCoordinates) throw Error("GeoJSON exceeds one million positions per layer.");
        var geographic = MapProjection.ToGeographic(new(Number(element[0]), Number(element[1])), source, span);
        writer.WriteStartArray();
        writer.WriteNumberValue(geographic.X);
        writer.WriteNumberValue(geographic.Y);
        for (int i = 2; i < element.GetArrayLength(); i++) writer.WriteNumberValue(Number(element[i]));
        writer.WriteEndArray();
        return geographic;
    }

    private double Number(JsonElement number)
    {
        if (number.ValueKind != JsonValueKind.Number || !number.TryGetDouble(out double value) || !double.IsFinite(value))
            throw Error("GeoJSON positions must contain finite numbers.");
        return value;
    }

    private JsonElement Property(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var result))
            throw Error($"GeoJSON object requires '{name}'.");
        return result;
    }

    private string Type(JsonElement element)
    {
        var type = Property(element, "type");
        return type.ValueKind == JsonValueKind.String ? type.GetString()! : throw Error("GeoJSON type must be a string.");
    }

    private JsonElement.ArrayEnumerator Array(JsonElement element) => element.ValueKind == JsonValueKind.Array
        ? element.EnumerateArray() : throw Error("GeoJSON coordinates, features and geometries must be arrays.");

    private BasicException Error(string message) => new(span, message);
}
