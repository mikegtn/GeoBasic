using System.Globalization;
using System.Text;

namespace GeoBasic.Core;

/// <summary>Percent-encoding of text for URLs, and the names and values in a query string.</summary>
internal static class UrlText
{
    private enum Fault { None, Digits, Unicode }

    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    /// <summary>Encodes everything except the unreserved characters of RFC 3986 as UTF-8 escapes.</summary>
    internal static string Encode(string text, SourceSpan span)
    {
        // EscapeDataString would replace an unpaired surrogate, and so change the text without warning.
        try { Utf8.GetByteCount(text); }
        catch (EncoderFallbackException)
        {
            throw new BasicException(span, "'URLEncode' cannot encode text which contains invalid Unicode.");
        }
        return Uri.EscapeDataString(text);
    }

    /// <summary>Decodes percent escapes once. A plus sign is an ordinary character, as it is in a path.</summary>
    internal static string Decode(string text, SourceSpan span) => TryDecode(text, out string decoded, out int position) switch
    {
        Fault.None => decoded,
        Fault.Digits => throw new BasicException(span,
            $"'URLDecode' expects two hexadecimal digits after the '%' at position {position}."),
        _ => throw new BasicException(span,
            $"'URLDecode' found bytes which are not valid UTF-8 in the escapes at position {position}.")
    };

    /// <summary>
    /// Reads the query string of a URL without a fragment. Names keep their case and order, and a repeated
    /// name keeps all its values. A plus sign is a space, as web forms encode it.
    /// </summary>
    internal static BasicDictionary QueryValues(string url, SourceSpan span)
    {
        var values = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var names = new List<string>();
        int start = url.IndexOf('?');
        string query = start < 0 ? string.Empty : url[(start + 1)..];
        foreach (string field in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int separator = field.IndexOf('=');
            string name = Component(separator < 0 ? field : field[..separator]);
            if (!values.TryGetValue(name, out var entries))
            {
                values.Add(name, entries = []);
                names.Add(name);
            }
            entries.Add(separator < 0 ? string.Empty : Component(field[(separator + 1)..]));
        }

        var result = new BasicDictionary("String", "String[]");
        foreach (string name in names)
            result.Set(name, BasicArray.FromValues("String", values[name].ToArray(), span), span);
        return result;

        string Component(string text) => TryDecode(text.Replace('+', ' '), out string decoded, out _) == Fault.None
            ? decoded
            : throw new BasicException(span, "'QueryValues' found a name or value which is not percent-encoded UTF-8.");
    }

    // The position is that of the first unusable escape sequence, counted from 1.
    private static Fault TryDecode(string text, out string decoded, out int position)
    {
        decoded = text;
        position = 0;
        int escape = text.IndexOf('%');
        if (escape < 0)
            return Fault.None;

        var result = new StringBuilder(text.Length);
        var bytes = new byte[(text.Length - escape) / 3];
        int copied = 0;
        while (escape >= 0)
        {
            result.Append(text, copied, escape - copied);
            // A character may take several escapes, so adjacent escapes are decoded together.
            int next = escape, count = 0;
            for (; next < text.Length && text[next] == '%'; next += 3)
            {
                if (next + 2 >= text.Length || !byte.TryParse(text.AsSpan(next + 1, 2), NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture, out bytes[count++]))
                {
                    position = next + 1;
                    return Fault.Digits;
                }
            }
            try { result.Append(Utf8.GetString(bytes, 0, count)); }
            catch (DecoderFallbackException)
            {
                position = escape + 1;
                return Fault.Unicode;
            }
            copied = next;
            escape = text.IndexOf('%', next);
        }
        decoded = result.Append(text, copied, text.Length - copied).ToString();
        return Fault.None;
    }
}
