using System.Globalization;
using SkiaSharp;

namespace GeoBasic.Core;

/// <summary>
/// Toolkit-neutral, pixel-backed drawing surface. Published snapshots are immutable
/// and can safely be reused by every toolkit displaying the same canvas.
/// </summary>
internal sealed partial class BasicUiCanvas : IDisposable
{
    internal const int MaxDimension = 8192;
    private const long MaxPixels = 8_388_608;
    private const long MaxImageBytes = 64 * 1024 * 1024;
    private const int MaxPoints = 100_000;
    private const int MaxTransformDepth = 256;
    private const float MaxCoordinate = 10_000_000;
    private const float MaxTextSize = 4096;
    private static readonly SKSamplingOptions SmoothSampling = new(SKFilterMode.Linear);
    private static readonly SKSamplingOptions NearestSampling = new(SKFilterMode.Nearest);
    private static long lastRevision;

    private readonly object gate = new();
    private readonly Stack<SKMatrix> transforms = new();
    private SKBitmap? bitmap;
    private SKMatrix transform = SKMatrix.CreateIdentity();
    private string? png;
    private long revision;

    internal BasicUiCanvas(long width, long height, SourceSpan span)
    {
        bitmap = AllocateBitmap(width, height, span);
        revision = Interlocked.Increment(ref lastRevision);
    }

    private BasicUiCanvas(SKBitmap ownedBitmap, SKMatrix matrix, IEnumerable<SKMatrix> savedTransforms)
    {
        bitmap = ownedBitmap;
        transform = matrix;
        foreach (var saved in savedTransforms)
            transforms.Push(saved);
        revision = Interlocked.Increment(ref lastRevision);
    }

    internal long Width { get { lock (gate) return RequireBitmap(default).Width; } }
    internal long Height { get { lock (gate) return RequireBitmap(default).Height; } }
    internal long Revision { get { lock (gate) { RequireBitmap(default); return revision; } } }

    internal (string Png, long Revision, int Width, int Height) GetPngSnapshot(SourceSpan span = default)
    {
        lock (gate)
        {
            var target = RequireBitmap(span);
            if (png is null)
            {
                using var encoded = target.Encode(SKEncodedImageFormat.Png, 100)
                    ?? throw new BasicException(span, "Unable to encode the canvas as PNG.");
                png = Convert.ToBase64String(encoded.AsSpan());
            }
            return (png, revision, target.Width, target.Height);
        }
    }

    internal object? ReadMember(string name, SourceSpan span)
    {
        lock (gate)
        {
            var target = RequireBitmap(span);
            return name.ToUpperInvariant() switch
            {
                "WIDTH" => (long)target.Width,
                "HEIGHT" => (long)target.Height,
                "REVISION" => revision,
                "ISWEBPAGE" => webUrl is not null || webHtml is not null,
                "WEBURL" => webUrl,
                _ => throw new BasicException(span, $"UICanvas has no property '{name}'.")
            };
        }
    }

