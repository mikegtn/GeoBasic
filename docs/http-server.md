# Serving HTTP and MCP applications

In 0.51 development, `geobasic serve` runs a GeoBasic application on `127.0.0.1`. The [example](../examples/http-api.bas) registers two public routes, a protected greeting route and two MCP tools with the [HttpApi module](../src/GeoBasic.Cli/modules/HttpApi.bas). The command validates access tokens and handles Streamable HTTP with ASP.NET Core and the official C# MCP SDK.

Run the example from the repository root with a 0.51 development build. The command prints its listening address. Use Ctrl+C to stop it.

```sh
geobasic serve examples/http-api.bas --port 8080
```

From another terminal, run `curl http://127.0.0.1:8080/health`. The response is `{"status":"ok"}`. Stop the first server before reusing its port. Omit `--port`, or specify `--port 0`, to request a free port.

Both `geobasic` and `geobasic-cs` can serve a compiled application. Compilation links the imported modules into the application, so you can move the resulting file to another directory without the source or module files.

```sh
geobasic compile examples/http-api.bas application.blc
geobasic serve application.blc --port 8080
```

For a source checkout, use the .NET 10 SDK. It provides the ASP.NET Core Runtime 10 required by the framework-dependent commands. The native portable and MSIX builds include their runtimes.

```sh
dotnet build src/GeoBasic.Cli -c Release
dotnet src/GeoBasic.Cli/bin/Release/net10.0/geobasic.dll serve examples/http-api.bas --port 8080
```

`GET /health` and `POST /echo` are public. `POST /v1/greeting` and the Streamable HTTP endpoint at `/mcp` require authentication. Both return `503` until the host has an authority and API audience.

Serve only applications you trust. Each HTTP operation, tool listing or tool call that reaches BASIC runs in its own process with your account's permissions and the application's directory as its working directory. Store any data needed across requests separately. The host accepts four concurrent requests and limits bodies to 64 KiB. An ordinary HTTP request has a ten-second deadline. MCP allows ten seconds to receive one request, ten seconds for the handler and two additional seconds to report a timeout on the response stream.

## Registering routes and tools

