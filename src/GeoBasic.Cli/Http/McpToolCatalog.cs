using System.Text.Json;
using GeoBasic.Core;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace GeoBasic.Cli;

// Discovery and validation use the very same declarations. Never keep caller
// identity, argument data or a mutable SDK response in the shared catalog.
internal sealed class McpToolCatalog
{
    private readonly JsonElement declarations;
    private readonly Dictionary<string, JsonSchemaValidator> schemas = new(StringComparer.Ordinal);

    private McpToolCatalog(JsonElement declarations) => this.declarations = declarations;

    public static McpToolCatalog Read(JsonElement body, CancellationToken cancellation)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("tools", out var tools) ||
            tools.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("Expected an array of MCP tools.");
        var catalog = new McpToolCatalog(body);
        foreach (var tool in tools.EnumerateArray())
        {
            cancellation.ThrowIfCancellationRequested();
            if (tool.ValueKind != JsonValueKind.Object || !tool.TryGetProperty("name", out var key) ||
                key.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(key.GetString()))
                throw new InvalidOperationException("An MCP tool needs a name.");
            string name = key.GetString()!;
            if (catalog.schemas.ContainsKey(name))
                throw new InvalidOperationException($"Duplicate MCP tool '{name}'.");
            if (!tool.TryGetProperty("inputSchema", out var schema) || schema.ValueKind != JsonValueKind.Object ||
                !schema.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || !type.ValueEquals("object"))
                throw new InvalidOperationException($"MCP tool '{name}' needs an object input schema.");
            if (schema.TryGetProperty("$schema", out var dialect) && (dialect.ValueKind != JsonValueKind.String ||
                dialect.GetString() is not ("https://json-schema.org/draft/2020-12/schema" or "https://json-schema.org/draft/2020-12/schema#")))
                throw new InvalidOperationException($"MCP tool '{name}' uses an unsupported JSON Schema dialect. Use 2020-12.");
            try
            {
                catalog.schemas.Add(name, new JsonSchemaValidator(schema, cancellation));
            }
            catch (Exception error) when (error is BasicException or ArgumentException or JsonException)
            {
                throw new InvalidOperationException($"Invalid input schema for MCP tool '{name}'. {error.Message}", error);
            }
        }

        // Check SDK deserialisation before making any of these tools callable.
        _ = catalog.List();
        return catalog;
    }

    public ListToolsResult List()
    {
        try
        {
            return declarations.Deserialize<ListToolsResult>(McpJsonUtilities.DefaultOptions)
                ?? throw new InvalidOperationException("Invalid MCP tool list.");
        }
        catch (Exception error) when (error is ArgumentException or JsonException)
        {
            throw new InvalidOperationException("Invalid MCP tool list.", error);
        }
    }

    public string? ArgumentError(string name, JsonElement arguments, CancellationToken cancellation)
    {
        if (string.IsNullOrEmpty(name) || !schemas.TryGetValue(name, out var schema))
            throw new McpProtocolException("Unknown tool.", McpErrorCode.InvalidParams);
        try
        {
            return schema.ValidationError(arguments, cancellation);
        }
        catch (BasicException)
        {
            return "The arguments exceeded the schema validation limit.";
        }
    }
}
