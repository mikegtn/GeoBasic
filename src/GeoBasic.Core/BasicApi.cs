using System.Text;
using System.Text.Json;

namespace GeoBasic.Core;

/// <summary>The authenticated HTTP transport for a GeoBasic API instance.</summary>
internal sealed class BasicApi
{
    private readonly object gate = new();
    private readonly Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
    private Uri? endpoint;
    private string authType = "None";
    private string? authToken;
    private string? authUser;
    private string authHeader = "X-API-Key";

    internal BasicApi(string? endpoint, SourceSpan span)
    {
        if (endpoint is not null) this.endpoint = CheckEndpoint(endpoint, span);
    }

    internal object ReadMember(string name, SourceSpan span)
    {
        lock (gate)
        {
            return name.ToUpperInvariant() switch
            {
                "ENDPOINT" => endpoint?.AbsoluteUri ?? "",
                "AUTHTYPE" => authType,
                "AUTHUSER" => authUser ?? "",
                "AUTHHEADER" => authHeader,
                "AUTHTOKEN" => throw new BasicException(span, "API.AuthToken is write-only."),
                _ => throw new InvalidOperationException($"Unknown API member '{name}'.")
            };
        }
    }

    internal void WriteMember(string name, object? value, SourceSpan span)
    {
        if (value is not string text)
            throw new BasicException(span, "API configuration values must be Strings.");
        lock (gate)
        {
            switch (name.ToUpperInvariant())
            {
                case "ENDPOINT": endpoint = CheckEndpoint(text, span); break;
                case "AUTHTYPE": authType = CheckAuthType(text, span); break;
                case "AUTHTOKEN":
                    CheckCredential(text, span);
                    authToken = text;
                    break;
                case "AUTHUSER":
                    CheckCredential(text, span);
                    authUser = text;
                    break;
                case "AUTHHEADER":
                    HttpLibrary.ValidateHeader(text, "", "API.AuthHeader", span);
                    if (text.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
                        throw new BasicException(span, "API.AuthHeader cannot name a content header.");
                    authHeader = text;
                    break;
                default: throw new InvalidOperationException($"Unknown API member '{name}'.");
            }
        }
    }

    internal void SetHeader(string name, string value, SourceSpan span)
    {
        HttpLibrary.ValidateHeader(name, value, "API.SetHeader", span);
        lock (gate) headers[name] = value;
    }

    internal BasicHttpResponse Request(string method, string path, string? body, string? contentType,
        SourceSpan span, CancellationToken cancellationToken, long? responseLimit = null)
    {
        if (body is null && contentType is not null)
            throw new BasicException(span, "API.Call requires a request body when Content-Type is supplied.");
        var (uri, requestHeaders) = Prepare(path, span);
        return HttpLibrary.Send("API.Call", method, uri, body, contentType, requestHeaders, span, cancellationToken, responseLimit);
    }

    internal HttpResponseMessage OpenEventStream(string path, string body, long responseLimit, SourceSpan span,
        CancellationToken cancellationToken)
    {
        var (uri, requestHeaders) = Prepare(path, span);
        return HttpLibrary.OpenEventStream("Inference.Stream", uri, body, requestHeaders, responseLimit, span, cancellationToken);
    }

    internal object? CallMethod(string name, object?[] arguments, SourceSpan span, CancellationToken cancellationToken)
    {
        switch (name.ToUpperInvariant())
        {
            case "SETHEADER": SetHeader((string)arguments[0]!, (string)arguments[1]!, span); return null;
            case "REMOVEHEADER":
                lock (gate) headers.Remove((string)arguments[0]!);
                return null;
            case "CLEARHEADERS":
                lock (gate) headers.Clear();
                return null;
            case "CALL":
            case "REQUEST":
                return Request((string)arguments[0]!, (string)arguments[1]!, arguments.Length > 2 ? (string?)arguments[2] : null,
                    arguments.Length > 3 ? (string?)arguments[3] : null, span, cancellationToken);
            case "GET":
            case "DELETE":
                return Request(name.ToUpperInvariant(), (string)arguments[0]!, null, null, span, cancellationToken);
            case "POST":
            case "PUT":
            case "PATCH":
                return Request(name.ToUpperInvariant(), (string)arguments[0]!, (string?)arguments[1],
                    arguments.Length > 2 ? (string?)arguments[2] : null, span, cancellationToken);
            case "DISCOVER":
                return Discover(arguments.Length == 0 ? "openapi.json" : (string)arguments[0]!, span, cancellationToken);
            case "CONNECTMCP":
                var (uri, requestHeaders) = Prepare(arguments.Length == 0 ? "" : (string)arguments[0]!, span);
                return new BasicMcpServer(uri.AbsoluteUri, requestHeaders, span);
            default: throw new InvalidOperationException($"Unknown API method '{name}'.");
        }
    }

    private JsonValue Discover(string path, SourceSpan span, CancellationToken cancellationToken)
    {
        var response = Request("GET", path, null, null, span, cancellationToken);
        if (!response.IsSuccess)
            throw new BasicException(span, $"API.Discover failed: HTTP {response.StatusCode}.");
        try
        {
            var document = JsonValue.Parse(Encoding.UTF8.GetBytes(response.Body));
            if (document.Element.ValueKind != JsonValueKind.Object ||
                (!document.Element.TryGetProperty("openapi", out var version) && !document.Element.TryGetProperty("swagger", out version)) ||
                version.ValueKind != JsonValueKind.String ||
                !document.Element.TryGetProperty("paths", out var paths) || paths.ValueKind != JsonValueKind.Object)
                throw new BasicException(span, "API.Discover requires an OpenAPI or Swagger JSON document with a paths object.");
            return document;
        }
        catch (JsonException)
        {
            throw new BasicException(span, "API.Discover received invalid JSON.");
        }
    }

    private (Uri Uri, Dictionary<string, string> Headers) Prepare(string path, SourceSpan span)
    {
        lock (gate)
        {
            if (endpoint is null) throw new BasicException(span, "Set API.Endpoint before making a request.");
            var uri = Resolve(endpoint, path, span);
            var requestHeaders = new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase);
            if (authType != "None")
            {
                if (authToken is null || authType != "Basic" && string.IsNullOrWhiteSpace(authToken))
                    throw new BasicException(span, "Set API.AuthToken before using the configured authentication type.");
                string name = authType == "ApiKey" ? authHeader : "Authorization";
                if (authType == "Basic" && authUser is null)
                    throw new BasicException(span, "Set API.AuthUser before using Basic authentication.");
                string value = authType switch
                {
                    "Bearer" => HttpLibrary.BearerAuth(authToken, span),
                    "Basic" => HttpLibrary.BasicAuth(authUser!, authToken, span),
                    "ApiKey" => authToken,
                    _ => throw new InvalidOperationException("Unrecognised API authentication type.")
                };
                HttpLibrary.ValidateHeader(name, value, "API.Call", span);
                if (!requestHeaders.TryAdd(name, value))
                    throw new BasicException(span, "API authentication conflicts with a configured header.");
            }
            return (uri, requestHeaders);
        }
    }

