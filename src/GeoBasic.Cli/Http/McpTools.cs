using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;

namespace GeoBasic.Cli;

internal static class McpTools
{
    public static void AddGeoBasicMcp(this IServiceCollection services,
        Func<RequestEnvelope, CancellationToken, Task<(int Status, JsonElement Body)>> runHandler, TimeSpan timeLimit,
        McpToolCatalog? registered)
    {
        services.AddMcpServer(options =>
        {
            options.ServerInfo = new Implementation { Name = "GeoBasic", Version = CommandVersion.Text };
        })
        .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
        .WithListToolsHandler(async (request, cancellation) => await WithDeadline(cancellation, async token =>
            (await Catalog(HttpAuthentication.IdentityFor(request.User!), token)).List()))
        .WithCallToolHandler(async (request, cancellation) => await WithDeadline(cancellation, async token =>
        {
            var identity = HttpAuthentication.IdentityFor(request.User!);
            var call = request.Params ?? throw new McpProtocolException("Missing tool call.", McpErrorCode.InvalidParams);
            var catalog = await Catalog(identity, token);
            var arguments = JsonSerializer.SerializeToElement(call.Arguments ?? new Dictionary<string, JsonElement>());
            if (catalog.ArgumentError(call.Name, arguments, token) is { } error)
                return ToolError($"Invalid tool arguments. {error}");
            string payload = JsonSerializer.Serialize(new { name = call.Name, arguments });
            var envelope = new RequestEnvelope("tools/call", "/mcp", "", "application/json", payload, identity);
            var (status, body) = await runHandler(envelope, token);
            if (status == 404)
                throw new McpProtocolException("Unknown tool.", McpErrorCode.InvalidParams);
            if (status == 400)
                return ToolError(body.GetProperty("error").GetString()!);
            if (status != 200)
                throw new McpProtocolException("GeoBasic could not run the tool.", McpErrorCode.InternalError);
            return new CallToolResult
            {
                StructuredContent = body,
                Content = [new TextContentBlock { Text = body.GetRawText() }]
            };
        }));

        static CallToolResult ToolError(string message) => new()
        {
            IsError = true,
            Content = [new TextContentBlock { Text = message }]
        };

        async Task<McpToolCatalog> Catalog(RequestIdentity identity, CancellationToken token)
        {
            if (registered is not null) return registered;
            // Older linked applications and hand-written dispatchers may only
            // declare tools to an authenticated caller. Never reuse another caller's list.
            var envelope = new RequestEnvelope("tools/list", "/mcp", "", "application/json", "{}", identity);
            var (status, body) = await runHandler(envelope, token);
            if (status != 200)
                throw new McpProtocolException("GeoBasic could not list tools.", McpErrorCode.InternalError);
            try { return McpToolCatalog.Read(body, token); }
            catch (InvalidOperationException)
            {
                throw new McpProtocolException("Invalid GeoBasic tool declaration.", McpErrorCode.InternalError);
            }
        }

        async Task<T> WithDeadline<T>(CancellationToken cancellation, Func<CancellationToken, Task<T>> action)
        {
            // Cancelling the HTTP request itself closes the SSE stream before the SDK can report the error.
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(timeLimit);
            try
            {
                return await action(deadline.Token);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                throw new McpProtocolException("The GeoBasic handler timed out.", McpErrorCode.InternalError);
            }
        }
    }
}