Both commands ship with `modules/HttpApi.blc`. Keep the `modules` directory beside the commands when moving a portable installation. `geobasic query-modules` lists `HttpApi` as `packaged`. The normal [module search order](language-specification.md#8-modules-and-source-files) applies. A local module or a copy in your user store takes precedence.

The [sample application](../examples/http-api.bas) calls `MakeGreeting` to create an `HttpApi.Handler`. Its [closure](language-specification.md#closures) keeps a copy of the salutation after `MakeGreeting` returns. The router passes in the request arguments and verified subject on each call. Set `GEOBASIC_HTTP_GREETING` to `Croeso` before starting the server and both `POST /v1/greeting` and the `greet` tool will return `Croeso, Mike!` for Mike. The default is `Hello`. This setting belongs to the sample application.

The `journey_minutes` tool uses a named function because it needs only its arguments. This shorter application shows how to register a named function for both a protected HTTP route and an MCP tool.

```basic
Import HttpApi

Function WhoAmI(input As JsonValue, subject As String) As JsonValue
    Return HttpApi.Response(200, JsonSet(JsonObject(), "caller", JsonFromString(subject)))
End Function

Dim app = New HttpApi.Router()
Dim who = AddressOf WhoAmI As HttpApi.Handler
app.MapProtected("GET", "/identity", "identity:read", who)
Dim schema = ParseJson("{""type"":""object"",""additionalProperties"":false}")
app.Tool("who_am_i", "Return the authenticated caller.", schema, who)
Print JsonText(app.Dispatch(ParseJson(ReadLine())))
```

- `Map(method, path, handler)` registers a public route. Its handler receives an empty subject.
- `MapProtected(method, path, scope, handler)` requires one OAuth scope. The handler receives the verified subject separately from the JSON body.
- `Tool(name, description, inputSchema, handler)` registers a tool under the MCP resource's `mcp:tools` scope. The router checks for an object, required keys and unexpected keys when `additionalProperties` is false. The function checks values, including types and formats. The router does not implement full JSON Schema validation.
- `Dispatch(request)` invokes the selected function with the parsed JSON body or tool arguments and the subject. Return `HttpApi.Response(200, body)` on success or `HttpApi.ErrorResponse(400, message)` for bad input. The HTTP host also accepts other response statuses from 200 to 599.

Register each method and path pair once. A path can have different scopes for different methods. Paths are case-insensitive literals with a leading slash, such as `/v1/greeting`. Use ASCII letters, digits, dots, hyphens, underscores and tildes within segments. Omit the trailing slash except for the root. The host reserves `/mcp`, its descendants and the OAuth metadata path. Tool names must be unique.

Send a JSON body with `Content-Type: application/json` for POST, PUT and PATCH. An empty or malformed JSON body returns `400`. A bodyless GET supplies JSON null. The host returns `404` for an unknown path, `405` with an `Allow` header for an unsupported method and `415` for a non-JSON media type, including on `/echo`.

## Authentication

Set `GEOBASIC_HTTP_AUTHORITY` to the HTTPS issuer URL of an OpenID Connect provider and `GEOBASIC_HTTP_AUDIENCE` to the access-token audience shared by the application's protected HTTP routes. ASP.NET Core obtains signing keys from discovery and checks the signature, issuer, audience, lifetime and a non-blank string `sub`. Supply the required scope in `scope` or `scp`.

| Endpoint | Token audience | Required scope |
| --- | --- | --- |
| `POST /v1/greeting` | `GEOBASIC_HTTP_AUDIENCE` | `greeting:write` |
| `POST /mcp` | Canonical MCP endpoint URL including `/mcp` | `mcp:tools` |

```sh
export GEOBASIC_HTTP_AUTHORITY=https://issuer.example
export GEOBASIC_HTTP_AUDIENCE=https://api.example/geobasic
geobasic serve examples/http-api.bas --port 8080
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

## Host and program contract

The host sends one UTF-8 JSON line to standard input. The envelope contains `method`, `path`, `query`, `contentType` and a string `body`. On protected routes it also contains `identity.subject` and `identity.scopes` from the validated token. The host keeps the bearer token out of the envelope. Print one JSON object containing an integer `status` and JSON `body`, then exit with zero.

Before opening its listener, the host runs the program once with method `routes/list`, an empty path and body `"{}"`. `Router.Dispatch` answers this internal request automatically, without invoking any handlers. Hand-written programs must also answer it. A program with only MCP tools can return an empty array of routes.

```json
{"status":200,"body":{"routes":[{"method":"GET","path":"/identity","scope":"identity:read"}]}}
```

Use `"scope":""` for public routes. Invalid, duplicate or reserved routes stop startup. **Restart the host after changing routes or scopes.** Keep registration deterministic because each child process builds its own router. The host matches the method and path, checks the registered policy and passes the canonical route to GeoBasic. The module checks the required scope again before invoking the handler.

For `/mcp` the SDK handles protocol negotiation and framing. The program receives `tools/list` with body `{}` or `tools/call` with `name` and `arguments` in the body. [Function references](../prototypes/routine-values.md#registering-mcp-tools) stay inside the GeoBasic process. Listings expose only tool metadata.

## Verification

Run the tests in a Python virtual environment. Each starts an isolated loopback issuer with an ephemeral signing key. The test setting `GEOBASIC_HTTP_ALLOW_LOOPBACK_AUTHORITY=1` permits HTTP discovery and key retrieval at the same loopback origin. The MCP test uses the official Python client, a temporary client registration and the client credentials grant. It follows discovery, obtains a signed token, lists both tools and calls them using protocol versions `2026-07-28` and `2025-11-25`.

```sh
python -m pip install cryptography "mcp==2.4.1"
python tests/http/smoke.py --runtime src/GeoBasic.Cli/bin/Release/net10.0/geobasic.dll
python tests/http/mcp_smoke.py --runtime src/GeoBasic.Cli/bin/Release/net10.0/geobasic.dll
```

The tests run `serve` in an isolated directory with an empty user module store. They also run a [second application](../tests/http/alternate.bas) with different routes, a different HTTP scope and its own MCP tool. To exercise both native commands with source and bytecode, put the 0.51 launchers on the path and run these commands in PowerShell from the repository root.

```powershell
$build = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid()))
foreach ($name in 'geobasic', 'geobasic-cs') {
    $runtime = (Get-Command $name -CommandType Application).Source
    & $runtime compile examples/http-api.bas "$build/$name.blc"
    foreach ($suite in 'smoke', 'mcp_smoke') {
        python "tests/http/$suite.py" --runtime $runtime
        python "tests/http/$suite.py" --runtime $runtime --program "$build/$name.blc"
    }
}
```