    internal object? CallMethod(string name, object?[] arguments, SourceSpan span)
    {
        switch (name.ToUpperInvariant())
        {
            case "CLEAR": Clear(ReadColor(arguments[0], span), span); return null;
            case "DRAWLINE":
                DrawLine(Point(arguments, 0, span), Point(arguments, 2, span), ReadColor(arguments[4], span),
                    Stroke(arguments, 5, span), span);
                return null;
            case "DRAWRECTANGLE":
            case "DRAWELLIPSE":
                DrawShape(Rectangle(arguments, 0, span), ReadColor(arguments[4], span),
                    arguments.Length > 5 && (bool)arguments[5]!, Stroke(arguments, 6, span),
                    name.Equals("DrawEllipse", StringComparison.OrdinalIgnoreCase), span);
                return null;
            case "DRAWPOLYGON":
            case "DRAWPOLYLINE":
                bool closed = name.Equals("DrawPolygon", StringComparison.OrdinalIgnoreCase);
                DrawPath(Points(arguments[0], arguments[1], closed, span), ReadColor(arguments[2], span),
                    closed && arguments.Length > 3 && (bool)arguments[3]!,
                    Stroke(arguments, closed ? 4 : 3, span), closed, span);
                return null;
            case "DRAWTEXT":
                DrawText((string)arguments[0]!, Point(arguments, 1, span),
                    Positive(arguments[3], MaxTextSize, "Font size", span), ReadColor(arguments[4], span),
                    arguments.Length > 5 ? (string)arguments[5]! : null, span);
                return null;
            case "DRAWIMAGE":
                if (arguments[0] is not BasicUiCanvas source)
                    throw new BasicException(span, "DrawImage requires an existing UICanvas.");
                DrawImage(source, Point(arguments, 1, span),
                    arguments.Length == 5 ? Positive(arguments[3], MaxCoordinate, "Image width", span) : null,
                    arguments.Length == 5 ? Positive(arguments[4], MaxCoordinate, "Image height", span) : null, span);
                return null;
            case "LOAD": Load((string)arguments[0]!, span); return null;
            case "LOADWEBPAGE": LoadWebPage((string)arguments[0]!, span); return null;
            case "LOADHTML": LoadHtml((string)arguments[0]!, span); return null;
            case "CLOSEWEBPAGE": CloseWebPage(span); return null;
            case "SAVE": Save((string)arguments[0]!, span); return null;
            case "RESIZE":
                Resize((long)arguments[0]!, (long)arguments[1]!, arguments.Length < 3 || (bool)arguments[2]!, span);
                return null;
            case "TRANSLATE":
                Translate(Coordinate(arguments[0], span), Coordinate(arguments[1], span), span); return null;
            case "SCALE":
                Scale(Coordinate(arguments[0], span), Coordinate(arguments[1], span), span); return null;
            case "ROTATE": Rotate(Coordinate(arguments[0], span), span); return null;
            case "RESETTRANSFORM": ResetTransform(span); return null;
            case "PUSHTRANSFORM": PushTransform(span); return null;
            case "POPTRANSFORM": PopTransform(span); return null;
            case "CLONE": return Clone(span);
            case "GETPIXEL": return GetPixel((long)arguments[0]!, (long)arguments[1]!, span);
            default: throw new BasicException(span, $"UICanvas has no method '{name}'.");
        }
    }

    internal void Clear(SKColor color, SourceSpan span)
    {
        lock (gate)
        {
            RequireBitmap(span).Erase(color);
            MarkChanged();
        }
    }

    internal void DrawLine(SKPoint from, SKPoint to, SKColor color, float stroke, SourceSpan span) =>
        Draw((canvas, paint) => canvas.DrawLine(from, to, paint), color, false, stroke, span);

    internal void DrawShape(SKRect bounds, SKColor color, bool fill, float stroke, bool ellipse, SourceSpan span)
    {
        Draw((canvas, paint) =>
        {
            if (ellipse) canvas.DrawOval(bounds, paint);
            else canvas.DrawRect(bounds, paint);
        }, color, fill, stroke, span);
    }

    internal void DrawPath(SKPoint[] points, SKColor color, bool fill, float stroke, bool closed, SourceSpan span)
    {
        using var path = new SKPath();
        path.AddPoly(points, closed);
        Draw((canvas, paint) => canvas.DrawPath(path, paint), color, fill, stroke, span);
    }

    internal void DrawText(string text, SKPoint baseline, float size, SKColor color, string? family, SourceSpan span)
    {
        if (text.Length > 100_000 || text.Contains('\0'))
            throw new BasicException(span, "Canvas text is too long or contains NUL characters.");
        if (family is not null && (family.Length > 256 || family.Contains('\0')))
            throw new BasicException(span, "Canvas font family is too long or contains NUL characters.");
        using var typeface = SKTypeface.FromFamilyName(string.IsNullOrWhiteSpace(family) ? "sans-serif" : family)
            ?? throw new BasicException(span, "Unable to select a canvas font.");
        using var font = new SKFont(typeface, size);
        Draw((canvas, paint) => canvas.DrawText(text, baseline, SKTextAlign.Left, font, paint),
            color, true, 1, span);
    }

    private void Draw(Action<SKCanvas, SKPaint> action, SKColor color, bool fill, float stroke, SourceSpan span)
    {
        lock (gate)
        {
            using var canvas = new SKCanvas(RequireBitmap(span));
            canvas.SetMatrix(transform);
            using var paint = new SKPaint
            {
                Color = color,
                IsAntialias = true,
                Style = fill ? SKPaintStyle.Fill : SKPaintStyle.Stroke,
                StrokeWidth = stroke,
                StrokeJoin = SKStrokeJoin.Round
            };
            action(canvas, paint);
            MarkChanged();
        }
    }

