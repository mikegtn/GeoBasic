using SkiaSharp;

namespace GeoBasic.Core;

internal sealed partial class BasicUiCanvas
{
    internal void Resize(long width, long height, bool resample, SourceSpan span)
    {
        lock (gate)
        {
            var previous = RequireBitmap(span);
            ValidateDimensions(width, height, span);
            if (previous.Width == width && previous.Height == height) return;
            var replacement = AllocateBitmap(width, height, span);
            try
            {
                using var canvas = new SKCanvas(replacement);
                using var image = SKImage.FromBitmap(previous);
                if (resample)
                    canvas.DrawImage(image, SKRect.Create((int)width, (int)height), SmoothSampling, null);
                else
                    canvas.DrawImage(image, 0, 0, NearestSampling, null);
            }
            catch
            {
                replacement.Dispose();
                throw;
            }
            ReplaceBitmap(replacement);
        }
    }

    internal void Load(string path, SourceSpan span)
    {
        try
        {
            // Inspect dimensions before allocating any decoded raster. Read a
            // strictly bounded file to prevent unbounded decoder input.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > MaxImageBytes)
                throw new BasicException(span, "Canvas image files must be non-empty and at most 64 MiB.");
            var data = new byte[(int)stream.Length];
            stream.ReadExactly(data);
            LoadBinary(data, span);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new BasicException(span, "Unable to load the canvas image: " + error.Message);
        }
    }

    internal void LoadBinary(byte[] data, SourceSpan span)
    {
        SKBitmap? replacement = null;
        try
        {
            if (data.LongLength is <= 0 or > MaxImageBytes)
                throw new BasicException(span, "Canvas images must be non-empty and at most 64 MiB.");
            using var encoded = SKData.CreateCopy(data);
            using var codec = SKCodec.Create(encoded);
            if (codec is null)
                throw new BasicException(span, "The canvas image format is not recognised.");
            var info = codec.Info;
            ValidateDimensions(info.Width, info.Height, span);
            replacement = AllocateBitmap(info.Width, info.Height, span);
            var status = codec.GetPixels(replacement.Info, replacement.GetPixels(), replacement.RowBytes, SKCodecOptions.Default);
            if (status != SKCodecResult.Success)
                throw new BasicException(span, $"Unable to decode the complete canvas image ({status}).");

            var orientation = codec.EncodedOrigin;
            if (orientation != SKEncodedOrigin.TopLeft)
            {
                var oriented = Orient(replacement, orientation, span);
                replacement.Dispose();
                replacement = oriented;
            }
            lock (gate)
            {
                RequireBitmap(span);
                ReplaceBitmap(replacement);
                replacement = null;
                transform = SKMatrix.CreateIdentity();
                transforms.Clear();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new BasicException(span, "Unable to load the canvas image: " + error.Message);
        }
        finally { replacement?.Dispose(); }
    }

    // Some image formats store their rotation or reflection separately from the
    // raster. Present the physically oriented image to each toolkit.
    private static SKBitmap Orient(SKBitmap source, SKEncodedOrigin orientation, SourceSpan span)
    {
        float width = source.Width;
        float height = source.Height;
        bool transpose = orientation is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var matrix = orientation switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, width, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, width, 0, -1, height, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, height, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, height, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, height, -1, 0, width, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, width, 0, 0, 1),
            _ => SKMatrix.CreateIdentity()
        };
        var replacement = AllocateBitmap(transpose ? source.Height : source.Width,
            transpose ? source.Width : source.Height, span);
        try
        {
            using var canvas = new SKCanvas(replacement);
            using var image = SKImage.FromBitmap(source);
            canvas.SetMatrix(matrix);
            canvas.DrawImage(image, 0, 0, NearestSampling, null);
            return replacement;
        }
        catch
        {
            replacement.Dispose();
            throw;
        }
    }

    internal void Save(string path, SourceSpan span)
    {
        string? temporary = null;
        bool ownsTemporary = false;
        try
        {
            var fullPath = Path.GetFullPath(path);
            var format = Path.GetExtension(fullPath).ToLowerInvariant() switch
            {
                ".png" => SKEncodedImageFormat.Png,
                ".jpg" or ".jpeg" => SKEncodedImageFormat.Jpeg,
                ".webp" => SKEncodedImageFormat.Webp,
                _ => throw new BasicException(span, "Canvas images can be saved as PNG, JPEG or WebP.")
            };
            byte[] data;
            lock (gate)
            {
                var target = RequireBitmap(span);
                // JPEG has no alpha channel. Flatten onto white so transparent
                // regions display predictably in exported images.
                using var flattened = format == SKEncodedImageFormat.Jpeg ? Flatten(target, span) : null;
                using var encoded = (flattened ?? target).Encode(format, format == SKEncodedImageFormat.Png ? 100 : 90)
                    ?? throw new BasicException(span, "Unable to encode the canvas image.");
                data = encoded.ToArray();
            }

            // Encode completely before touching the destination. A failed write
            // leaves any existing image intact.
            temporary = Path.Combine(Path.GetDirectoryName(fullPath)!, $".geobasic-canvas-{Guid.NewGuid():N}.tmp");
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporary = true;
                output.Write(data);
            }
            File.Move(temporary, fullPath, overwrite: true);
            ownsTemporary = false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new BasicException(span, "Unable to save the canvas image: " + error.Message);
        }
        finally
        {
            if (ownsTemporary)
                try { File.Delete(temporary!); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
        }
    }

    private static SKBitmap Flatten(SKBitmap source, SourceSpan span)
    {
        var flattened = AllocateBitmap(source.Width, source.Height, span);
        try
        {
            flattened.Erase(SKColors.White);
            using var canvas = new SKCanvas(flattened);
            using var image = SKImage.FromBitmap(source);
            canvas.DrawImage(image, 0, 0, NearestSampling, null);
            return flattened;
        }
        catch
        {
            flattened.Dispose();
            throw;
        }
    }
}
