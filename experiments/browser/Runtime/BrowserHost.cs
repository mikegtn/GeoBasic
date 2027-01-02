namespace GeoBasic.Core;

/// <summary>Use the source location of the unsupported operation, even in a linked module.</summary>
internal static class BrowserHost
{
    internal static BasicException Unavailable(SourceSpan span) =>
        new(span, "Operation unavailable in the GeoBasic browser runtime.");
}
