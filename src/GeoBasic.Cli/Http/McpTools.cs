using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;

namespace GeoBasic.Cli;

internal static class McpTools
{
    public static void AddGeoBasicMcp(this IServiceCollection services,
        Func<RequestEnvelope, CancellationToken, Task<(int Status, JsonElement Body)>> runHandler, TimeSpan timeLimit)
    {
        services.AddMcpServer(options =>
        {
            options.ServerInfo = new Implementation { Name = "GeoBasic", Version = CommandVersion.Text };
        })
        .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
        .WithListToolsHandler(async (request, cancellation) =>
        {
            var identity = HttpAuthentication.IdentityFor(request.User!);
            var envelope = new RequestEnvelope("tools/list", "/mcp", "", "application/json", "{}", identity);
            var (status, body) = await Invoke(envelope, cancellation);
            if (status != 200)
                throw new McpProtocolException("GeoBasic could not list tools.", McpErrorCode.InternalError);
            return body.Deserialize<ListToolsResult>(McpJsonUtilities.DefaultOptions)
                ?? throw new McpProtocolException("Invalid tool list.", McpErrorCode.InternalError);
        })
        .WithCallToolHandler(async (request, cancellation) =>
        {
            var identity = HttpAuthentication.IdentityFor(request.User!);
            var call = request.Params ?? throw new McpProtocolException("Missing tool call.", McpErrorCode.InvalidParams);
            var arguments = JsonSerializer.Serialize(new
            {
                name = call.Name,
                arguments = call.Arguments ?? new Dictionary<string, JsonElement>()
            });
            var envelope = new RequestEnvelope("tools/call", "/mcp", "", "application/json", arguments, identity);
            var (status, body) = await Invoke(envelope, cancellation);
            if (status == 404)
                throw new McpProtocolException("Unknown tool.", McpErrorCode.InvalidParams);
            if (status == 400)
                return new CallToolResult
                {
                    IsError = true,
                    Content = [new TextContentBlock { Text = body.GetProperty("error").GetString()! }]
                };
            if (status != 200)
                throw new McpProtocolException("GeoBasic could not run the tool.", McpErrorCode.InternalError);
            return new CallToolResult
            {
                StructuredContent = body,
                Content = [new TextContentBlock { Text = body.GetRawText() }]
            };
        });

        async Task<(int Status, JsonElement Body)> Invoke(RequestEnvelope envelope, CancellationToken cancellation)
        {
            // Cancelling the HTTP request itself closes the SSE stream before the SDK can report the error.
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(timeLimit);
            try
            {
                return await runHandler(envelope, deadline.Token);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                throw new McpProtocolException("The GeoBasic handler timed out.", McpErrorCode.InternalError);
            }
        }
    }
}
