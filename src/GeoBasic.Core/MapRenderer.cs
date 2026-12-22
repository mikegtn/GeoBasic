using SkiaSharp;

namespace GeoBasic.Core;

internal static class MapRenderer
{
    internal static void Draw(SKCanvas canvas, MapViewport viewport, MapFeature feature,
        MapStyle style, double opacity, bool selected, SourceSpan span)
    {
        SKPaint? fill = null, stroke = null, highlight = null;
        double margin = style.PointRadius + style.StrokeWidth + 5;
        void EnsurePaints()
        {
            // Create paint handles only for visible features, reusing them for
            // every visible primitive and world copy of the same feature.
            fill ??= Paint(style.FillColor, opacity, false, 0);
            stroke ??= Paint(style.StrokeColor, opacity, true, style.StrokeWidth);
            if (selected) highlight ??= Paint(SKColors.Gold, 1, true, Math.Max(3, style.StrokeWidth + 3));
        }
        try
        {
            for (int i = 0; i < feature.Primitives.Count; i++)
            {
                var primitive = feature.Primitives[i];
                if (primitive.Kind == MapPrimitiveKind.Point && primitive.Parts.Length == 1 && primitive.Parts[0].Length == 1)
                {
                    var copies = viewport.VisiblePointCopies(primitive.Parts[0][0], margin, span);
                    if (copies.First > copies.Last) continue;
                    EnsurePaints();
                    for (int copy = copies.First; copy <= copies.Last; copy++)
                        DrawPoint(canvas, copies.At(copy), style, fill!, stroke!, highlight);
                    continue;
                }
                foreach (var paths in viewport.VisibleCopies(primitive, margin, span))
                {
                    EnsurePaints();
                    if (primitive.Kind == MapPrimitiveKind.Point)
                    {
                        DrawPoint(canvas, paths[0][0], style, fill!, stroke!, highlight);
                        continue;
                    }
                    using var path = new SKPath { FillType = SKPathFillType.EvenOdd };
                    foreach (var ring in paths)
                    {
                        path.MoveTo((float)ring[0].X, (float)ring[0].Y);
                        for (int j = 1; j < ring.Length; j++) path.LineTo((float)ring[j].X, (float)ring[j].Y);
                        if (primitive.Kind == MapPrimitiveKind.Polygon) path.Close();
                    }
                    if (primitive.Kind == MapPrimitiveKind.Polygon && fill!.Color.Alpha > 0) canvas.DrawPath(path, fill);
                    if (stroke!.Color.Alpha > 0 && style.StrokeWidth > 0) canvas.DrawPath(path, stroke);
                    if (highlight is not null) canvas.DrawPath(path, highlight);
                }
            }
        }
        finally
        {
            highlight?.Dispose();
            stroke?.Dispose();
            fill?.Dispose();
        }
    }

    private static void DrawPoint(SKCanvas canvas, MapCoordinate point, MapStyle style, SKPaint fill, SKPaint stroke, SKPaint? highlight)
    {
        float x = (float)point.X, y = (float)point.Y, radius = (float)style.PointRadius;
        if (fill.Color.Alpha > 0) canvas.DrawCircle(x, y, radius, fill);
        if (stroke.Color.Alpha > 0 && style.StrokeWidth > 0) canvas.DrawCircle(x, y, radius, stroke);
        if (highlight is not null) canvas.DrawCircle(x, y, radius + 2, highlight);
    }

    internal static bool Hit(MapViewport viewport, MapFeature feature, MapStyle style,
        MapCoordinate point, double tolerance, SourceSpan span)
    {
        bool fill = style.FillColor.Alpha > 0, stroke = style.StrokeColor.Alpha > 0 && style.StrokeWidth > 0;
        if (!fill && !stroke) return false;
        double edge = style.StrokeWidth / 2 + tolerance;
        for (int i = 0; i < feature.Primitives.Count; i++)
        {
            var primitive = feature.Primitives[i];
            if (primitive.Kind == MapPrimitiveKind.Point && primitive.Parts.Length == 1 && primitive.Parts[0].Length == 1)
            {
                var copies = viewport.VisiblePointCopies(primitive.Parts[0][0], style.PointRadius + edge, span);
                for (int copy = copies.First; copy <= copies.Last; copy++)
                    if (HitPoint(point, copies.At(copy), style.PointRadius, tolerance, edge, fill, stroke)) return true;
                continue;
            }
            foreach (var paths in viewport.VisibleCopies(primitive, style.PointRadius + edge, span))
            {
                if (primitive.Kind == MapPrimitiveKind.Point)
                {
                    if (HitPoint(point, paths[0][0], style.PointRadius, tolerance, edge, fill, stroke)) return true;
                    continue;
                }
                if (stroke)
                    foreach (var path in paths)
                        for (int j = 1; j < path.Length; j++)
                            if (NearEdge(point, path[j - 1], path[j], edge)) return true;
                if (primitive.Kind != MapPrimitiveKind.Polygon || !fill) continue;
                bool inside = false;
                foreach (var ring in paths)
                {
                    for (int j = 1; j < ring.Length; j++)
                    {
                        var a = ring[j - 1]; var b = ring[j];
                        if (NearEdge(point, a, b, tolerance)) return true;
                        if ((a.Y > point.Y) != (b.Y > point.Y) &&
                            point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X)
                            inside = !inside;
                    }
                }
                if (inside) return true;
            }
        }
        return false;
    }

    private static bool HitPoint(MapCoordinate query, MapCoordinate centre, double radius, double tolerance,
        double edge, bool fill, bool stroke)
    {
        double distance = Math.Sqrt(DistanceSquared(query, centre));
        return fill && distance <= radius + tolerance || stroke && Math.Abs(distance - radius) <= edge;
    }

    private static SKPaint Paint(SKColor color, double opacity, bool stroke, double width) => new()
    {
        Color = color.WithAlpha((byte)Math.Round(color.Alpha * opacity)),
        IsAntialias = true,
        Style = stroke ? SKPaintStyle.Stroke : SKPaintStyle.Fill,
        StrokeWidth = (float)width,
        StrokeCap = SKStrokeCap.Round,
        StrokeJoin = SKStrokeJoin.Round
    };

    private static double DistanceSquared(MapCoordinate a, MapCoordinate b) =>
        (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y);

    private static bool NearEdge(MapCoordinate point, MapCoordinate a, MapCoordinate b, double tolerance)
    {
        double length = DistanceSquared(a, b);
        if (length == 0) return DistanceSquared(point, a) <= tolerance * tolerance;
        double t = Math.Clamp(((point.X - a.X) * (b.X - a.X) + (point.Y - a.Y) * (b.Y - a.Y)) / length, 0, 1);
        return DistanceSquared(point, new(a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y))) <= tolerance * tolerance;
    }
}
