using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GeoBasic.Cli;

internal sealed class ServeCommand(HttpWorkerPool handler, HttpAuthentication? authentication)
{
    private const int MaximumBody = 64 * 1024;
    private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(10);

    internal static async Task<int> ExecuteAsync(string[] args, string commandName)
    {
        string usage = $"Usage: {commandName} serve <file.bas|file.blc> [--port PORT]";
        if (args is ["--help" or "-h"])
        {
            Console.WriteLine(usage);
            Console.WriteLine("Listen on 127.0.0.1. Omit the port or use 0 for a free port. Press Ctrl+C to stop.");
            Console.WriteLine("Set GEOBASIC_HTTP_AUTHORITY and GEOBASIC_HTTP_AUDIENCE for protected routes and MCP.");
            Console.WriteLine("GEOBASIC_HTTP_RATE_LIMIT and GEOBASIC_HTTP_GLOBAL_RATE_LIMIT default to 120 per caller and 1200 per host.");
            Console.WriteLine("GEOBASIC_HTTP_RATE_WINDOW_SECONDS sets the window for both limits (default 60).");
            return 0;
        }

        int port = 0;
        if (args is not ([_] or [_, "--port", _]) ||
            (args.Length == 3 && (!int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port > 65535)))
            throw new ArgumentException(usage);

        var program = Path.GetFullPath(args[0]);
        if (Path.GetExtension(program).ToUpperInvariant() is not (".BAS" or ".BLC") || !File.Exists(program))
            throw new ArgumentException("Supply an existing .bas or .blc application.");

        using var workers = new HttpWorkerPool(program);
        var host = new ServeCommand(workers, HttpAuthentication.FromEnvironment());
        return await host.RunAsync(port);
    }

