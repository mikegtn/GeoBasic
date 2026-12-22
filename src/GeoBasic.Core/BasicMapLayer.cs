using System.Text.Json;
using SkiaSharp;

namespace GeoBasic.Core;

internal enum MapPrimitiveKind { Point, Line, Polygon }
internal sealed record MapPrimitive(MapPrimitiveKind Kind, MapCoordinate[][] Parts);
internal sealed record MapFeature(int Index, JsonElement Json, IReadOnlyList<MapPrimitive> Primitives);

internal sealed record MapStyle(string Fill, string Stroke, double StrokeWidth, double PointRadius,
    SKColor FillColor, SKColor StrokeColor)
{
    internal static MapStyle Create(string fill, string stroke, double width, double radius, SourceSpan span)
    {
        if (!double.IsFinite(width) || width is < 0 or > 256 ||
            !double.IsFinite(radius) || radius is <= 0 or > 256)
            throw new BasicException(span, "Map stroke width must be 0 to 256 and point radius greater than 0 and at most 256.");
        return new(fill, stroke, width, radius, BasicUiCanvas.ReadColor(fill, span), BasicUiCanvas.ReadColor(stroke, span));
    }

    internal LeafletStyle ToLeaflet() => new(CssColor(StrokeColor), CssColor(FillColor), StrokeWidth, PointRadius);

    private static string CssColor(SKColor color) => color.Alpha == 255
        ? $"#{color.Red:X2}{color.Green:X2}{color.Blue:X2}"
        : $"#{color.Red:X2}{color.Green:X2}{color.Blue:X2}{color.Alpha:X2}";
}

internal sealed record MapLayerSnapshot(BasicMapLayer Layer, bool Visible, double Opacity, MapStyle Style,
    IReadOnlyDictionary<int, MapStyle> FeatureStyles)
{
    internal MapStyle StyleFor(int index) => FeatureStyles.TryGetValue(index, out var style) ? style : Style;
}

internal sealed class BasicMapLayer
{
    private readonly object gate = new();
    private bool visible = true;
    private double opacity = 1;
    private MapStyle style = MapStyle.Create("#70408AC0", "#24547D", 2, 6, default);
    private readonly Dictionary<int, MapStyle> featureStyles = new();

    internal BasicMapLayer(string name, JsonValue data, string? sourceCrs, SourceSpan span)
    {
        Name = name;
        (GeoJson, Features) = GeoJsonLayerReader.Read(data, sourceCrs, span);
    }

    internal string Name { get; }
    internal JsonValue GeoJson { get; }
    internal IReadOnlyList<MapFeature> Features { get; }
    internal long FeatureCount => Features.Count;
    internal bool Visible { get { lock (gate) return visible; } set { lock (gate) visible = value; } }
    internal double Opacity { get { lock (gate) return opacity; } }
    internal string Fill { get { lock (gate) return style.Fill; } }
    internal string Stroke { get { lock (gate) return style.Stroke; } }
    internal double StrokeWidth { get { lock (gate) return style.StrokeWidth; } }
    internal double PointRadius { get { lock (gate) return style.PointRadius; } }

    internal void SetOpacity(double value, SourceSpan span)
    {
        if (!double.IsFinite(value) || value is < 0 or > 1)
            throw new BasicException(span, "Map layer opacity must be between zero and one.");
        lock (gate) opacity = value;
    }

    internal void SetStyle(string fill, string stroke, double width, double radius, SourceSpan span)
    {
        var replacement = MapStyle.Create(fill, stroke, width, radius, span);
        lock (gate) style = replacement;
    }

    internal void SetFeatureStyle(long index, string fill, string stroke, double width, double radius, SourceSpan span)
    {
        ValidateIndex(index, span);
        var replacement = MapStyle.Create(fill, stroke, width, radius, span);
        lock (gate) featureStyles[(int)index] = replacement;
    }

    internal void ClearFeatureStyle(long index, SourceSpan span)
    {
        ValidateIndex(index, span);
        lock (gate) featureStyles.Remove((int)index);
    }

    private void ValidateIndex(long index, SourceSpan span)
    {
        if (index < 0 || index >= Features.Count)
            throw new BasicException(span, $"Feature index {index} is outside layer '{Name}'.");
    }

    internal MapLayerSnapshot Snapshot()
    {
        lock (gate)
            return new(this, visible, opacity, style, new Dictionary<int, MapStyle>(featureStyles));
    }
}
