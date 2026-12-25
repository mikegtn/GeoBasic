using System.ComponentModel;

namespace GeoBasic.Core;

// Called only by verified, confined CLR routines. Shared or escaping arrays
// still use the BasicArray representation and its volatile element accesses.
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ClrStringRuntime
{
    public static string[] Split(string text, string separator, ClrClassFaultContext context, int span) =>
        CollectionLibrary.SplitToStrings(text, separator, context.SpanAt(span));

    public static string Join(string name, string[]? array, string separator, ClrClassFaultContext context, int span) =>
        array is null
            ? throw new BasicException(context.SpanAt(span), $"'{name}' cannot operate on an array that is Nothing.")
            : string.Join(separator, array);

    public static long ArrayLength(Array? array, ClrClassFaultContext context, int span) =>
        array?.LongLength ?? throw new BasicException(context.SpanAt(span), "Len cannot read the length of Nothing.");

    public static string FormatInteger(long value) => StandardLibrary.FormatInteger(value);

    public static string FormatDouble(double value) => StandardLibrary.FormatDouble(value);

    public static string FormatBoolean(bool value) => StandardLibrary.FormatBoolean(value);

    public static long InStr(string text, string search) => StandardLibrary.InStr(text, search);
    public static long InStrAny(string text, string characters, long start, ClrClassFaultContext context, int span) =>
        StandardLibrary.InStrAny(text, characters, start, context.SpanAt(span));
    public static long InStrNotAny(string text, string characters, long start, ClrClassFaultContext context, int span) =>
        StandardLibrary.InStrNotAny(text, characters, start, context.SpanAt(span));
    public static string UrlEncode(string text, ClrClassFaultContext context, int span) =>
        UrlText.Encode(text, context.SpanAt(span));
    public static string UrlDecode(string text, ClrClassFaultContext context, int span) =>
        UrlText.Decode(text, context.SpanAt(span));
    public static long CharCode(string text, ClrClassFaultContext context, int span) =>
        StandardLibrary.CharCode(text, context.SpanAt(span));
    public static string CharFromCode(long code, ClrClassFaultContext context, int span) =>
        StandardLibrary.CharFromCode(code, context.SpanAt(span));
    public static bool CharIsLetter(string text, ClrClassFaultContext context, int span) =>
        StandardLibrary.CharIsLetter(text, context.SpanAt(span));
    public static bool CharIsDigit(string text, ClrClassFaultContext context, int span) =>
        StandardLibrary.CharIsDigit(text, context.SpanAt(span));
    public static bool CharIsWhitespace(string text, ClrClassFaultContext context, int span) =>
        StandardLibrary.CharIsWhitespace(text, context.SpanAt(span));

    public static string Left(string text, long count, ClrClassFaultContext context, int span) =>
        StandardLibrary.Left(text, count, context.SpanAt(span));

    public static string Right(string text, long count, ClrClassFaultContext context, int span) =>
        StandardLibrary.Right(text, count, context.SpanAt(span));

    public static string Mid(string text, long start, long count, ClrClassFaultContext context, int span) =>
        StandardLibrary.Mid(text, start, count, context.SpanAt(span));

    public static string Replace(string name, string text, string oldValue, string newValue,
        ClrClassFaultContext context, int span) =>
        StandardLibrary.Replace(name, text, oldValue, newValue, context.SpanAt(span));
}