    private async Task<int> RunAsync(int port)
    {
        await using var limits = new HttpRateLimits();
        // Ask the trusted program for its policies before accepting any network traffic.
        HttpRoute[] routes;
        McpToolCatalog? tools;
        try
        {
            using var deadline = new CancellationTokenSource(TimeLimit);
            var request = new RequestEnvelope("routes/list", "", "", "application/json", "{}", null, IncludeTools: true);
            var (status, body) = await handler.InvokeAsync(request, deadline.Token);
            if (status != 200)
                throw new InvalidOperationException("The program must respond to routes/list.");
            routes = HttpRoute.Read(body);
            tools = body.TryGetProperty("tools", out var definitions)
                ? McpToolCatalog.Read(JsonSerializer.SerializeToElement(new { tools = definitions }), deadline.Token)
                : null;
        }
        catch (Exception error) when (error is GeoBasic.Core.BasicException or IOException or UnauthorizedAccessException or
                                      JsonException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            string message = error is GeoBasic.Core.BasicException ex
                ? $"{ex.Span.SourceName}:{ex.Span.Line}:{ex.Span.Column}: error: {ex.Message}"
                : error.Message;
            Console.Error.WriteLine($"Cannot load GeoBasic routes. {message}");
            return 2;
        }

        // The caller's working directory may belong to an unrelated ASP.NET project.
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        // Ignore ambient Kestrel configuration, which could add a second, non-loopback listener.
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        if (authentication is not null)
        {
            authentication.AddServices(builder.Services);
            builder.Services.AddGeoBasicMcp(handler.InvokeAsync, TimeLimit, tools);
        }
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, port);
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = MaximumBody;
            options.Limits.MaxConcurrentConnections = 16;
            options.Limits.RequestHeadersTimeout = TimeLimit;
            options.Limits.KeepAliveTimeout = TimeLimit;
        });

        await using var app = builder.Build();
        using var onStopping = app.Lifetime.ApplicationStopping.Register(handler.Stop);
        using var slots = new SemaphoreSlim(HttpWorkerPool.Capacity);

        app.Use(limits.CheckHost);
        app.UseRouting();
        if (authentication is null)
        {
            app.Map("/mcp", context => Fail(context, 503, "MCP authentication is not configured."));
            app.MapGet(HttpAuthentication.MetadataPath, context => Fail(context, 503, "MCP authentication is not configured."));
        }
        else
        {
            app.Use(async (context, next) =>
            {
                if (context.Request.Path.StartsWithSegments("/mcp") && !authentication.AcceptsOrigin(context))
                {
                    await Fail(context, 403, "The origin is not allowed.");
                    return;
                }
                await next(context);
            });
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapGet(HttpAuthentication.MetadataPath, authentication.Metadata);
            app.MapMcp("/mcp").RequireAuthorization(HttpAuthentication.McpPolicy);
            // The SDK's JSON endpoint drops out of routing for a missing or unsupported content type.
            app.Map("/mcp", context => HttpMethods.IsPost(context.Request.Method)
                ? Fail(context, 415, "Send an application/json request.")
                : MethodNotAllowed(context, ["POST"])).WithOrder(1).RequireAuthorization(HttpAuthentication.McpPolicy);
        }

        app.Use(limits.CheckCaller);
        app.Use((context, next) => LimitRequests(context, next, slots));
        if (routes.Any(route => route.Page))
        {
            app.MapGet(PageUpdates.Path, PageUpdates.ServeScript);
            app.Map(PageUpdates.Path, context => MethodNotAllowed(context, ["GET"])).WithOrder(1);
        }
        foreach (var path in routes.GroupBy(route => route.Path, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var route in path)
            {
                var endpoint = app.MapMethods(route.Path, [route.Method], Dispatch).WithMetadata(route);
                if (route.Scope.Length != 0 && authentication is not null)
                    endpoint.RequireAuthorization(HttpAuthentication.ApiPolicy);
            }
            var allowed = path.Select(route => route.Method).ToArray();
            app.Map(path.Key, context => MethodNotAllowed(context, allowed)).WithOrder(1);
        }

        await app.StartAsync();
        Console.WriteLine($"Listening on {app.Urls.Single()}");
        await app.WaitForShutdownAsync();
        return 0;
    }

    private static Task MethodNotAllowed(HttpContext context, string[] allowed)
    {
        context.Response.Headers.Allow = string.Join(", ", allowed);
        return Fail(context, 405, $"Use {string.Join(" or ", allowed)} for this endpoint.");
    }

    private static async Task LimitRequests(HttpContext context, RequestDelegate next, SemaphoreSlim slots)
    {
        if (context.GetEndpoint() is null)
        {
            await Fail(context, 404, "Route not found");
            return;
        }
        var disconnected = context.RequestAborted;
        if (!await slots.WaitAsync(0, disconnected))
        {
            await Fail(context, 503, "The handler is busy.");
            return;
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(disconnected);
        deadline.CancelAfter(TimeLimit);
        try
        {
            if (context.Request.ContentLength > MaximumBody)
            {
                await Fail(context, 413, "The request body is too large.");
                return;
            }

            if (context.Request.Path.StartsWithSegments("/mcp") && HttpMethods.IsPost(context.Request.Method))
            {
                // An MCP POST is one bounded JSON message. Slow uploads must not consume the time
                // the SDK needs to send an error on the response stream after a handler timeout.
                context.Request.EnableBuffering(bufferThreshold: MaximumBody);
                await context.Request.Body.CopyToAsync(Stream.Null, deadline.Token);
                context.Request.Body.Position = 0;
                deadline.CancelAfter(TimeLimit + TimeSpan.FromSeconds(2));
            }
            context.RequestAborted = deadline.Token;
            await next(context);
        }
        catch (BadHttpRequestException error)
        {
            await Fail(context, error.StatusCode, "The HTTP request could not be read.");
        }
        catch (DecoderFallbackException)
        {
            await Fail(context, 400, "The request body must be UTF-8.");
        }
        catch (OperationCanceledException) when (disconnected.IsCancellationRequested)
        {
            // The peer has gone away.
        }
        catch (OperationCanceledException)
        {
            context.RequestAborted = disconnected;
            await Fail(context, 504, "The request exceeded its time limit.");
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidOperationException or
                                      System.ComponentModel.Win32Exception)
        {
            await Fail(context, 502, "The GeoBasic handler did not produce a valid response.");
        }
        finally
        {
            context.RequestAborted = disconnected;
            slots.Release();
        }
    }

    private async Task Dispatch(HttpContext context)
    {
        var route = HttpRoute.For(context);
        RequestIdentity? identity = null;
        if (route.Scope.Length != 0)
        {
            if (authentication is null)
            {
                await Fail(context, 503, "HTTP authentication is not configured.");
                return;
            }
            identity = HttpAuthentication.IdentityFor(context.User);
        }
        if ((route.Method is "POST" or "PUT" or "PATCH" ||
             context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true) &&
            !context.Request.HasJsonContentType())
        {
            await Fail(context, 415, "Send the request body as JSON.");
            return;
        }
        using var input = new StreamReader(context.Request.Body, new UTF8Encoding(false, true),
            detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var envelope = new RequestEnvelope(
            route.Method,
            route.Path,
            context.Request.QueryString.Value,
            context.Request.ContentType ?? "",
            await input.ReadToEndAsync(context.RequestAborted),
            identity,
            QueryValues: route.Page ? DecodeQuery(context.Request.QueryString) : null);
        var reply = await handler.InvokeAsync(envelope, context.RequestAborted);
        context.Response.StatusCode = reply.Status;
        if (reply.Status is 204 or 304 || HttpMethods.IsHead(context.Request.Method))
            return;
        if (reply.Format != ReplyFormat.Json)
        {
            var markup = reply.Body.GetString()!;
            bool updates = reply.Format == ReplyFormat.HtmlWithUpdates;
            if (updates)
                markup = PageUpdates.IncludeScript(markup);
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.ContentSecurityPolicy =
                "default-src 'none'; style-src 'unsafe-inline'; img-src 'self' data:; form-action 'self'; base-uri 'none'; frame-ancestors 'none'"
                + (updates ? PageUpdates.Policy : "");
            await context.Response.WriteAsync(markup, context.RequestAborted);
            return;
        }
        await context.Response.WriteAsJsonAsync(reply.Body, cancellationToken: context.RequestAborted);
    }

    private static Dictionary<string, List<string>> DecodeQuery(QueryString query)
    {
        // Form names are case-sensitive. Keep repeated values in submission order.
        var values = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var pair in new QueryStringEnumerable(query.Value))
        {
            string key = pair.DecodeName().ToString();
            if (!values.TryGetValue(key, out var list))
                values.Add(key, list = []);
            list.Add(pair.DecodeValue().ToString());
        }
        return values;
    }

    private static Task Fail(HttpContext context, int status, string message)
    {
        if (context.Response.HasStarted || context.RequestAborted.IsCancellationRequested)
            return Task.CompletedTask;
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(new { error = message }, cancellationToken: context.RequestAborted);
    }
}
