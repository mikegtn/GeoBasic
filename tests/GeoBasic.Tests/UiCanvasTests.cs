using GeoBasic.Core;
using SkiaSharp;

internal static class UiCanvasTests
{
    private static readonly SourceSpan Span = new(1, 1);

    internal static void Run()
    {
        DrawAndTransform();
        ImageFiles();
        InvalidOperations();
        ConcurrentSnapshots();
    }

    internal static void RunWeb()
    {
        using var canvas = new BasicUiCanvas(16, 16, Span);
        Call(canvas, "Clear", "red");
        var raster = canvas.GetPresentationSnapshot();
        Require(raster.Png is not null && raster.WebUrl is null && raster.WebHtml is null,
            "A new raster must have only its PNG presentation.");
        Call(canvas, "LoadWebPage", "https://example.com/index.html");
        var page = canvas.GetPresentationSnapshot();
        Require(page.WebUrl == "https://example.com/index.html" && page.WebHtml is null && page.Png is null &&
            page.Revision > raster.Revision && page.Width == 16 && page.Height == 16,
            "Canvas must publish only the requested live webpage.");
        Require(canvas.GetPresentationSnapshot() == page, "An unchanged canvas must keep its presentation revision.");
        Require((bool)canvas.ReadMember("IsWebPage", Span)!, "The web property must report a live presentation.");
        Require((string?)canvas.ReadMember("WebUrl", Span) == page.WebUrl, "The canvas must expose the requested URL.");
        Pixel(canvas, 2, 2, "#FFFF0000");
        Reject(() => Call(canvas, "LoadWebPage", "javascript:alert(1)"));
        Reject(() => Call(canvas, "LoadHtml", "broken\0document"));
        Require(canvas.GetPresentationSnapshot() == page, "An invalid navigation must preserve the previous presentation.");

        Call(canvas, "LoadHtml", "<html><title>GeoBasic</title></html>");
        var html = canvas.GetPresentationSnapshot();
        Require(html.WebHtml == "<html><title>GeoBasic</title></html>" && html.WebUrl is null &&
            html.Png is null && html.Revision > page.Revision, "Inline HTML must replace the previous page.");
        Require(canvas.ReadMember("WebUrl", Span) is null, "Inline HTML has no requested URL.");
        Call(canvas, "CloseWebPage");
        var restored = canvas.GetPresentationSnapshot();
        Require(restored.Revision > html.Revision && restored.Png == raster.Png && restored.WebUrl is null &&
            restored.WebHtml is null && !(bool)canvas.ReadMember("IsWebPage", Span)!,
            "Closing the web page must restore the original drawing.");
        Call(canvas, "CloseWebPage");
        Require(canvas.GetPresentationSnapshot() == restored, "Closing an already closed page must be idempotent.");
        Call(canvas, "LoadHtml", "<html></html>");
        Call(canvas, "Clear", "blue");
        Require(!(bool)canvas.ReadMember("IsWebPage", Span)!, "Drawing must switch the presentation to raster.");
        Pixel(canvas, 0, 0, "#FF0000FF");
    }

