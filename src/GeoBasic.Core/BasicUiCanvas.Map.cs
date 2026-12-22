using SkiaSharp;

namespace GeoBasic.Core;

internal sealed partial class BasicUiCanvas
{
    // Render a complete map frame without holding the canvas lock while drawing
    // (which may include tile requests). Publish the frame in a single revision.
    internal void RenderMap(Action<SKCanvas, int, int> draw, SourceSpan span)
    {
        SKBitmap replacement;
        long previousRevision;
        lock (gate)
        {
            var target = RequireBitmap(span);
            replacement = AllocateBitmap(target.Width, target.Height, span);
            previousRevision = revision;
        }

        bool published = false;
        try
        {
            using (var canvas = new SKCanvas(replacement))
            {
                draw(canvas, replacement.Width, replacement.Height);
                canvas.Flush();
            }
            lock (gate)
            {
                RequireBitmap(span);
                if (revision != previousRevision)
                    throw new BasicException(span, "The canvas changed during map rendering. Render again to update the frame.");
                ReplaceBitmap(replacement);
                published = true;
            }
        }
        finally
        {
            if (!published) replacement.Dispose();
        }
    }
}
