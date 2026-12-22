using System.Text.Json;
using SkiaSharp;

namespace GeoBasic.Core;

internal sealed partial class BasicMapView
{
    private readonly object gate = new();
    private readonly List<BasicMapLayer> layers = [];
    private string projection = MapProjection.Mercator;
    private MapCoordinate center = new(0, 0);
    private double zoom = 2;
    private string background = "#F3F5F7";
    private SKColor backgroundColor = new(243, 245, 247);
    private MapTileSource? tiles;
    private string basemap = "None";
    private BasicMapLayer? selectedLayer;
    private int selectedIndex;
    private JsonValue? selection;

    internal BasicMapView(BasicUiCanvas canvas, SourceSpan span)
    {
        Canvas = canvas;
        _ = canvas.Revision;
    }

    internal BasicUiCanvas Canvas { get; }
    internal string Projection { get { lock (gate) return projection; } }
    internal string Background { get { lock (gate) return background; } }
    internal double Longitude { get { lock (gate) return center.X; } }
    internal double Latitude { get { lock (gate) return center.Y; } }
    internal double Zoom { get { lock (gate) return zoom; } }
    internal string Basemap { get { lock (gate) return basemap; } }
    internal string Attribution { get { lock (gate) return tiles?.Attribution ?? ""; } }
    internal long LayerCount { get { lock (gate) return layers.Count; } }
    internal BasicMapLayer[] Layers { get { lock (gate) return layers.ToArray(); } }
    internal JsonValue? Selection { get { lock (gate) return selection; } }

    internal BasicMapLayer AddGeoJson(string name, JsonValue data, string? sourceCrs, SourceSpan span)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 256 || name.Any(char.IsControl))
            throw new BasicException(span, "A layer name must contain 1 to 256 printable characters.");
        lock (gate)
        {
            if (FindLayer(name) >= 0) throw new BasicException(span, $"A layer named '{name}' already exists.");
            if (layers.Count >= 64) throw new BasicException(span, "A map supports at most 64 layers.");
            var layer = new BasicMapLayer(name, data, sourceCrs, span);
            layers.Add(layer);
            return layer;
        }
    }

    internal BasicMapLayer LoadGeoJson(string name, string path, string? sourceCrs, SourceSpan span)
    {
        JsonValue data;
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length > GeoJsonLayerReader.MaxBytes)
                throw new BasicException(span, "GeoJSON exceeds the maximum layer size of 16 MiB.");
            var bytes = new byte[(int)file.Length];
            file.ReadExactly(bytes);
            if (file.ReadByte() != -1) throw new BasicException(span, "The GeoJSON file changed while reading.");
            ReadOnlyMemory<byte> utf8 = bytes;
            if (bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) utf8 = utf8[3..];
            data = JsonValue.Parse(utf8);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            throw new BasicException(span, "Unable to read GeoJSON: " + error.Message);
        }
        return AddGeoJson(name, data, sourceCrs, span);
    }

    internal BasicMapLayer? Layer(string name, SourceSpan span)
    {
        lock (gate)
        {
            int index = FindLayer(name);
            return index >= 0 ? layers[index] : null;
        }
    }

    internal bool RemoveLayer(string name)
    {
        lock (gate)
        {
            int index = FindLayer(name);
            if (index < 0) return false;
            if (selectedLayer == layers[index]) ClearSelection();
            layers.RemoveAt(index);
            return true;
        }
    }

    internal void MoveLayer(string name, long index, SourceSpan span)
    {
        lock (gate)
        {
            int old = FindLayer(name);
            if (old < 0) throw new BasicException(span, $"Map layer '{name}' was not found.");
            if (index < 0 || index >= layers.Count) throw new BasicException(span, "Layer index is out of bounds.");
            var layer = layers[old];
            layers.RemoveAt(old);
            layers.Insert((int)index, layer);
        }
    }

    private int FindLayer(string name) => layers.FindIndex(layer => layer.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    internal void SetBackground(string color, SourceSpan span)
    {
        var parsed = BasicUiCanvas.ReadColor(color, span);
        lock (gate) { background = color; backgroundColor = parsed; }
    }

    internal void SetProjection(string crs, SourceSpan span)
    {
        string replacement = MapProjection.Normalize(crs, span);
        lock (gate)
        {
            if (tiles is not null && replacement != MapProjection.Mercator)
                throw new BasicException(span, "XYZ basemaps require EPSG:3857.");
            var geographic = center;
            try { _ = MapProjection.FromGeographic(geographic, replacement, span); }
            catch (BasicException) { geographic = MapProjection.DefaultCenter(replacement); }
            projection = replacement;
            center = ClampCenter(geographic);
        }
    }

    internal void SetBasemap(string name, SourceSpan span)
    {
        lock (gate)
        {
            switch (name.Trim().ToUpperInvariant())
            {
                case "NONE": case "":
                    tiles = null; basemap = "None"; break;
                case "OSM": case "OPENSTREETMAP":
                    RequireMercator(span);
                    tiles = MapTileSource.Osm(); basemap = "OSM"; break;
                default: throw new BasicException(span, $"Unknown basemap '{name}'. Use None, OSM or SetTileBasemap.");
            }
        }
    }

    internal void SetTileBasemap(string template, string attribution, string? userAgent, SourceSpan span)
    {
        lock (gate)
        {
            RequireMercator(span);
            tiles = new MapTileSource(template, attribution, userAgent ?? "", span);
            basemap = "XYZ";
        }
    }

    private void RequireMercator(SourceSpan span)
    {
        if (projection != MapProjection.Mercator)
            throw new BasicException(span, "XYZ basemaps require EPSG:3857.");
    }
}