    private static void DrawAndTransform()
    {
        using var canvas = new BasicUiCanvas(120, 100, Span);
        Pixel(canvas, 0, 0, "#00000000");
        var initial = canvas.GetPngSnapshot(Span);
        Require(ReferenceEquals(initial.Png, canvas.GetPngSnapshot(Span).Png), "Unchanged canvas snapshots must reuse the same encoded image.");
        Call(canvas, "Clear", "white");
        var background = canvas.GetPngSnapshot(Span);
        Require(background.Revision > initial.Revision, "Drawing must advance the image revision.");
        Call(canvas, "DrawRectangle", 4L, 4L, 20L, 14L, "#A02040", true);
        Pixel(canvas, 12, 9, "#FFA02040");
        Call(canvas, "DrawEllipse", 40L, 4L, 20L, 16L, "#FF00FF00", true);
        Pixel(canvas, 50, 12, "#FF00FF00");
        Call(canvas, "DrawLine", 2L, 30L, 25L, 30L, "black", 3L);
        Pixel(canvas, 12, 30, "#FF000000");
        Call(canvas, "DrawPolygon", Integers(30, 50, 50, 30), Doubles(32, 32, 49, 49), "blue", true);
        Pixel(canvas, 39, 40, "#FF0000FF");
        Call(canvas, "DrawPolyline", Doubles(65, 85, 85), Integers(30, 30, 45), "red", 3L);
        Pixel(canvas, 78, 30, "#FFFF0000");

        long previousRevision = canvas.Revision;
        Call(canvas, "Translate", 60L, 60L);
        Call(canvas, "PushTransform");
        Call(canvas, "Scale", 2L, 2L);
        Require(canvas.Revision == previousRevision, "A transform alone must not invalidate the pixel snapshot.");
        Call(canvas, "DrawRectangle", 2L, 2L, 3L, 3L, "black", true);
        Pixel(canvas, 65, 65, "#FF000000");
        Call(canvas, "PopTransform");
        Call(canvas, "DrawRectangle", 14L, 8L, 4L, 4L, "blue", true);
        Pixel(canvas, 75, 69, "#FF0000FF");
        Reject(() => Call(canvas, "PopTransform"));
        Call(canvas, "DrawRectangle", 2L, 15L, 3L, 3L, "red", true);
        Pixel(canvas, 63, 76, "#FFFF0000"); // Failed pop preserves the transform.

        Call(canvas, "ResetTransform");
        Call(canvas, "Translate", 100L, 60L);
        Call(canvas, "Rotate", 90L);
        Call(canvas, "DrawRectangle", 2L, 2L, 8L, 4L, "green", true);
        Pixel(canvas, 96, 65, "#FF008000");
        Call(canvas, "ResetTransform");

        using var clone = (BasicUiCanvas)Call(canvas, "Clone")!;
        Require(clone.Revision != canvas.Revision, "Independent canvases must have distinct snapshot revisions.");
        Pixel(clone, 12, 9, "#FFA02040");
        Call(clone, "Clear", "#000080FF");
        Pixel(clone, 12, 9, "#00000000");
        Pixel(canvas, 12, 9, "#FFA02040");

        using var tile = new BasicUiCanvas(4, 4, Span);
        Call(tile, "Clear", "#FF8800FF");
        Call(canvas, "DrawImage", tile, 5L, 75L, 12L, 12L);
        Pixel(canvas, 8, 80, "#FF8800FF");
        Call(tile, "DrawImage", tile, 0L, 0L); // Safe self-composition.
        Pixel(tile, 2, 2, "#FF8800FF");

        // Render text into a small blank area and check that actual glyphs appear.
        using var letter = new BasicUiCanvas(96, 40, Span);
        Call(letter, "Clear", "white");
        Call(letter, "DrawText", "Canvas", 2L, 27L, 20L, "black");
        using var rendered = SKBitmap.Decode(Convert.FromBase64String(letter.GetPngSnapshot().Png));
        Require(rendered is not null && rendered.Pixels.Any(color => color.Red < 100 && color.Green < 100 && color.Blue < 100),
            "DrawText did not render visible glyphs.");
    }

