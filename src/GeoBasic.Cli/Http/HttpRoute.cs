using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace GeoBasic.Cli;

// Pin the literal path, OAuth scope and permission to serve HTML at startup.
// Handler references and application dispatch stay in the GeoBasic program.
internal sealed record HttpRoute(string Method, string Path, string Scope, bool Page = false)
{
    public static HttpRoute[] Read(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("routes", out var list) ||
            list.Deserialize<HttpRoute[]>(JsonSerializerOptions.Web) is not { } routes)
            throw new InvalidOperationException("Expected an array of HTTP routes.");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var route in routes)
        {
            if (route is null || string.IsNullOrEmpty(route.Method) || !route.Method.All(char.IsAsciiLetterUpper) ||
                string.IsNullOrEmpty(route.Path) || !route.Path.StartsWith('/') ||
                (route.Path != "/" && route.Path.Split('/').Skip(1).Any(segment => segment is "" or "." or "..")) ||
                route.Path.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('/' or '_' or '-' or '.' or '~')) ||
                route.Scope is null || route.Scope.Any(c => c is < '!' or > '~' or '"' or '\\'))
                throw new InvalidOperationException("Invalid HTTP method, literal route path or OAuth scope.");

            if (route.Page && route.Method != "GET")
                throw new InvalidOperationException("A page must use GET.");

            if (new PathString(route.Path).StartsWithSegments("/mcp") ||
                route.Path.Equals(HttpAuthentication.MetadataPath, StringComparison.OrdinalIgnoreCase) ||
                !seen.Add($"{route.Method} {route.Path}"))
                throw new InvalidOperationException($"Reserved or duplicate HTTP route {route.Method} {route.Path}.");
        }
        if (routes.Any(route => route.Page) &&
            routes.Any(route => route.Path.Equals(PageUpdates.Path, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Reserved page resource {PageUpdates.Path}.");
        return routes;
    }

    public static HttpRoute For(HttpContext context) =>
        context.GetEndpoint()!.Metadata.GetRequiredMetadata<HttpRoute>();
}
