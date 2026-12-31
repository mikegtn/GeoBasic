using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;

namespace GeoBasic.Cli;

// The only script that an enhanced page may execute is part of this command.
// Bind the integrity attribute and the page policy to the exact bytes served.
internal static class PageUpdates
{
    public const string Path = "/_geobasic/updates.js";
    private static readonly byte[] Script = LoadScript();
    private static readonly string Integrity = "sha256-" + Convert.ToBase64String(SHA256.HashData(Script));
    public static readonly string Policy = $"; script-src '{Integrity}'; connect-src 'self'";

    private static byte[] LoadScript()
    {
        using var input = typeof(PageUpdates).Assembly.GetManifestResourceStream("GeoBasic.Http.updates.js")
            ?? throw new InvalidOperationException("Missing GeoBasic browser script.");
        var bytes = new byte[input.Length];
        input.ReadExactly(bytes);
        return bytes;
    }

    public static Task ServeScript(HttpContext context)
    {
        context.Response.ContentType = "text/javascript; charset=utf-8";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
        return context.Response.Body.WriteAsync(Script, context.RequestAborted).AsTask();
    }

    public static string IncludeScript(string markup)
    {
        // RenderHtml always writes a closing body tag and escapes text in the tree.
        int end = markup.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        if (end < 0)
            throw new InvalidOperationException("An enhanced page needs a body element.");
        return markup.Insert(end, $"<script defer src=\"{Path}\" integrity=\"{Integrity}\"></script>");
    }
}
