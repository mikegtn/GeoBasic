using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Features;

const int MaximumBody = 64 * 1024;
const int MaximumOutput = 256 * 1024;
var timeLimit = TimeSpan.FromSeconds(10);

if (args.Length is < 2 or > 3 ||
    (args.Length == 3 && (!int.TryParse(args[2], out int requestedPort) || requestedPort is < 0 or > 65535)))
{
    Console.Error.WriteLine("Usage: GeoBasic.HttpPrototype <geobasic executable or DLL> <handler.bas or handler.blc> [port]");
    return 2;
}

var runtime = Path.GetFullPath(args[0]);
var program = Path.GetFullPath(args[1]);
if (!File.Exists(runtime) || !File.Exists(program) ||
    Path.GetExtension(runtime).ToUpperInvariant() is ".BAT" or ".CMD" ||
    Path.GetExtension(program).ToUpperInvariant() is not (".BAS" or ".BLC"))
{
    Console.Error.WriteLine("Supply local paths to a GeoBasic runtime and a BASIC or bytecode program.");
    return 2;
}

int port = args.Length == 3 ? int.Parse(args[2]) : 0;
HttpAuthentication? authentication;
try
{
    authentication = HttpAuthentication.FromEnvironment();
}
catch (ArgumentException error)
{
    Console.Error.WriteLine(error.Message);
    return 2;
}

// Ask the trusted program for its policies before accepting any network traffic.
HttpRoute[] routes;
try
{
    using var deadline = new CancellationTokenSource(timeLimit);
    var (status, body) = await RunHandler(new RequestEnvelope("routes/list", "", "", "application/json", "{}", null), deadline.Token);
    if (status != 200)
        throw new InvalidOperationException("The program must respond to routes/list.");
    routes = HttpRoute.Read(body);
}
catch (Exception error) when (error is IOException or JsonException or InvalidOperationException or
                              OperationCanceledException or System.ComponentModel.Win32Exception)
{
    Console.Error.WriteLine($"Cannot load GeoBasic routes. {error.Message}");
    return 2;
}

var builder = WebApplication.CreateSlimBuilder();
// This prototype owns its listeners. Ambient Kestrel configuration can add endpoints to Listen().
builder.Configuration.Sources.Clear();
builder.Logging.ClearProviders();
if (authentication is not null)
{
    authentication.AddServices(builder.Services);
    builder.Services.AddGeoBasicMcp(RunHandler, timeLimit);
}
builder.WebHost.ConfigureKestrel(options =>
{
    options.Listen(IPAddress.Loopback, port);
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = MaximumBody;
    options.Limits.MaxConcurrentConnections = 16;
    options.Limits.RequestHeadersTimeout = timeLimit;
    options.Limits.KeepAliveTimeout = timeLimit;
});

await using var app = builder.Build();
using var slots = new SemaphoreSlim(4);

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

app.Use(LimitRequests);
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

static Task MethodNotAllowed(HttpContext context, string[] allowed)
{
    context.Response.Headers.Allow = string.Join(", ", allowed);
    return Fail(context, 405, $"Use {string.Join(" or ", allowed)} for this endpoint.");
}

async Task LimitRequests(HttpContext context, RequestDelegate next)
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
    deadline.CancelAfter(timeLimit);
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
            deadline.CancelAfter(timeLimit + TimeSpan.FromSeconds(2));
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

async Task Dispatch(HttpContext context)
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
        identity);
    var (status, body) = await RunHandler(envelope, context.RequestAborted);
    context.Response.StatusCode = status;
    if (status is not (204 or 304) && !HttpMethods.IsHead(context.Request.Method))
        await context.Response.WriteAsJsonAsync(body, cancellationToken: context.RequestAborted);
}

async Task<(int Status, JsonElement Body)> RunHandler(RequestEnvelope request, CancellationToken cancellation)
{
    bool useDotnet = Path.GetExtension(runtime).Equals(".dll", StringComparison.OrdinalIgnoreCase);
    string host = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
    string command = useDotnet
        ? Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", host))
        : runtime;

    var start = new ProcessStartInfo(command)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        WorkingDirectory = Path.GetDirectoryName(program)!,
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardInputEncoding = new UTF8Encoding(false),
        StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8
    };
    if (useDotnet)
        start.ArgumentList.Add(runtime);
    start.ArgumentList.Add("run");
    start.ArgumentList.Add(program);

    using var process = new Process { StartInfo = start };
    cancellation.ThrowIfCancellationRequested();
    if (!process.Start())
        throw new InvalidOperationException("The handler could not start.");

    async Task SendRequest()
    {
        using var stream = process.StandardInput.BaseStream;
        var envelope = JsonSerializer.Serialize(request, JsonSerializerOptions.Web);
        await stream.WriteAsync(Encoding.UTF8.GetBytes(envelope + "\n"), cancellation);
    }

    var output = ReadBounded(process.StandardOutput, cancellation);
    var errors = ReadBounded(process.StandardError, cancellation);
    List<Task> pending = [output, errors, SendRequest(), process.WaitForExitAsync(cancellation)];
    try
    {
        // If a reader reaches its limit, the child may be blocked on that pipe. Observe the
        // failure immediately so cleanup can stop the child without waiting for the deadline.
        while (pending.Count > 0)
        {
            var completed = await Task.WhenAny(pending).WaitAsync(cancellation);
            pending.Remove(completed);
            await completed;
        }
        if (process.ExitCode != 0)
            throw new InvalidOperationException("The handler returned a failure exit code.");

        using var json = JsonDocument.Parse(await output);
        if (json.RootElement.ValueKind != JsonValueKind.Object ||
            !json.RootElement.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.Number ||
            !status.TryGetInt32(out int statusCode) || statusCode is < 200 or > 599 ||
            !json.RootElement.TryGetProperty("body", out var body))
            throw new InvalidOperationException("The handler response requires status and body members.");
        return (statusCode, body.Clone());

    }
    finally
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // The process can exit between checking and signalling it.
        }
        _ = Task.WhenAll(pending).ContinueWith(task => _ = task.Exception,
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}

async Task<string> ReadBounded(StreamReader reader, CancellationToken cancellation)
{
    var text = new StringBuilder();
    var buffer = new char[4096];
    int read;
    while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellation)) != 0)
    {
        if (text.Length + read > MaximumOutput)
            throw new IOException("Handler output exceeded its limit.");
        text.Append(buffer, 0, read);
    }
    return text.ToString();
}

static Task Fail(HttpContext context, int status, string message)
{
    if (context.Response.HasStarted || context.RequestAborted.IsCancellationRequested)
        return Task.CompletedTask;
    context.Response.StatusCode = status;
    return context.Response.WriteAsJsonAsync(new { error = message }, cancellationToken: context.RequestAborted);
}

internal sealed record RequestEnvelope(string Method, string? Path, string? Query, string ContentType, string Body,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RequestIdentity? Identity);