    private void DrawImage(BasicUiCanvas source, SKPoint origin, float? width, float? height, SourceSpan span)
    {
        // Own a source snapshot before locking the destination. This supports
        // drawing a canvas into itself and avoids cross-canvas lock inversion.
        using var pixels = source.CopyBitmap(span);
        using var image = SKImage.FromBitmap(pixels);
        lock (gate)
        {
            using var canvas = new SKCanvas(RequireBitmap(span));
            canvas.SetMatrix(transform);
            canvas.DrawImage(image, SKRect.Create(origin.X, origin.Y, width ?? image.Width, height ?? image.Height), SmoothSampling, null);
            MarkChanged();
        }
    }

    private SKBitmap CopyBitmap(SourceSpan span)
    {
        lock (gate)
            return RequireBitmap(span).Copy() ?? throw new BasicException(span, "Unable to copy the canvas pixels.");
    }

    internal void Translate(float x, float y, SourceSpan span) =>
        Concat(SKMatrix.CreateTranslation(x, y), span);

    internal void Scale(float x, float y, SourceSpan span)
    {
        if (x == 0 || y == 0) throw new BasicException(span, "Canvas scale factors must be non-zero.");
        Concat(SKMatrix.CreateScale(x, y), span);
    }

    internal void Rotate(float degrees, SourceSpan span) =>
        Concat(SKMatrix.CreateRotationDegrees(degrees % 360), span);

    private void Concat(SKMatrix next, SourceSpan span)
    {
        lock (gate)
        {
            RequireBitmap(span);
            var result = transform.PreConcat(next);
            if (result.Values.Any(value => !float.IsFinite(value) || Math.Abs(value) > MaxCoordinate))
                throw new BasicException(span, "Canvas transform exceeds its coordinate limit.");
            transform = result;
        }
    }

    internal void ResetTransform(SourceSpan span)
    {
        lock (gate)
        {
            RequireBitmap(span);
            transform = SKMatrix.CreateIdentity();
        }
    }

    internal void PushTransform(SourceSpan span)
    {
        lock (gate)
        {
            RequireBitmap(span);
            if (transforms.Count >= MaxTransformDepth)
                throw new BasicException(span, "Canvas transform stack exceeds its depth limit.");
            transforms.Push(transform);
        }
    }

    internal void PopTransform(SourceSpan span)
    {
        lock (gate)
        {
            RequireBitmap(span);
            if (!transforms.TryPop(out var previous))
                throw new BasicException(span, "Canvas transform stack is empty.");
            transform = previous;
        }
    }

    internal BasicUiCanvas Clone(SourceSpan span)
    {
        lock (gate)
        {
            var copy = RequireBitmap(span).Copy()
                ?? throw new BasicException(span, "Unable to clone the canvas.");
            return new BasicUiCanvas(copy, transform, transforms.Reverse());
        }
    }

    internal string GetPixel(long x, long y, SourceSpan span)
    {
        lock (gate)
        {
            var target = RequireBitmap(span);
            if (x < 0 || y < 0 || x >= target.Width || y >= target.Height)
                throw new BasicException(span, "Canvas pixel coordinates are outside its bounds.");
            var color = target.GetPixel((int)x, (int)y);
            return $"#{color.Alpha:X2}{color.Red:X2}{color.Green:X2}{color.Blue:X2}";
        }
    }

    private void ReplaceBitmap(SKBitmap replacement)
    {
        bitmap!.Dispose();
        bitmap = replacement;
        MarkChanged();
    }

    private void MarkChanged()
    {
        webUrl = null;
        webHtml = null;
        revision = Interlocked.Increment(ref lastRevision);
        png = null;
    }

    private SKBitmap RequireBitmap(SourceSpan span) =>
        bitmap ?? throw new BasicException(span, "This canvas has been disposed.");

    private static SKBitmap AllocateBitmap(long width, long height, SourceSpan span)
    {
        ValidateDimensions(width, height, span);
        var result = new SKBitmap();
        if (!result.TryAllocPixels(new SKImageInfo((int)width, (int)height, SKColorType.Rgba8888, SKAlphaType.Premul)))
        {
            result.Dispose();
            throw new BasicException(span, "Unable to allocate the canvas pixels.");
        }
        result.Erase(SKColors.Transparent);
        return result;
    }

    private static void ValidateDimensions(long width, long height, SourceSpan span)
    {
        if (width <= 0 || height <= 0 || width > MaxDimension || height > MaxDimension || width * height > MaxPixels)
            throw new BasicException(span, $"Canvas dimensions must be between 1 and {MaxDimension} with at most {MaxPixels:N0} pixels.");
    }

