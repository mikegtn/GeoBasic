using GeoBasic.Core;

internal static class ApiTransportTests
{
    public static void Run()
    {
        using var server = new HttpTests.LoopbackServer();
        var api = new BasicApi(server.Url + "/v1", default);
        Require((string)api.ReadMember("Endpoint", default) == server.Url + "/v1", "Endpoint configuration.");
        Require((string)api.ReadMember("AuthType", default) == "None", "Default authentication.");
        api.WriteMember("AuthType", "Basic", default);
        api.WriteMember("AuthUser", "café", default);
        api.WriteMember("AuthToken", "s:ecret", default);
        api.SetHeader("X-Client", "geobasic", default);
        Require(Call("GET", "/basic").Body == "basic ok", "Basic authentication and rooted URL.");

        api.WriteMember("AuthType", "Bearer", default);
        api.WriteMember("AuthToken", "test.token-42", default);
        Require(Call("DELETE", server.Url + "/bearer").Body == "bearer ok", "Bearer authentication and same-origin absolute URL.");
        var discovery = (JsonValue)api.CallMethod("Discover", [], default, default)!;
        Require(discovery.Get("paths", default).Get("/stations", default).Get("get", default)
            .Get("summary", default).GetString(default) == "List stations", "OpenAPI discovery.");
        Error(() => api.CallMethod("Discover", ["invalid-discovery"], default, default), "document");
        Error(() => api.CallMethod("Discover", ["invalid-json"], default, default), "invalid JSON");
        Require(Call("GET", "/redirect").StatusCode == 302, "Redirects are returned to the caller.");
        Error(() => Call("GET", "https://elsewhere.invalid/credential"), "origin");
        Error(() => Call("GET", "//elsewhere.invalid/"), "origin");
        Error(() => Call("GET", "//user:pass@" + new Uri(server.Url).Authority + "/"), "origin");
        Error(() => Call("GET", "/back\\slash"), "invalid characters");
        Error(() => api.ReadMember("AuthToken", default), "write-only");
        Error(() => { api.WriteMember("AuthType", "secret-invalid", default); return null; }, "AuthType");
        Error(() => { api.WriteMember("Endpoint", "https://user:secret@elsewhere.invalid", default); return null; }, "Endpoint");
        Error(() => { api.WriteMember("AuthToken", "secret\r\nInjected: header", default); return null; }, "credentials");
        Error(() => { api.SetHeader("Host", "secret", default); return null; }, "override");
        api.SetHeader("authorization", "custom", default);
        Error(() => Call("GET", "/never"), "conflicts");
        api.CallMethod("RemoveHeader", ["Authorization"], default, default);

        api.WriteMember("AuthType", "ApiKey", default);
        api.WriteMember("AuthHeader", "X-Api-Key", default);
        api.WriteMember("AuthToken", "local api key", default);
        Require(Call("GET", "key?station=BRI").Body == "key ok", "API key authentication and relative URL.");
        api.WriteMember("AuthType", "None", default);
        var updated = Call("PATCH", "/request-body", "payload", "text/plain");
        Require(updated.StatusCode == 201 && updated.Body == "written", "HTTP method and status handling.");
        var failed = Call("GET", "/metadata");
        Require(!failed.IsSuccess && failed.StatusCode == 401 && failed.HeaderValues("x-trace", default).Length == 2,
            "Non-successful response and repeated headers.");
        api.CallMethod("ClearHeaders", [], default, default);
        Require(Call("GET", "/get?value=42").Body == "café", "Header removal and UTF-8 response.");
        Error(() => api.Request("GET", "/get?value=42", null, null, default, default, responseLimit: 1), "size limit");
        Error(() => new BasicApi(null, default).Request("GET", "", null, null, default, default), "Set API.Endpoint");
        server.VerifyRequests(11);
        McpTests.ApiBridge();

        BasicHttpResponse Call(string method, string path, string? body = null, string? contentType = null) =>
            api.Request(method, path, body, contentType, default, default);
    }

    private static void Error(Func<object?> action, string expected)
    {
        try { action(); }
        catch (BasicException error)
        {
            Require(error.Message.Contains(expected, StringComparison.OrdinalIgnoreCase) &&
                !error.Message.Contains("secret", StringComparison.Ordinal), "Sanitised error: " + error.Message);
            return;
        }
        throw new InvalidOperationException("Expected API error: " + expected);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
