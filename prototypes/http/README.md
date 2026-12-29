# GeoBasic HTTP and MCP prototype

The 0.51 development host uses ASP.NET Core and the official C# MCP SDK. The [GeoBasic program](api.bas) supplies both tool definitions and their implementations. Its source uses typed function references, so build the 0.51 runtime from this checkout with the .NET 10 SDK. The host prints its loopback address on startup. Omit the port to use a free one.

```sh
dotnet build src/GeoBasic.Cli -c Release
dotnet run --project prototypes/http -- "$PWD/src/GeoBasic.Cli/bin/Release/net10.0/geobasic.dll" "$PWD/prototypes/http/api.bas" 8080
```

`GET /health` and `POST /echo` are public. `POST /v1/greeting` and the Streamable HTTP endpoint at `/mcp` require authentication. Both return `503` until the host has an authority and API audience.

Use a local handler you trust. Each HTTP operation, tool listing or tool call that reaches BASIC runs in its own process. The host accepts four concurrent requests and limits bodies to 64 KiB. An ordinary HTTP request has a ten-second deadline. MCP allows ten seconds to receive one request, ten seconds for the handler and two additional seconds to report a timeout on the response stream.

## Authentication

Set `GEOBASIC_HTTP_AUTHORITY` to the HTTPS issuer URL of an OpenID Connect provider and `GEOBASIC_HTTP_AUDIENCE` to the greeting API's access-token audience. ASP.NET Core obtains signing keys from discovery and checks the signature, issuer, audience, lifetime and a non-blank string `sub`. Supply the required scope in `scope` or `scp`.

| Endpoint | Token audience | Required scope |
| --- | --- | --- |
| `POST /v1/greeting` | `GEOBASIC_HTTP_AUDIENCE` | `greeting:write` |
| `POST /mcp` | Canonical MCP endpoint URL including `/mcp` | `mcp:tools` |

```sh
export GEOBASIC_HTTP_AUTHORITY=https://issuer.example
export GEOBASIC_HTTP_AUDIENCE=https://api.example/geobasic
dotnet run --project prototypes/http -- "$PWD/src/GeoBasic.Cli/bin/Release/net10.0/geobasic.dll" "$PWD/prototypes/http/api.bas" 8080
```

With `ACCESS_TOKEN` set to a token issued for the greeting API, call the loopback host from the same computer.

```sh
curl http://127.0.0.1:8080/v1/greeting \
  -H "Authorization: Bearer $ACCESS_TOKEN" \
  -H 'Content-Type: application/json' \
  --data '{"name":"Mike"}'
```

The endpoint returns `{"message":"Hello, Mike!","subject":"user-123"}` for a token whose subject is `user-123`. Missing or invalid credentials return `401` with a Bearer challenge. Insufficient scope returns `403` with the required scope.

## Streamable HTTP and OAuth discovery

Point the client at `http://127.0.0.1:8080/mcp` for the example above. The host uses this address as the resource identifier and token audience. For remote access, terminate TLS at a gateway, forward `/mcp` and `/.well-known/oauth-protected-resource/mcp`, and set `GEOBASIC_HTTP_MCP_RESOURCE` to the public address, for example `https://api.example/mcp`. Use that exact URL when requesting a token. When the client sends an `Origin` header the host accepts only the resource's own origin.

The Bearer challenge gives the client the required scope and the `resource_metadata` URL. A public GET of that URL returns the resource identifier, issuer and supported scope. The client discovers the token endpoint at the issuer. Register the client with that issuer and grant it `mcp:tools` for this resource. [MCP authorisation](https://modelcontextprotocol.io/specification/2026-07-28/basic/authorization) · [RFC 9728](https://www.rfc-editor.org/rfc/rfc9728.html)

The host supports stateless Streamable HTTP. It accepts POST requests, including the older `initialize` handshake, and sends results on the request's own stream. A separate GET stream returns `405`. [Streamable HTTP](https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/streamable-http)

| Tool | Example arguments | Structured result |
| --- | --- | --- |
| `greet` | `{"name":"Mike"}` | `{"message":"Hello, Mike!","subject":"user-123"}` for the verified caller `user-123` |
| `journey_minutes` | `{"departure":"23:55","arrival":"00:20"}` | `{"minutes":25,"nextDay":true}` |

Use 24-hour `HH:mm` times. An earlier arrival means the following day. Equal times give zero minutes. Both tools return structured content and its JSON text equivalent. Bad arguments produce a tool result with `isError` set. An unknown tool produces JSON-RPC error `-32602`.

## The GeoBasic handler

The host sends one UTF-8 JSON line to standard input. Read it with `ParseJson(ReadLine())`. The envelope contains `method`, `path`, `query`, `contentType` and a string `body`. On protected routes it also contains `identity.subject` and `identity.scopes` from the validated token. The host keeps the bearer token out of the envelope.

For `/mcp` the SDK handles protocol negotiation and framing. The handler receives `tools/list` with body `{}` or `tools/call` with `name` and `arguments` in the body. Print one JSON object containing an integer `status` and JSON `body`, then exit with zero.

[`ToolRegistry`](../routine-values.md#registering-mcp-tools) stores a typed reference to `Greet` or `JourneyMinutes` with each tool's description and schema. Both implement `Delegate Function ToolHandler(arguments As JsonValue, subject As String) As JsonValue`. The greeting route also calls `Greet` directly.

## Verification

Run the tests in a Python virtual environment. Each starts an isolated loopback issuer with an ephemeral signing key. The test setting `GEOBASIC_HTTP_ALLOW_LOOPBACK_AUTHORITY=1` permits HTTP discovery and key retrieval at the same loopback origin. The MCP test uses the official Python client, a temporary client registration and the client credentials grant. It follows discovery, obtains a signed token, lists both tools and calls them using protocol versions `2026-07-28` and `2025-11-25`.

```sh
python -m pip install cryptography "mcp==2.4.1"
python prototypes/http/smoke.py --runtime src/GeoBasic.Cli/bin/Release/net10.0/geobasic.dll
python prototypes/http/mcp_smoke.py --runtime src/GeoBasic.Cli/bin/Release/net10.0/geobasic.dll
```

The source run uses the shared runtime's reference frontend. To test bytecode from each compiler, run these commands in PowerShell from the repository root.

```powershell
$runtime = 'src/GeoBasic.Cli/bin/Release/net10.0/geobasic.dll'
$build = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid()))
dotnet $runtime compile prototypes/http/api.bas "$build/reference.blc"
dotnet $runtime compile compiler/main.bas "$build/compiler.blc"
@('prototypes/http/api.bas', "$build/self.blc") | dotnet $runtime run "$build/compiler.blc"
python prototypes/http/mcp_smoke.py --runtime $runtime --program "$build/reference.blc"
python prototypes/http/mcp_smoke.py --runtime $runtime --program "$build/self.blc"
```
