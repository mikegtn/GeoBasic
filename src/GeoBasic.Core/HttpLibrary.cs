using System.Net.Http.Headers;
using System.Text;

namespace GeoBasic.Core;

/// <summary>Native text-based HTTP requests.</summary>
internal static class HttpLibrary
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    internal static bool IsBuiltIn(string name) => IsGet(name) || name.Equals("HttpPut", StringComparison.OrdinalIgnoreCase);

    internal static string CheckCall(string name, IReadOnlyList<string> argumentTypes, SourceSpan span)
    {
        if (IsGet(name))
        {
            if (argumentTypes.Count != 1)
                throw new BasicException(span, $"'{name}' expects 1 argument, but received {argumentTypes.Count}.");
        }
        else if (argumentTypes.Count is not (2 or 3))
            throw new BasicException(span, $"'{name}' expects 2 or 3 arguments, but received {argumentTypes.Count}.");

        for (int index = 0; index < argumentTypes.Count; index++)
            if (argumentTypes[index] != "String")
                throw new BasicException(span, $"'{name}' expects String for argument {index + 1}, but received {argumentTypes[index]}.");
        return "String";
    }

    internal static string Invoke(string name, IReadOnlyList<object?> arguments, SourceSpan span,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate((string)arguments[0]!, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host))
            throw new BasicException(span, $"'{name}' requires an absolute HTTP or HTTPS URL.");

        using var request = new HttpRequestMessage(IsGet(name) ? HttpMethod.Get : HttpMethod.Put, uri);
        if (request.Method == HttpMethod.Put)
            request.Content = CreateContent((string)arguments[1]!, arguments.Count == 3 ? (string)arguments[2]! : "text/plain", name, span);

        try
        {
            using var response = Client.SendAsync(request, cancellationToken).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
                throw new BasicException(span, $"'{name}' failed: HTTP {(int)response.StatusCode} {response.ReasonPhrase}.");
            return response.Content.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new BasicException(span, $"'{name}' timed out.");
        }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException)
        {
            throw new BasicException(span, $"'{name}' failed: {error.Message}");
        }
    }

    private static HttpContent CreateContent(string body, string contentType, string name, SourceSpan span)
    {
        if (!MediaTypeHeaderValue.TryParse(contentType, out var mediaType) || mediaType.MediaType is null || mediaType.MediaType.Contains('*'))
            throw new BasicException(span, $"'{name}' requires a valid content type.");
        if (mediaType.CharSet is { } charset && !charset.Trim('"').Equals("utf-8", StringComparison.OrdinalIgnoreCase))
            throw new BasicException(span, $"'{name}' sends UTF-8 text. Specify a UTF-8 content type.");
        mediaType.CharSet = "utf-8";
        var content = new StringContent(body, Encoding.UTF8);
        content.Headers.ContentType = mediaType;
        return content;
    }

    private static bool IsGet(string name) => name.Equals("HttpGet", StringComparison.OrdinalIgnoreCase);
}
