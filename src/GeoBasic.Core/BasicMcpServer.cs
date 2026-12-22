using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace GeoBasic.Core;

internal sealed record BasicMcpTool(string Name, string Description, JsonValue InputSchema);
internal sealed record BasicMcpPrompt(string Name, string Description, JsonValue Arguments);
internal sealed record BasicMcpResource(string Name, string Description, string Uri, string MimeType);

/// <summary>A reference to a lazily connected remote MCP server.</summary>
internal sealed class BasicMcpServer : IDisposable
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DisposalTimeout = TimeSpan.FromSeconds(5);
    private readonly Uri endpoint;
    private readonly Dictionary<string, string> headers;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly CancellationTokenSource closing = new();
    private McpClient? client;
    private HttpClient? httpClient;
    private int closed;

    public BasicMcpServer(string url, IReadOnlyDictionary<string, string>? customHeaders, SourceSpan span)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("http" or "https") ||
            string.IsNullOrEmpty(parsed.Host) || parsed.UserInfo.Length != 0 || parsed.Fragment.Length != 0)
            throw new BasicException(span, "MCPServer requires an absolute HTTP or HTTPS URL without credentials or a fragment.");
        endpoint = parsed;
        headers = CheckHeaders(customHeaders, span);
    }

    public string Url => endpoint.AbsoluteUri;
    public bool IsClosed => Volatile.Read(ref closed) != 0;

    public string ServerName(SourceSpan span, CancellationToken cancellation) =>
        WithClient("server discovery", span, cancellation, (connected, _) => ValueTask.FromResult(connected.ServerInfo?.Name ?? ""));

    public BasicMcpTool[] ListTools(SourceSpan span, CancellationToken cancellation) =>
        WithClient("tool discovery", span, cancellation, async (connected, token) =>
        {
            if (connected.ServerCapabilities.Tools is null)
                return [];
            var tools = await connected.ListToolsAsync(cancellationToken: token).ConfigureAwait(false);
            return tools.Select(tool => new BasicMcpTool(tool.Name, tool.Description ?? "", JsonValue.FromElement(tool.JsonSchema))).ToArray();
        });

    public BasicMcpPrompt[] ListPrompts(SourceSpan span, CancellationToken cancellation) =>
        WithClient("prompt discovery", span, cancellation, async (connected, token) =>
        {
            if (connected.ServerCapabilities.Prompts is null)
                return [];
            var prompts = await connected.ListPromptsAsync(cancellationToken: token).ConfigureAwait(false);
            return prompts.Select(prompt => new BasicMcpPrompt(prompt.Name, prompt.Description ?? "",
                ToJson(prompt.ProtocolPrompt.Arguments ?? []))).ToArray();
        });

    public BasicMcpResource[] ListResources(SourceSpan span, CancellationToken cancellation) =>
        WithClient("resource discovery", span, cancellation, async (connected, token) =>
        {
            if (connected.ServerCapabilities.Resources is null)
                return [];
            var resources = await connected.ListResourcesAsync(cancellationToken: token).ConfigureAwait(false);
            return resources.Select(resource => new BasicMcpResource(resource.Name, resource.Description ?? "",
                resource.Uri, resource.MimeType ?? "")).ToArray();
        });

    public JsonValue Call(string name, JsonValue? arguments, SourceSpan span, CancellationToken cancellation) =>
        WithClient("tool call", span, cancellation, async (connected, token) =>
            ToJson(await connected.CallToolAsync(CheckName(name, span), ReadNamedArguments(arguments, span), cancellationToken: token)
                .ConfigureAwait(false)));

    public string CallText(string name, JsonValue? arguments, SourceSpan span, CancellationToken cancellation) =>
        WithClient("tool call", span, cancellation, async (connected, token) =>
            ResultText(await connected.CallToolAsync(CheckName(name, span), ReadNamedArguments(arguments, span), cancellationToken: token)
                .ConfigureAwait(false), span));

    /// <summary>Resolve a BASIC method name using the advertised tool schemas.</summary>
    public string InvokeNamed(string name, JsonValue[] arguments, bool namedArguments, SourceSpan span, CancellationToken cancellation) =>
        WithClient("named tool call", span, cancellation, async (connected, token) =>
        {
            if (connected.ServerCapabilities.Tools is null)
                throw new BasicException(span, "The MCP server does not advertise tools.");
            var candidates = (await connected.ListToolsAsync(cancellationToken: token).ConfigureAwait(false))
                .Where(tool => tool.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (candidates.Length == 0)
                throw new BasicException(span, $"The MCP server does not advertise a tool named '{name}'.");
            if (candidates.Length > 1)
                throw new BasicException(span, $"Multiple MCP tools match '{name}' case-insensitively. Call requires an exact tool name.");
            var tool = candidates[0];
            var named = BindArguments(tool.JsonSchema, arguments, namedArguments, span);
            return ResultText(await connected.CallToolAsync(tool.Name, named, cancellationToken: token).ConfigureAwait(false), span);
        });

    public JsonValue GetPrompt(string name, JsonValue? arguments, SourceSpan span, CancellationToken cancellation) =>
        WithClient("prompt retrieval", span, cancellation, async (connected, token) =>
            ToJson(await connected.GetPromptAsync(CheckName(name, span), ReadNamedArguments(arguments, span), cancellationToken: token)
                .ConfigureAwait(false)));

    public JsonValue ReadResource(string uri, SourceSpan span, CancellationToken cancellation) =>
        WithClient("resource retrieval", span, cancellation, async (connected, token) =>
            ToJson(await connected.ReadResourceAsync(CheckName(uri, span), cancellationToken: token).ConfigureAwait(false)));

    private T WithClient<T>(string operation, SourceSpan span, CancellationToken cancellation,
        Func<McpClient, CancellationToken, ValueTask<T>> action)
    {
        if (IsClosed)
            throw new BasicException(span, "The MCP server connection is closed.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation, closing.Token);
        deadline.CancelAfter(RequestTimeout);
        bool entered = false;
        try
        {
            gate.Wait(deadline.Token);
            entered = true;
            if (IsClosed)
                throw new BasicException(span, "The MCP server connection is closed.");
            return action(Connect(deadline.Token), deadline.Token).AsTask().GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            cancellation.ThrowIfCancellationRequested();
            if (IsClosed)
                throw new BasicException(span, "The MCP server connection is closed.");
            throw new BasicException(span, $"MCP {operation} timed out.");
        }
        catch (Exception error) when (error is McpException or HttpRequestException or IOException or TimeoutException or
            InvalidOperationException or ArgumentException or JsonException or NotSupportedException)
        {
            cancellation.ThrowIfCancellationRequested();
            if (IsClosed)
                throw new BasicException(span, "The MCP server connection is closed.");
            if (deadline.IsCancellationRequested || error is TimeoutException)
                throw new BasicException(span, $"MCP {operation} timed out.");
            if (error is McpProtocolException protocol)
                throw new BasicException(span, $"MCP {operation} failed with protocol error {(int)protocol.ErrorCode}.");
            if (error is HttpRequestException { StatusCode: { } status })
                throw new BasicException(span, $"MCP {operation} failed with HTTP status {(int)status}.");
            // Host error messages may contain server-provided text or request credentials.
            throw new BasicException(span, $"MCP {operation} failed to send the request or read the response.");
        }
        finally
        {
            if (entered)
                gate.Release();
        }
    }

    private McpClient Connect(CancellationToken cancellation)
    {
        if (client is not null)
            return client;

        var http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        }) { Timeout = RequestTimeout };
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = endpoint,
            Name = "GeoBasic MCP",
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = headers,
            ConnectionTimeout = RequestTimeout,
            // GeoBasic makes client-driven requests and has no unsolicited server-message handlers.
            EnableStandaloneGetStream = false
        }, http, ownsHttpClient: true);
        try
        {
            client = McpClient.CreateAsync(transport, new McpClientOptions
            {
                ClientInfo = new Implementation { Name = "GeoBasic", Version = typeof(BasicMcpServer).Assembly.GetName().Version?.ToString(3) ?? "0.0.0" },
                InitializationTimeout = RequestTimeout
            }, cancellationToken: cancellation).GetAwaiter().GetResult();
            httpClient = http;
            return client;
        }
        catch
        {
            try { transport.DisposeAsync().AsTask().WaitAsync(DisposalTimeout).GetAwaiter().GetResult(); }
            catch (Exception) { http.Dispose(); }
            throw;
        }
    }

    private static IReadOnlyDictionary<string, object?> ReadNamedArguments(JsonValue? arguments, SourceSpan span)
    {
        if (arguments is null)
            return new Dictionary<string, object?>();
        if (arguments.Element.ValueKind != JsonValueKind.Object)
            throw new BasicException(span, "MCP named arguments must be a JSON object.");
        return arguments.Element.EnumerateObject().ToDictionary(property => property.Name,
            property => (object?)property.Value.Clone(), StringComparer.Ordinal);
    }

    private static IReadOnlyDictionary<string, object?> BindArguments(JsonElement schema, JsonValue[] arguments, bool namedArguments, SourceSpan span)
    {
        IReadOnlyDictionary<string, object?> named;
        if (namedArguments)
            named = ReadNamedArguments(arguments[0], span);
        else
        {
            var properties = schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("properties", out var declared) &&
                declared.ValueKind == JsonValueKind.Object ? declared.EnumerateObject().Select(property => property.Name).ToArray() : [];
            if (arguments.Length > properties.Length)
                throw new BasicException(span, $"MCP tool accepts at most {properties.Length} positional arguments from its schema. Supply a JSON object for named arguments.");
            var positional = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (int index = 0; index < arguments.Length; index++)
                positional.Add(properties[index], arguments[index].Element.Clone());
            named = positional;
        }
        if (schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.Array)
            foreach (var property in required.EnumerateArray())
                if (property.ValueKind == JsonValueKind.String && !named.ContainsKey(property.GetString()!))
                    throw new BasicException(span, $"MCP tool requires argument '{property.GetString()}'.");
        return named;
    }

    private static string ResultText(CallToolResult result, SourceSpan span)
    {
        if (result.IsError == true)
            throw new BasicException(span, "MCP tool returned an error result. Use Call to inspect the full result.");
        if (result.StructuredContent is { } structured)
            return structured.GetRawText();
        if (result.Content.Count > 0 && result.Content.All(content => content is TextContentBlock))
            return string.Join('\n', result.Content.Cast<TextContentBlock>().Select(text => text.Text));
        return ToJson(result).ToJson();
    }

    private static JsonValue ToJson<T>(T value) => JsonValue.FromElement(JsonSerializer.SerializeToElement(value, McpJsonUtilities.DefaultOptions));

    private static string CheckName(string name, SourceSpan span)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
            throw new BasicException(span, "MCP requests require a nonempty name or URI without control characters.");
        return name;
    }

    private static Dictionary<string, string> CheckHeaders(IReadOnlyDictionary<string, string>? customHeaders, SourceSpan span)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (customHeaders is null)
            return result;
        foreach (var (name, value) in customHeaders)
        {
            if (name.Length == 0 || !name.All(character => char.IsAsciiLetterOrDigit(character) || "!#$%&'*+-.^_`|~".Contains(character)) ||
                value.Any(character => character != '\t' && char.IsControl(character)))
                throw new BasicException(span, "MCPServer received an invalid HTTP header name or value.");
            if (name.StartsWith("Mcp-", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Accept", StringComparison.OrdinalIgnoreCase) || name.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
                new[] { "Transfer-Encoding", "Connection", "Proxy-Connection", "Keep-Alive", "Trailer", "TE", "Upgrade" }.Contains(name, StringComparer.OrdinalIgnoreCase))
                throw new BasicException(span, "MCPServer cannot override a protocol, framing or connection header.");
            if (!result.TryAdd(name, value))
                throw new BasicException(span, "MCPServer received duplicate HTTP header names.");
        }
        return result;
    }

    public void Close(SourceSpan span, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref closed, 1) != 0)
            return;
        closing.Cancel();
        if (!gate.Wait(DisposalTimeout))
        {
            // Stop transport I/O even if the worker has not yet released its gate.
            httpClient?.Dispose();
            _ = Task.Run(async () =>
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try { DisposeConnectedClient(); }
                finally { gate.Release(); }
            });
            return;
        }
        try { DisposeConnectedClient(); }
        finally { gate.Release(); }
    }

    private void DisposeConnectedClient()
    {
        try { client?.DisposeAsync().AsTask().WaitAsync(DisposalTimeout).GetAwaiter().GetResult(); }
        catch (Exception) { /* Always close the underlying HTTP client. */ }
        finally
        {
            httpClient?.Dispose();
            httpClient = null;
            client = null;
            headers.Clear();
        }
    }
}