    private static void ImageFiles()
    {
        using var source = new BasicUiCanvas(24, 16, Span);
        Call(source, "DrawRectangle", 0L, 0L, 12L, 16L, "#FFFF0000", true);
        var directory = Directory.CreateTempSubdirectory("geobasic-canvas-");
        try
        {
            var png = Path.Combine(directory.FullName, "image.png");
            var jpeg = Path.Combine(directory.FullName, "image.jpg");
            var webp = Path.Combine(directory.FullName, "image.webp");
            Call(source, "Save", png);
            Call(source, "Save", jpeg);
            Call(source, "Save", webp);
            using var loaded = new BasicUiCanvas(1, 1, Span);
            Call(loaded, "Translate", 100L, 100L);
            Call(loaded, "Load", png);
            Require(loaded.Width == 24 && loaded.Height == 16, "Loading must replace the canvas dimensions.");
            Pixel(loaded, 4, 4, "#FFFF0000");
            Pixel(loaded, 20, 4, "#00000000");
            Call(loaded, "DrawRectangle", 17L, 3L, 3L, 3L, "blue", true);
            Pixel(loaded, 18, 4, "#FF0000FF"); // Loading resets the old transform.
            Call(loaded, "Resize", 48L, 32L);
            Pixel(loaded, 9, 8, "#FFFF0000");
            Pixel(loaded, 36, 8, "#FF0000FF");
            Call(loaded, "Resize", 60L, 40L, false);
            Pixel(loaded, 9, 8, "#FFFF0000");
            Pixel(loaded, 59, 39, "#00000000");

            Call(loaded, "Load", jpeg);
            var color = SKColor.Parse((string)Call(loaded, "GetPixel", 22L, 2L)!);
            Require(color.Alpha == 255 && color.Red >= 240 && color.Green >= 240 && color.Blue >= 240,
                "JPEG export must flatten transparency onto white.");

            // Insert a valid EXIF orientation tag (rotate 90 degrees clockwise).
            // The decoder should display the image upright and swap its dimensions.
            var rotatedJpeg = Path.Combine(directory.FullName, "oriented.jpg");
            byte[] originalJpeg = File.ReadAllBytes(jpeg);
            byte[] orientation =
            [
                0xff, 0xe1, 0, 34, 0x45, 0x78, 0x69, 0x66, 0, 0,
                0x49, 0x49, 0x2a, 0, 8, 0, 0, 0, 1, 0,
                0x12, 0x01, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0
            ];
            File.WriteAllBytes(rotatedJpeg, [.. originalJpeg[..2], .. orientation, .. originalJpeg[2..]]);
            Call(loaded, "Load", rotatedJpeg);
            Require(loaded.Width == 16 && loaded.Height == 24, "EXIF orientation did not rotate the canvas dimensions.");
            var red = SKColor.Parse((string)Call(loaded, "GetPixel", 8L, 4L)!);
            var white = SKColor.Parse((string)Call(loaded, "GetPixel", 8L, 22L)!);
            Require(red.Red >= 240 && red.Green < 60 && red.Blue < 60 && white.Green >= 240 && white.Blue >= 240,
                "EXIF orientation did not rotate the expected image content.");

            Call(loaded, "Load", webp);
            Pixel(loaded, 20, 4, "#00000000");
            Require(loaded.Width == 24 && loaded.Height == 16, "WebP image dimensions changed.");

            var badPath = Path.Combine(directory.FullName, "bad.png");
            File.WriteAllText(badPath, "not an image");
            var before = loaded.GetPngSnapshot();
            Reject(() => Call(loaded, "Load", badPath));
            Require(loaded.GetPngSnapshot() == before, "A failed image load must retain the prior canvas.");

            var oversize = Path.Combine(directory.FullName, "too-large.png");
            using (var file = File.Create(oversize)) file.SetLength(64 * 1024 * 1024 + 1);
            Reject(() => Call(loaded, "Load", oversize));
            Require(loaded.GetPngSnapshot() == before, "An oversized image must leave the prior canvas intact.");

            var unsupported = Path.Combine(directory.FullName, "preserve.txt");
            File.WriteAllText(unsupported, "existing");
            Reject(() => Call(loaded, "Save", unsupported));
            Require(File.ReadAllText(unsupported) == "existing", "A failed export must preserve the destination.");
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void InvalidOperations()
    {
        Reject(() => { using var _ = new BasicUiCanvas(0, 12, Span); });
        Reject(() => { using var _ = new BasicUiCanvas(8192, 8192, Span); });
        Reject(() => { using var _ = new BasicUiCanvas(long.MaxValue, 1, Span); });
        using var canvas = new BasicUiCanvas(10, 10, Span);
        var prior = canvas.GetPngSnapshot();
        Reject(() => Call(canvas, "Clear", "#FF00ZZ"));
        Reject(() => Call(canvas, "DrawLine", double.NaN, 1L, 2L, 1L, "black"));
        Reject(() => Call(canvas, "DrawRectangle", 1L, 1L, -5L, 3L, "black"));
        Reject(() => Call(canvas, "DrawPolygon", Integers(1, 2, 3), Integers(1, 2), "black"));
        Reject(() => Call(canvas, "DrawText", "text", 1L, 1L, 0L, "black"));
        Reject(() => Call(canvas, "Resize", 1L, long.MaxValue));
        Reject(() => Call(canvas, "GetPixel", 10L, 1L));
        Reject(() => Call(canvas, "Scale", 0L, 1L));
        Require(canvas.GetPngSnapshot() == prior, "Failed drawing operations must leave the pixel snapshot unchanged.");
        canvas.Dispose();
        Reject(() => Call(canvas, "Clear", "white"));
    }

    private static void ConcurrentSnapshots()
    {
        using var canvas = new BasicUiCanvas(16, 16, Span);
        using var other = new BasicUiCanvas(16, 16, Span);
        // Use two reciprocal draws to exercise the source snapshot lock order,
        // while snapshots and resizes race on the first canvas.
        var workers = new[]
        {
            Task.Run(() =>
            {
                for (int i = 0; i < 60; i++)
                {
                    Call(canvas, "Resize", i % 2 == 0 ? 32L : 16L, 16L);
                    Call(canvas, "Clear", i % 2 == 0 ? "white" : "black");
                    Call(canvas, "DrawImage", other, 0L, 0L);
                }
            }),
            Task.Run(() =>
            {
                long previous = 0;
                for (int i = 0; i < 60; i++)
                {
                    Call(other, "DrawImage", canvas, 0L, 0L);
                    var snapshot = canvas.GetPngSnapshot();
                    using var decoded = SKBitmap.Decode(Convert.FromBase64String(snapshot.Png));
                    Require(decoded is not null && decoded.Width == snapshot.Width && decoded.Height == snapshot.Height &&
                        snapshot.Revision >= previous, "A concurrent snapshot contained inconsistent image metadata.");
                    previous = snapshot.Revision;
                }
            })
        };
        Require(Task.WaitAll(workers, TimeSpan.FromSeconds(15)), "Concurrent canvas composition deadlocked.");
    }

    private static BasicArray Integers(params long[] values) => BasicArray.FromValues("Integer", values.Cast<object?>().ToArray(), Span);
    private static BasicArray Doubles(params double[] values) => BasicArray.FromValues("Double", values.Cast<object?>().ToArray(), Span);
    private static object? Call(BasicUiCanvas canvas, string method, params object?[] values) => canvas.CallMethod(method, values, Span);

    private static void Pixel(BasicUiCanvas canvas, long x, long y, string expected)
    {
        string actual = (string)Call(canvas, "GetPixel", x, y)!;
        Require(actual == expected, $"Expected canvas pixel ({x},{y}) to be {expected}; received {actual}.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (BasicException) { return; }
        throw new InvalidOperationException("Expected an invalid canvas operation to fail.");
    }
}
