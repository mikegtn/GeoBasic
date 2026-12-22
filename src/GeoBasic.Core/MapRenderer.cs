using SkiaSharp;

namespace GeoBasic.Core;

internal static class MapRenderer
{
    internal static void Draw(SKCanvas canvas, MapViewport viewport, MapFeature feature,
        MapStyle style, double opacity, bool selected, SourceSpan span)
    {
        SKPaint? fill = null, stroke = null, highlight = null;
        double margin = style.PointRadius + style.StrokeWidth + 5;
        try
        {
            foreach (var primitive in feature.Primitives)
            foreach (var paths in viewport.VisibleCopies(primitive, margin, span))
            {
                // Avoid allocating native paint handles for fully offscreen
                // features. Reuse them for every visible copy of this feature.
                fill ??= Paint(style.FillColor, opacity, false, 0);
                stroke ??= Paint(style.StrokeColor, opacity, true, style.StrokeWidth);
                if (selected) highlight ??= Paint(SKColors.Gold, 1, true, Math.Max(3, style.StrokeWidth + 3));
                if (primitive.Kind == MapPrimitiveKind.Point)
                {
                    var point = paths[0][0];
                    float x = (float)point.X, y = (float)point.Y, radius = (float)style.PointRadius;
                    if (fill.Color.Alpha > 0) canvas.DrawCircle(x, y, radius, fill);
                    if (stroke.Color.Alpha > 0 && style.StrokeWidth > 0) canvas.DrawCircle(x, y, radius, stroke);
                    if (highlight is not null) canvas.DrawCircle(x, y, radius + 2, highlight);
                    continue;
                }
                using var path = new SKPath { FillType = SKPathFillType.EvenOdd };
                foreach (var ring in paths)
                {
                    path.MoveTo((float)ring[0].X, (float)ring[0].Y);
                    for (int i = 1; i < ring.Length; i++) path.LineTo((float)ring[i].X, (float)ring[i].Y);
                    if (primitive.Kind == MapPrimitiveKind.Polygon) path.Close();
                }
                if (primitive.Kind == MapPrimitiveKind.Polygon && fill.Color.Alpha > 0) canvas.DrawPath(path, fill);
                if (stroke.Color.Alpha > 0 && style.StrokeWidth > 0) canvas.DrawPath(path, stroke);
                if (highlight is not null) canvas.DrawPath(path, highlight);
            }
        }
        finally
        {
            highlight?.Dispose();
            stroke?.Dispose();
            fill?.Dispose();
        }
    }

    internal static bool Hit(MapViewport viewport, MapFeature feature, MapStyle style,
        MapCoordinate point, double tolerance, SourceSpan span)
    {
        bool fill = style.FillColor.Alpha > 0, stroke = style.StrokeColor.Alpha > 0 && style.StrokeWidth > 0;
        if (!fill && !stroke) return false;
        double edge = style.StrokeWidth / 2 + tolerance;
        foreach (var primitive in feature.Primitives)
        foreach (var paths in viewport.VisibleCopies(primitive, style.PointRadius + edge, span))
        {
            if (primitive.Kind == MapPrimitiveKind.Point)
            {
                double distance = Math.Sqrt(DistanceSquared(point, paths[0][0]));
                if ((fill && distance <= style.PointRadius + tolerance) ||
                    (stroke && Math.Abs(distance - style.PointRadius) <= edge)) return true;
                continue;
            }
            if (stroke)
                foreach (var path in paths)
                    for (int i = 1; i < path.Length; i++)
                        if (NearEdge(point, path[i - 1], path[i], edge)) return true;
            if (primitive.Kind != MapPrimitiveKind.Polygon || !fill) continue;
            bool inside = false;
            foreach (var ring in paths)
            {
                for (int i = 1; i < ring.Length; i++)
                {
                    var a = ring[i - 1]; var b = ring[i];
                    if (NearEdge(point, a, b, tolerance)) return true;
                    if ((a.Y > point.Y) != (b.Y > point.Y) &&
                        point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X)
                        inside = !inside;
                }
            }
            if (inside) return true;
        }
        return false;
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
