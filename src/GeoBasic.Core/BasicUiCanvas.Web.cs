namespace GeoBasic.Core;

internal sealed partial class BasicUiCanvas
{
    private string? webUrl;
    private string? webHtml;

    internal void LoadWebPage(string url, SourceSpan span)
    {
        if (url.Length > 8192 || url.Any(char.IsControl) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var address) ||
            address.Scheme is not ("http" or "https" or "file"))
            throw new BasicException(span, "Canvas web pages require an absolute HTTP, HTTPS or file URL.");
        lock (gate)
        {
            RequireBitmap(span);
            webUrl = address.AbsoluteUri;
            webHtml = null;
            revision = Interlocked.Increment(ref lastRevision);
        }
    }

    internal void LoadHtml(string html, SourceSpan span)
    {
        // Native engines impose different size restrictions on in-memory documents.
        // Enforce a portable limit so the same source works in every native web client.
        if (System.Text.Encoding.UTF8.GetByteCount(html) > 500_000 || html.Contains('\0'))
            throw new BasicException(span, "Canvas HTML must be at most 500 KB in UTF-8 and contain no NUL characters.");
        lock (gate)
        {
            RequireBitmap(span);
            webUrl = null;
            webHtml = html;
            revision = Interlocked.Increment(ref lastRevision);
        }
    }

    internal void CloseWebPage(SourceSpan span)
    {
        lock (gate)
        {
            RequireBitmap(span);
            if (webUrl is null && webHtml is null) return;
            webUrl = null;
            webHtml = null;
            revision = Interlocked.Increment(ref lastRevision);
        }
    }

    internal (string? Png, long Revision, int Width, int Height, string? WebUrl, string? WebHtml) GetPresentationSnapshot()
    {
        lock (gate)
        {
            var target = RequireBitmap(default);
            return (webUrl is null && webHtml is null ? GetPngSnapshot().Png : null,
                revision, target.Width, target.Height, webUrl, webHtml);
        }
    }
}
