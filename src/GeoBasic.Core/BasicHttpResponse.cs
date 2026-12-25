namespace GeoBasic.Core;

/// <summary>An immutable HTTP response with reference identity.</summary>
internal sealed class BasicHttpResponse
{
    // Header names and query names may both occur more than once.
    internal const string ValuesTypeName = "Dictionary(Of String,String[])";
    private readonly Dictionary<string, string[]> headers;
    private readonly byte[] content;
    private readonly string? contentType;
    private BasicBinaryData? data;

    public BasicHttpResponse(string url, long statusCode, string reasonPhrase, string body, byte[] content, string? contentType,
        IEnumerable<KeyValuePair<string, IEnumerable<string>>> headers)
    {
        Url = url;
        StatusCode = statusCode;
        ReasonPhrase = reasonPhrase;
        Body = body;
        this.content = content;
        this.contentType = contentType;
        this.headers = headers.GroupBy(header => header.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key.ToLowerInvariant(),
                group => group.SelectMany(header => header.Value).ToArray(),
                StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The requested address in its encoded form, without credentials or a fragment.</summary>
    public string Url { get; }
    public long StatusCode { get; }
    public string ReasonPhrase { get; }
    public string Body { get; }
    public bool IsSuccess => StatusCode is >= 200 and < 300;

    /// <summary>The response's original bytes. Every read returns the same reference.</summary>
    public BasicBinaryData ReadData(SourceSpan span) =>
        LazyInitializer.EnsureInitialized(ref data, () => BasicBinaryData.FromResponse(content, contentType, span));

    // The language's arrays and dictionaries are mutable. Each read returns
    // independent storage, preserving the response and all repeated values.
    public BasicArray HeaderValues(string name, SourceSpan span) =>
        BasicArray.FromValues("String", headers.TryGetValue(name, out var values) ? values : [], span);

    public BasicDictionary HeadersSnapshot(SourceSpan span)
    {
        var snapshot = new BasicDictionary("String", "String[]");
        foreach (var (name, values) in headers)
            snapshot.Set(name, BasicArray.FromValues("String", values, span), span);
        return snapshot;
    }

    public BasicDictionary QueryValues(SourceSpan span) => UrlText.QueryValues(Url, span);

    public object ReadMember(string name, SourceSpan span) => name.ToUpperInvariant() switch
    {
        "URL" => Url,
        "STATUSCODE" => StatusCode,
        "REASONPHRASE" => ReasonPhrase,
        "BODY" => Body,
        "DATA" => ReadData(span),
        "ISSUCCESS" => IsSuccess,
        "HEADERS" => HeadersSnapshot(span),
        _ => throw new InvalidOperationException($"Unresolved HTTP response member '{name}'.")
    };
}