    private static SKPoint Point(object?[] values, int start, SourceSpan span) =>
        new(Coordinate(values[start], span), Coordinate(values[start + 1], span));

    private static SKRect Rectangle(object?[] values, int start, SourceSpan span) =>
        SKRect.Create(Coordinate(values[start], span), Coordinate(values[start + 1], span),
            Positive(values[start + 2], MaxCoordinate, "Shape width", span),
            Positive(values[start + 3], MaxCoordinate, "Shape height", span));

    private static SKPoint[] Points(object? xValue, object? yValue, bool closed, SourceSpan span)
    {
        if (xValue is not BasicArray xs || yValue is not BasicArray ys ||
            xs.ElementType is not ("Integer" or "Double") || ys.ElementType is not ("Integer" or "Double"))
            throw new BasicException(span, "Canvas paths require two numeric arrays.");
        if (xs.Length != ys.Length || xs.Length < (closed ? 3 : 2) || xs.Length > MaxPoints)
            throw new BasicException(span, $"Canvas paths require matching coordinate arrays with {(closed ? 3 : 2)} to {MaxPoints} points.");
        var points = new SKPoint[(int)xs.Length];
        for (int i = 0; i < points.Length; i++)
        {
            float x = xs.ElementType == "Integer" ? Coordinate(xs.ReadIntegerAt(i), span) : Coordinate(xs.ReadDoubleAt(i), span);
            float y = ys.ElementType == "Integer" ? Coordinate(ys.ReadIntegerAt(i), span) : Coordinate(ys.ReadDoubleAt(i), span);
            points[i] = new SKPoint(x, y);
        }
        return points;
    }

    private static float Stroke(object?[] values, int index, SourceSpan span) =>
        values.Length > index ? Positive(values[index], MaxTextSize, "Stroke width", span) : 1;

    private static float Positive(object? value, float maximum, string label, SourceSpan span)
    {
        float coordinate = Coordinate(value, span);
        if (coordinate <= 0 || coordinate > maximum)
            throw new BasicException(span, $"{label} must be greater than zero and at most {maximum}.");
        return coordinate;
    }

    private static float Coordinate(object? value, SourceSpan span)
    {
        double number = value switch
        {
            double real => real,
            long integer => integer,
            _ => throw new BasicException(span, "Canvas coordinates must be numeric.")
        };
        if (!double.IsFinite(number) || Math.Abs(number) > MaxCoordinate)
            throw new BasicException(span, "Canvas coordinates must be finite and within ±10,000,000.");
        return (float)number;
    }

    internal static SKColor ReadColor(object? value, SourceSpan span)
    {
        if (value is string text)
        {
            if (text.Length is 7 or 9 && text[0] == '#' &&
                uint.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint hex))
                return new SKColor(text.Length == 7 ? hex | 0xFF000000 : hex);
            var color = text.ToUpperInvariant() switch
            {
                "TRANSPARENT" => SKColors.Transparent,
                "BLACK" => SKColors.Black,
                "WHITE" => SKColors.White,
                "RED" => SKColors.Red,
                "GREEN" => SKColors.Green,
                "BLUE" => SKColors.Blue,
                "YELLOW" => SKColors.Yellow,
                "CYAN" or "AQUA" => SKColors.Cyan,
                "MAGENTA" or "FUCHSIA" => SKColors.Magenta,
                "GRAY" or "GREY" => SKColors.Gray,
                "SILVER" => SKColors.Silver,
                "ORANGE" => SKColors.Orange,
                "PURPLE" => SKColors.Purple,
                "PINK" => SKColors.Pink,
                "BROWN" => SKColors.Brown,
                "NAVY" => SKColors.Navy,
                "LIME" => SKColors.Lime,
                "TEAL" => SKColors.Teal,
                "MAROON" => SKColors.Maroon,
                "OLIVE" => SKColors.Olive,
                _ => (SKColor?)null
            };
            if (color is { } named) return named;
        }
        throw new BasicException(span, "Canvas colors must be recognised names, #RRGGBB or #AARRGGBB values.");
    }

    public void Dispose()
    {
        lock (gate)
        {
            bitmap?.Dispose();
            bitmap = null;
            png = null;
            webUrl = null;
            webHtml = null;
            transforms.Clear();
        }
    }
}
