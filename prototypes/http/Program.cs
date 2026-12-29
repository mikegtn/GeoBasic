using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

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
GreetingAuthentication? authentication;
try
{
    authentication = GreetingAuthentication.FromEnvironment();
}
catch (ArgumentException error)
{
    Console.Error.WriteLine(error.Message);
    return 2;
}

var builder = WebApplication.CreateSlimBuilder();
// This prototype owns its listeners. Ambient Kestrel configuration can add endpoints to Listen().
builder.Configuration.Sources.Clear();
builder.Logging.ClearProviders();
authentication?.AddServices(builder.Services);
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

const string GreetingPath = "/v1/greeting";
if (authentication is null)
    app.MapPost(GreetingPath, context => Fail(context, 503, "Greeting authentication is not configured."));
else
{
    app.UseAuthentication();
    app.UseAuthorization();
    app.MapPost(GreetingPath, HandleGreeting).RequireAuthorization(GreetingAuthentication.Policy);
}

// Reserve the path for this endpoint, including methods that the BASIC handler does not implement.
app.Map(GreetingPath, context =>
{
    context.Response.Headers.Allow = "POST";
    return Fail(context, 405, "Use POST for this endpoint.");
}).WithOrder(1);
app.MapFallback("/{**path}", context => Dispatch(context));

await app.StartAsync();
Console.WriteLine($"Listening on {app.Urls.Single()}");
await app.WaitForShutdownAsync();
return 0;

Task HandleGreeting(HttpContext context)
{
    if (!context.Request.HasJsonContentType())
        return Fail(context, 415, "Send the request body as JSON.");

    return Dispatch(context, GreetingAuthentication.IdentityFor(context.User));
}

async Task Dispatch(HttpContext context, RequestIdentity? identity = null)
{
    if (!await slots.WaitAsync(0, context.RequestAborted))
    {
        await Fail(context, 503, "The handler is busy.");
        return;
    }
    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
    deadline.CancelAfter(timeLimit);
    try
    {
        if (context.Request.ContentLength > MaximumBody)
        {
            await Fail(context, 413, "The request body is too large.");
            return;
        }

        using var input = new StreamReader(context.Request.Body, new UTF8Encoding(false, true),
            detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var envelope = JsonSerializer.Serialize(new RequestEnvelope(
            context.Request.Method,
            identity is null ? context.Request.Path.Value : GreetingPath,
            context.Request.QueryString.Value,
            context.Request.ContentType ?? "",
            await input.ReadToEndAsync(deadline.Token),
            identity), JsonSerializerOptions.Web);
        var (status, body) = await RunHandler(envelope, deadline.Token);
        context.Response.StatusCode = status;
        if (status is not (204 or 304) && !HttpMethods.IsHead(context.Request.Method))
            await context.Response.WriteAsJsonAsync(body, cancellationToken: deadline.Token);
    }
    catch (BadHttpRequestException error)
    {
        await Fail(context, error.StatusCode, "The HTTP request could not be read.");
    }
    catch (DecoderFallbackException)
    {
        await Fail(context, 400, "The request body must be UTF-8.");
    }
    catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
    {
        // The peer has gone away.
    }
    catch (OperationCanceledException)
    {
        await Fail(context, 504, "The request exceeded its time limit.");
    }
    catch (Exception error) when (error is IOException or JsonException or InvalidOperationException or
                                  System.ComponentModel.Win32Exception)
    {
        await Fail(context, 502, "The GeoBasic handler did not produce a valid response.");
    }
    finally
    {
        slots.Release();
    }
}

async Task<(int Status, JsonElement Body)> RunHandler(string envelope, CancellationToken cancellation)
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