    private static Uri CheckEndpoint(string text, SourceSpan span)
    {
        if (text.Any(char.IsControl) || text.Contains('\\') || !Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host) ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.Query.Length != 0)
            throw new BasicException(span, "API.Endpoint requires an absolute HTTP or HTTPS URL without credentials, a query or a fragment.");
        return uri;
    }

    private static Uri Resolve(Uri endpoint, string path, SourceSpan span)
    {
        if (path.Any(char.IsControl) || path.Contains('\\') || path.Contains('#'))
            throw new BasicException(span, "API request path contains invalid characters.");
        if (path.Length == 0) return endpoint;
        // Treat the configured endpoint path as a directory for relative calls.
        // Rooted paths and absolute URLs still have to retain the origin.
        Uri baseUri = endpoint.AbsolutePath.EndsWith('/') ? endpoint : new Uri(endpoint.AbsoluteUri + "/");
        if (!Uri.TryCreate(baseUri, path, out var target) || target.Scheme != endpoint.Scheme ||
            !target.IdnHost.Equals(endpoint.IdnHost, StringComparison.OrdinalIgnoreCase) || target.Port != endpoint.Port ||
            target.UserInfo.Length != 0 || target.Fragment.Length != 0)
            throw new BasicException(span, "API request path must remain within the configured endpoint origin.");
        return target;
    }

    private static string CheckAuthType(string text, SourceSpan span) => text.ToUpperInvariant() switch
    {
        "NONE" => "None",
        "BEARER" => "Bearer",
        "BASIC" => "Basic",
        "APIKEY" => "ApiKey",
        _ => throw new BasicException(span, "API.AuthType must be None, Bearer, Basic or ApiKey.")
    };

    private static void CheckCredential(string text, SourceSpan span)
    {
        if (text.Any(char.IsControl))
            throw new BasicException(span, "API credentials cannot contain control characters.");
    }
}
