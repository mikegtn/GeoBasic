using System.Net.Http.Headers;
using System.Text;

namespace GeoBasic.Core;

/// <summary>Native HTTP requests with text or binary bodies.</summary>
internal static class HttpLibrary
{
    // Looking up a built-in must work on hosts without a sockets implementation.
    private static readonly Lazy<HttpClient> SharedClient = new(() =>
        new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        })
        {
            Timeout = TimeSpan.FromSeconds(30)
        });

    private static HttpClient Client => SharedClient.Value;

    private const string HeadersType = "Dictionary(Of String,String)";
    private static readonly string[][] NoBodySignatures = [["String"], ["String", HeadersType]];
    private static readonly string[][] BodySignatures =
    [
        ["String", "String"],
        ["String", "String", "String"],
        ["String", "String", HeadersType],
        ["String", "String", "String", HeadersType],
        // Binary data always states its content type. This also tells a Nothing body apart from omitted headers.
        ["String", McpBindings.BinaryType, "String"],
        ["String", McpBindings.BinaryType, "String", HeadersType]
    ];
    private static readonly Dictionary<string, string[][]> Signatures = new(StringComparer.OrdinalIgnoreCase)
    {
        ["HttpGet"] = NoBodySignatures,
        ["HttpDelete"] = NoBodySignatures,
        ["HttpPost"] = BodySignatures,
        ["HttpPut"] = BodySignatures,
        ["HttpRequest"] = [.. NoBodySignatures.Concat(BodySignatures).Select(signature => new[] { "String" }.Concat(signature).ToArray())],
        ["HttpBasicAuth"] = [["String", "String"]],
        ["HttpBearerAuth"] = [["String"]]
    };

    // The client owns authority, framing and connection management.
    private static readonly HashSet<string> ReservedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Content-Length", "Transfer-Encoding", "Connection", "Proxy-Connection", "Keep-Alive", "Trailer", "TE", "Upgrade"
    };

    internal static bool IsBuiltIn(string name) => Signatures.ContainsKey(name);

    internal static string CheckCall(string name, IReadOnlyList<string> argumentTypes, SourceSpan span)
    {
        var signatures = Signatures[name];
        var candidates = signatures.Where(signature => signature.Length == argumentTypes.Count).ToArray();
        if (candidates.Length == 0)
        {
            var counts = signatures.Select(signature => signature.Length).Distinct().Order();
            throw new BasicException(span, $"'{name}' expects {string.Join(" or ", counts)} arguments, but received {argumentTypes.Count}.");
        }

        for (int index = 0; index < argumentTypes.Count; index++)
        {
            string actual = argumentTypes[index];
            var matches = candidates.Where(signature => signature[index] == actual ||
                (signature[index] == HeadersType && actual == "Nothing")).ToArray();
            if (matches.Length == 0)
            {
                string expected = string.Join(" or ", candidates.Select(signature => signature[index]).Distinct());
                throw new BasicException(span, $"'{name}' expects {expected} for argument {index + 1}, but received {actual}." + OptionalValues.Advice(expected, actual));
            }
            candidates = matches;
        }

        return name.Equals("HttpRequest", StringComparison.OrdinalIgnoreCase) ? "HttpResponse" : "String";
    }

    internal static object Invoke(string name, IReadOnlyList<object?> arguments, SourceSpan span,
        CancellationToken cancellationToken)
    {
        string operation = name.ToUpperInvariant();
        if (operation == "HTTPBASICAUTH")
            return BasicAuth((string)arguments[0]!, (string)arguments[1]!, span);
        if (operation == "HTTPBEARERAUTH")
            return BearerAuth((string)arguments[0]!, span);

        bool detailed = operation == "HTTPREQUEST";
        string method = detailed ? (string)arguments[0]! : operation["HTTP".Length..];
        if (!IsToken(method))
            throw new BasicException(span, $"'{name}' requires a valid HTTP method.");

        int index = detailed ? 1 : 0;
        if (!Uri.TryCreate((string)arguments[index++]!, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host))
            throw new BasicException(span, $"'{name}' requires an absolute HTTP or HTTPS URL.");

        // The checked overloads permit a body and content type in that order,
        // followed by the optional dictionary. A dictionary can be passed directly.
        if (index + 1 < arguments.Count && arguments[index] is null)
            throw new BasicException(span, $"'{name}' requires a BinaryData value for its body.");
        object? body = index < arguments.Count && arguments[index] is string or BasicBinaryData ? arguments[index++] : null;
        string? contentType = index < arguments.Count && arguments[index] is string ? (string)arguments[index++]! : null;
        var headers = SnapshotHeaders(index < arguments.Count ? (BasicDictionary?)arguments[index] : null, name, span);
        return SendCore(name, method, uri, body, contentType, headers, detailed, span, cancellationToken);
    }

    internal static BasicHttpResponse Send(string name, string method, Uri uri, string? body, string? contentType,
        IReadOnlyDictionary<string, string> headers, SourceSpan span, CancellationToken cancellationToken, long? responseLimit = null)
    {
        if (!IsToken(method))
            throw new BasicException(span, $"'{name}' requires a valid HTTP method.");
        return (BasicHttpResponse)SendCore(name, method, uri, body, contentType,
            ValidateHeaders(headers, name, span), true, span, cancellationToken, responseLimit);
    }

    // The body is a String, BasicBinaryData or null.
    private static object SendCore(string name, string method, Uri uri, object? body, string? contentType,
        Dictionary<string, string> headers, bool detailed, SourceSpan span, CancellationToken cancellationToken, long? responseLimit = null)
    {
        try
        {
            using var request = CreateRequest(name, method, uri, body, contentType, headers, span);

            using var deadline = responseLimit.HasValue ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
            deadline?.CancelAfter(Client.Timeout);
            CancellationToken token = deadline?.Token ?? cancellationToken;
            var completion = responseLimit.HasValue ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead;
            using var response = Client.SendAsync(request, completion, token).GetAwaiter().GetResult();
            if (!detailed && !response.IsSuccessStatusCode)
                throw new BasicException(span, $"'{name}' failed: HTTP {(int)response.StatusCode}.");
            if (responseLimit.HasValue)
            {
                if (response.Content.Headers.ContentLength > responseLimit.Value)
                    throw new BasicException(span, $"'{name}' response exceeds its size limit.");
                response.Content.LoadIntoBufferAsync(responseLimit.Value, token).GetAwaiter().GetResult();
            }
            string text = response.Content.ReadAsStringAsync(token).GetAwaiter().GetResult();
            return detailed
                ? new BasicHttpResponse(uri.GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped),
                    (long)response.StatusCode, response.ReasonPhrase ?? string.Empty, text,
                    response.Content.ReadAsByteArrayAsync(token).GetAwaiter().GetResult(), response.Content.Headers.ContentType?.ToString(),
                    response.Headers.Concat(response.Content.Headers).Concat(response.TrailingHeaders))
                : text;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new BasicException(span, $"'{name}' timed out.");
        }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or IOException or ArgumentException or NotSupportedException)
        {
            // Host exception messages may include credentials or other request data.
            throw new BasicException(span, $"'{name}' failed to send the request or read the response.");
        }
    }

    /// <summary>Opens a live SSE response without loading the response body.</summary>
    internal static HttpResponseMessage OpenEventStream(string name, Uri uri, string body,
        IReadOnlyDictionary<string, string> headers, long responseLimit, SourceSpan span, CancellationToken cancellationToken)
    {
        HttpResponseMessage? response = null;
        bool transferred = false;
        try
        {
            var requestHeaders = ValidateHeaders(headers, name, span);
            requestHeaders["Accept"] = "text/event-stream";
            using var request = CreateRequest(name, "POST", uri, body, "application/json", requestHeaders, span);
            response = Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
                throw new BasicException(span, $"'{name}' failed: HTTP {(int)response.StatusCode}.");
            if (response.Content.Headers.ContentLength > responseLimit)
                throw new BasicException(span, $"'{name}' response exceeds its size limit.");
            if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
                throw new BasicException(span, $"'{name}' requires an event-stream response.");
            transferred = true;
            return response;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new BasicException(span, $"'{name}' timed out.");
        }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or IOException or ArgumentException or NotSupportedException)
        {
            throw new BasicException(span, $"'{name}' failed to open the response stream.");
        }
        finally
        {
            if (!transferred) response?.Dispose();
        }
    }

    private static HttpRequestMessage CreateRequest(string name, string method, Uri uri, object? body, string? contentType,
        Dictionary<string, string> headers, SourceSpan span)
    {
        if (headers.Remove("Content-Type", out string? headerContentType))
        {
            if (body is null)
                throw new BasicException(span, $"'{name}' requires a request body when Content-Type is supplied.");
            if (contentType is not null)
                throw new BasicException(span, $"'{name}' received Content-Type in both the headers and content type argument.");
            contentType = headerContentType;
        }

        var request = new HttpRequestMessage(new HttpMethod(method), uri);
        try
        {
            if (body is not null)
                request.Content = CreateContent(body, contentType ?? "text/plain", name, span);

            foreach (var (header, value) in headers)
            {
                if (!request.Headers.TryAddWithoutValidation(header, value) &&
                    !(request.Content?.Headers.TryAddWithoutValidation(header, value) ?? false))
                    throw new BasicException(span, $"'{name}' received a header that is invalid for this request.");
            }
            return request;
        }
        catch
        {
            request.Dispose();
            throw;
        }
    }

    private static Dictionary<string, string> SnapshotHeaders(BasicDictionary? source, string name, SourceSpan span)
    {
        return ValidateHeaders(source?.Entries.Select(entry => new KeyValuePair<string, string>(
            (string)entry.Key, (string)entry.Value.Value!)) ?? [], name, span);
    }

    internal static Dictionary<string, string> ValidateHeaders(IEnumerable<KeyValuePair<string, string>> source, string name, SourceSpan span)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (header, value) in source)
        {
            ValidateHeader(header, value, name, span);
            if (!headers.TryAdd(header, value))
                throw new BasicException(span, $"'{name}' received duplicate HTTP header names.");
        }
        return headers;
    }

    internal static void ValidateHeader(string header, string value, string name, SourceSpan span)
    {
        if (!IsToken(header) || value.Any(character => character != '\t' && char.IsControl(character)))
            throw new BasicException(span, $"'{name}' received an invalid HTTP header name or value.");
        if (ReservedHeaders.Contains(header))
            throw new BasicException(span, $"'{name}' cannot override the {header} header.");
    }

    private static bool IsToken(string value) => value.Length > 0 &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || "!#$%&'*+-.^_`|~".Contains(character));

    private static HttpContent CreateContent(object body, string contentType, string name, SourceSpan span)
    {
        if (contentType.Any(character => character != '\t' && char.IsControl(character)) ||
            !MediaTypeHeaderValue.TryParse(contentType, out var mediaType) || mediaType.MediaType is null || mediaType.MediaType.Contains('*'))
            throw new BasicException(span, $"'{name}' requires a valid content type.");
        if (body is BasicBinaryData data)
        {
            var binary = new ReadOnlyMemoryContent(data.Bytes);
            binary.Headers.ContentType = mediaType;
            return binary;
        }
        if (mediaType.CharSet is { } charset && !charset.Trim('"').Equals("utf-8", StringComparison.OrdinalIgnoreCase))
            throw new BasicException(span, $"'{name}' sends UTF-8 text. Specify a UTF-8 content type.");
        mediaType.CharSet = "utf-8";
        var content = new StringContent((string)body, Encoding.UTF8);
        content.Headers.ContentType = mediaType;
        return content;
    }

    internal static string BasicAuth(string username, string password, SourceSpan span)
    {
        if (username.Contains(':') || username.Any(char.IsControl) || password.Any(char.IsControl))
            throw new BasicException(span, "'HttpBasicAuth' received invalid credentials.");
        return "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(username + ":" + password));
    }

    internal static string BearerAuth(string token, SourceSpan span)
    {
        int padding = token.IndexOf('=');
        if (padding < 0)
            padding = token.Length;
        if (padding == 0 ||
            !token[..padding].All(character => char.IsAsciiLetterOrDigit(character) || "-._~+/".Contains(character)) ||
            !token[padding..].All(character => character == '='))
            throw new BasicException(span, "'HttpBearerAuth' requires a valid bearer token.");
        return "Bearer " + token;
    }
}
