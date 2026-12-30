# Serving HTTP and MCP applications

In GeoBasic 0.51, `geobasic serve` runs a GeoBasic application on `127.0.0.1`. The [example](../examples/http-api.bas) registers two public routes, a protected greeting route and two MCP tools with the [HttpApi module](../src/GeoBasic.Cli/modules/HttpApi.bas). The command validates access tokens and handles Streamable HTTP with ASP.NET Core and the official C# MCP SDK.

Run the example from the repository root with GeoBasic 0.51. The command prints its listening address. Use Ctrl+C to stop it.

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

## Serving an HTML page

Use the 0.52 development build for [the departure board](../examples/departure-board.bas). Run from the repository root and open [the board](http://127.0.0.1:8080/board).

```sh
geobasic serve examples/departure-board.bas --port 8080
```

Select **Bath via Bristol at 10:20** and press **Show departure**. The result shows **Platform 4** and keeps Bath selected. With JavaScript enabled, the browser requests [`/departure?service=1A23`](http://127.0.0.1:8080/departure?service=1A23) and updates the result in place. With scripting disabled the form requests [`/board?service=1A23`](http://127.0.0.1:8080/board?service=1A23) and loads a complete page. Either way you can bookmark the same board URL. Choose **Taunton at 10:25** to see platform 1.

Each request reads [board.xml](../examples/board.xml) and applies [change.xml](../examples/change.xml) to the train named in the amendment, in memory. The [file example](../examples/xml-board.bas) saves the same change to disk. The page handler loads a fresh [template](../examples/departure-board.xml), fills it with `Xml.Node` objects and calls [`Xml.RenderHtml`](xml.md#rendering-a-page). This keeps each passenger's selection local to one request.

Stop the server before reusing its port. To run the compiled application, keep the three XML files beside the `.blc`. Both commands use the application's directory when reading data files.

```sh
geobasic-cs compile examples/departure-board.bas examples/departure-board.blc
geobasic-cs serve examples/departure-board.blc --port 8080
```

### Registering a page

This smaller example shows how to serve a complete page from one file.

```basic
Import HttpApi
Import Xml

Function Enquiry(query As JsonValue, subject As String) As JsonValue
    Dim page = Xml.Parse("<html><head><title>Enquiry</title></head><body><p id=""answer""/></body></html>")
    Dim answer = Xml.FindById(page.Root, "answer")
    Dim services = HttpApi.QueryValues(query, "service")
    answer.SetText("Services requested " & ToStr(services.Length))
    Return HttpApi.HtmlResponse(200, Xml.RenderHtml(page))
End Function

Dim app = New HttpApi.Router()
app.MapPage("/enquiry", AddressOf Enquiry As HttpApi.Handler)
Print JsonText(app.Dispatch(ParseJson(ReadLine())))
```

`MapPage(path, handler)` registers a public GET. Use `MapProtectedPage(path, scope, handler)` for a GET that requires a bearer token. The second argument to the handler is the verified subject on a protected route and an empty string on a public one.

The first argument is a JSON object. `HttpApi.QueryValues(query, name)` returns a `String[]` in submission order. Names are case-sensitive. A missing name gives an empty array. `?service=` gives one empty string. For `?stop=Bath+Spa&stop=Bristol%20Temple%20Meads` the two values are `Bath Spa` and `Bristol Temple Meads`. The host decodes them once.

The board treats an empty or repeated selection as `400` and an unknown service as `404`. Both pages retain the form. `HttpApi.Response` and `HttpApi.ErrorResponse` still send JSON, including on page routes. Authentication failures, timeouts, rate limits and other host errors keep their existing JSON responses.

### Updating part of a page

Start with a working GET form. Keep its `action` as the address of the full page. Add `data-gb-get` for the JSON endpoint and `data-gb-target` for the ID of an `output` element. The [packing list](../examples/packing-list.bas) uses this [template](../examples/packing-list.xml).

```xml
<form method="get" action="/packing" data-gb-get="/count" data-gb-target="summary">
  <fieldset id="choices"><legend>In my bag</legend></fieldset>
  <button type="submit">Check packing</button>
  <output id="summary" aria-live="polite" aria-atomic="true"/>
</form>
```

1. Register both GET handlers with `MapPage` so both receive the same decoded query values. Apply the same access policy to both routes. The browser helper does not supply a bearer token.
2. Return `HttpApi.HtmlWithUpdates(status, Xml.RenderHtml(page))` from the full-page handler. The host adds its [fixed script](../src/GeoBasic.Cli/Http/updates.js) before the closing `body` tag. Keep the template free of scripts.
3. Return `HttpApi.Response(200, body)` from the other handler. An object such as `{"text":"2 of 3 items packed"}` supplies the output text. The packing list uses repeated `item` values and calls the same `Summary` function in both handlers.

Run `geobasic serve examples/packing-list.bas --port 8080` and open [the packing list](http://127.0.0.1:8080/packing). Keep `packing-list.xml` beside the program when compiling or moving it.

For more than one value, put an element with `data-gb-field` inside the output for each string in the JSON object. The [departure board](../examples/departure-board.xml) uses two.

```xml
<output id="departure" hidden="hidden" aria-live="polite" aria-atomic="true">
  <span data-gb-field="text"></span>
  <strong data-gb-field="platform"></strong>
</output>
```

The common `Lookup` function supplies `{"text":"Bath via Bristol at 10:20","platform":"Platform 4"}`. The helper assigns each string through `textContent`. It leaves focus on the control, marks the output busy while waiting and announces the result through the live region. Only the newest submission for that output can change the result or bookmark. Each success replaces the current history entry with the full-page URL.

Use `HttpApi.ErrorResponse` with `400` or `404` for an invalid choice. The first field shows the error, other fields clear and the output acquires `data-gb-error` for styling. A failed connection, unexpected reply or server error displays a retry message. The next submission uses the form's original action. A missing or blocked helper leaves native form submission available from the outset.

The helper supports same-origin GET forms with text values. File uploads and submit buttons that override the form action, method or target keep their native behaviour. Use trusted templates and keep both handlers read-only.

## Workers and request isolation

The host compiles a `.bas` application and links its imports once at startup, or reads an existing `.blc`. It starts one worker process to discover the routes and adds workers on demand, up to four. Each worker verifies the same application once and handles one request at a time. **Restart the host after changing the application or any of its imports.** Recompile a `.blc` first if its source or imports have changed.

Each operation that reaches GeoBasic starts a fresh execution. The program rebuilds its router and closures. Variables, environment overrides, input, output, exit code and native resources belong to that execution. A second `ReadLine()` reaches the end of the request. For data that must survive a request, use a file or database.

Serve only applications you trust. Workers run with your account's permissions in the application's directory. Successive requests can share a process. Files, database changes and other external effects can outlive a request, even if it times out. The host never retries a failed operation.

The host accepts four concurrent requests and returns `503` when all four slots are in use. Bodies are limited to 64 KiB and application output to 262,144 characters. Ordinary HTTP requests have a ten-second deadline. MCP allows ten seconds to receive one request, ten seconds for the handler and two additional seconds to report a timeout on the response stream.

If a client disconnects or a handler times out, the host stops that worker and its child processes. Other workers continue. An ordinary HTTP handler timeout returns `504`. An application error, non-zero exit or invalid response returns `502` and retires the worker. The host also retires a worker if a cancelled `Wait` sender is still running when the program finishes.

## Rate limits

By default, one caller can make 120 requests per minute and the whole host can accept 1,200. Set these environment variables before starting either command to change the limits.

| Setting | Default | Allowed values |
| --- | ---: | ---: |
| `GEOBASIC_HTTP_RATE_LIMIT` | 120 requests per caller | 1 to 1,000,000 |
| `GEOBASIC_HTTP_GLOBAL_RATE_LIMIT` | 1,200 requests per host | 1 to 1,000,000 |
| `GEOBASIC_HTTP_RATE_WINDOW_SECONDS` | 60 seconds | 1 to 3,600 |

The host counts every request before authentication, including discovery, failed sign-ins and requests made after a caller has used their allowance. After authorisation, protected HTTP and MCP requests share an allowance keyed by the verified `sub`. Changing tokens or routes keeps the same allowance. Public requests share an allowance by direct peer address. The host ignores forwarded addresses, so clients behind a gateway share its public allowance.

Each counter uses a fixed window. The host rejects excess requests immediately with HTTP `429`, a JSON error and a `Retry-After` header in seconds. Wait for that interval before retrying. A rejected request takes no worker slot. The four-request concurrency limit still returns `503`. Limits apply to one running host and reset on restart. Use the gateway to enforce limits across several hosts.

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
- `Tool(name, description, inputSchema, handler)` registers a tool under the MCP resource's `mcp:tools` scope. The host [validates arguments against the declared schema](#tool-input-schemas) before invoking the registered function.
- `Dispatch(request)` passes the subject and the input for the registered handler. The input is the parsed JSON body for an ordinary route, the decoded query object for a page or the arguments for a tool. Return `HttpApi.Response(200, body)` on success or `HttpApi.ErrorResponse(400, message)` for bad input. The HTTP host also accepts other response statuses from 200 to 599.

Register each method and path pair once. A path can have different scopes for different methods. Paths are case-insensitive literals with a leading slash, such as `/v1/greeting`. Use ASCII letters, digits, dots, hyphens, underscores and tildes within segments. Omit the trailing slash except for the root. The host reserves `/mcp`, its descendants and the OAuth metadata path. Tool names must be unique.

Send a JSON body with `Content-Type: application/json` for POST, PUT and PATCH. An empty or malformed JSON body returns `400`. A bodyless GET on an ordinary JSON route supplies JSON null. The host returns `404` for an unknown path, `405` with an `Allow` header for an unsupported method and `415` for a non-JSON media type, including on `/echo`.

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

## Tool input schemas

The host validates every `tools/call` against the same input schema it advertises through `tools/list`, even when a client calls a tool without listing it first. Omitted arguments become `{}`. For example, `{"name":42}` fails the string constraint on `greet`. The caller receives a [tool error](https://modelcontextprotocol.io/specification/2026-07-28/server/tools#error-handling) with `isError` set and a diagnostic identifying `$.name`. The diagnostic omits submitted values. The function never runs.

Use an object schema with `"type":"object"`. GeoBasic supports a bounded subset of [JSON Schema 2020-12](https://modelcontextprotocol.io/specification/2026-07-28/basic#json-schema-usage). Omit `$schema` or specify `https://json-schema.org/draft/2020-12/schema`.

| Applies to | Supported constraints |
| --- | --- |
| Values | JSON types, type unions, `enum`, `const`, `allOf`, `anyOf`, `oneOf`, `not` |
| Objects | Nested `properties`, `required`, Boolean or schema-valued `additionalProperties`, `minProperties`, `maxProperties` |
| Arrays | `items`, `uniqueItems`, `minItems`, `maxItems` |
| Strings | `minLength` and `maxLength` in Unicode code points, `pattern` using culture-independent .NET regular expressions |
| Numbers | `minimum`, `maximum`, `exclusiveMinimum`, `exclusiveMaximum`, `multipleOf` with exact decimal comparisons |
| Reusable definitions | Non-recursive local `$ref` pointers to schema objects, including `$defs` |

Unsupported constraints, malformed rules, remote references and recursive references prevent startup for tools registered with the bundled `HttpApi`. No external schema is fetched. Each expanded schema is limited to 1 MiB, 4,000 nodes and 32 levels of nesting. Patterns are limited to 1,024 characters and 100 ms per match. Validation stops after one million checks per call.

Keep business rules in the function. A function also used as an ordinary HTTP route must check its HTTP inputs separately. Running the program directly with `geobasic run` bypasses the host's authentication, rate limits and schema validation.

## Host and program contract

The host sends one UTF-8 JSON line to standard input. The envelope contains `method`, `path`, `query`, `contentType` and a string `body`. On protected routes it also contains `identity.subject` and `identity.scopes` from the validated token. The host keeps the bearer token out of the envelope. Print one JSON object containing an integer `status` and JSON `body`, then exit with zero.

Before opening its listener, the host runs the program once with method `routes/list`, an empty path, body `"{}"` and `"includeTools":true`. `Router.Dispatch` answers this internal request with `routes` and `tools` arrays, without invoking any handlers. Hand-written programs must also answer it. A program with only MCP tools can return an empty array of routes.

```json
{"status":200,"body":{"routes":[{"method":"GET","path":"/identity","scope":"identity:read"}]}}
```

Use `"scope":""` for public routes. Invalid, duplicate or reserved routes stop startup. Keep registration deterministic because the host reads the access policies once and the program builds a router for each request. The host matches the method and path, checks the registered policy and passes the canonical route to GeoBasic. The module checks the required scope again before invoking the handler.

A page declares `"page":true` on a GET route at startup. Only these routes receive `queryValues` alongside the original raw `query`. Only these routes may reply with `"format":"html"` or `"format":"html-updates"` and a string `body`. The host writes `text/html; charset=utf-8` with caching, content sniffing and framing disabled. Ordinary `HtmlResponse` pages disallow scripts. The worker rejects an unsupported format, an HTML reply from a JSON handler or a non-string HTML body. The host returns `502` in each case. Omitting `format` keeps the JSON contract.

Applications with page routes reserve `GET /_geobasic/updates.js`. The command embeds this one resource and exposes no directory of application files. For `HtmlWithUpdates` only, the host permits same-origin requests and pins the script to the SHA-256 digest of those embedded bytes in both the integrity attribute and the [content security policy](https://www.w3.org/TR/CSP3/#external-hash). A complete page with a closing `</body>` is required.

For `/mcp` the SDK handles protocol negotiation and framing. The host uses the startup `tools` array for authenticated listings and validation. A valid call reaches the program as `tools/call` with `name` and `arguments` in the body. [Function references](../prototypes/routine-values.md#registering-mcp-tools) stay inside the GeoBasic process.

Older compiled applications and hand-written dispatchers may omit the `tools` array, as in the response above. The host then requests `tools/list` with body `{}` and the current caller's verified identity for each listing and before each call. Lookup, validation and execution share one ten-second deadline. An invalid declaration produces a protocol error and prevents the call. Recompile with the bundled module to use startup validation and avoid this additional lookup.

## Verification

From the repository root, use a Python virtual environment and point `--directory` at the extracted package containing both commands and `modules/HttpApi.blc`. Use the runtime identifier for the machine running the tests. [GitHub Actions](../.github/workflows/http-conformance.yml) builds and extracts a portable archive on each native runner before testing it. The targets are `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64` and `osx-arm64`.

```sh
python -m pip install -r tests/http/requirements.txt
python tests/http/conformance.py --directory path/to/extracted-package --rid win-x64
```

The suite checks the native binaries and their bundled libraries, identifies each compiler and compares the bytecode they produce. It runs both commands with source and bytecode in isolated directories with empty user module stores. It checks worker reuse, request isolation, timeouts, rate limits and schema validation. A [second application](../tests/http/alternate.bas) supplies different routes, a different HTTP scope and its own MCP tool.

Each test starts a loopback issuer with an ephemeral signing key. The test setting `GEOBASIC_HTTP_ALLOW_LOOPBACK_AUTHORITY=1` permits HTTP discovery and key retrieval at the same loopback origin. The official Python MCP client uses a temporary client registration and the client credentials grant. It follows discovery, obtains a signed token, lists both tools and calls them using protocol versions `2026-07-28` and `2025-11-25`.

To check both compiler DLLs in a VSIX, extract it as a ZIP archive and use its runtime directory. This requires the [.NET and ASP.NET Core runtimes](../README.md#run-locally).

```sh
python tests/http/conformance.py --directory path/to/extracted-vsix/extension/runtime --rid vsix
```

For a single development build, run individual checks as needed.

```sh
python tests/http/smoke.py --runtime src/GeoBasic.Cli/bin/Release/net10.0/geobasic.dll
python tests/http/workers.py --runtime src/GeoBasic.Cli/bin/Release/net10.0/geobasic.dll
python tests/http/mcp_smoke.py --runtime src/GeoBasic.Cli/bin/Release/net10.0/geobasic.dll
python tests/http/hardening.py --runtime src/GeoBasic.Cli/bin/Release/net10.0/geobasic.dll
```

### Testing the forms in Chromium

The HTTP suite checks the page responses on each platform. The Windows x64 job also runs the [Chromium test](../tests/http/board_browser.py) on both examples, with both commands, from source and bytecode, with JavaScript on and off. It checks native form validation, keyboard input, the live region in the accessibility tree, bookmarked URLs, mobile layout, late replies, untrusted text and recovery after a failed request or missing script. After installing the HTTP test dependencies, run the following commands with your runtime paths. Omit `.exe` on Linux and macOS.

```sh
python -m pip install playwright==1.65.1
python -m playwright install --only-shell chromium
python tests/http/board_browser.py path/to/geobasic.exe path/to/geobasic-cs.exe --screenshots artifacts/board
```

## Measuring worker reuse

Run [the comparison script](../tests/http/benchmark.py) with two builds of the same command. Keep each executable with its own packaged modules.

```sh
python tests/http/benchmark.py --baseline path/to/previous/geobasic --runtime path/to/new/geobasic --samples 30
```

The script uses the same [example](../examples/http-api.bas) and one copy of its bytecode compiled by the baseline. It alternates three requests over one loopback connection per host and checks every response. The greeting and MCP `greet` calls use separate signed tokens. Each timed request includes token validation where required and reading the full response. The script reports the first request separately to exclude initialisation and discovery from the remaining 30 samples per operation.

The following Windows x64 run compared the portable `geobasic` build at `3d3d05c` with persistent workers on `0.51dev`. All times are in milliseconds.

| Application | Operation | Previous median | Worker median | Previous p95 | Worker p95 |
| --- | --- | ---: | ---: | ---: | ---: |
| `.bas` | GET `/health` | 448.68 | 1.34 | 523.89 | 1.99 |
| `.bas` | POST `/v1/greeting` | 448.48 | 1.61 | 594.45 | 3.94 |
| `.bas` | MCP `greet` | 463.82 | 2.05 | 571.52 | 3.21 |
| `.blc` | GET `/health` | 416.99 | 1.40 | 461.89 | 1.74 |
| `.blc` | POST `/v1/greeting` | 420.91 | 1.69 | 516.71 | 4.32 |
| `.blc` | MCP `greet` | 431.81 | 2.12 | 474.38 | 2.56 |

Time from launch to listening was 746 ms before and 913 ms after for source, and 719 ms before and 652 ms after for bytecode. These are single startup observations. The table measures sequential requests to a warm worker on one machine. The first request on a new worker also pays for starting the process and verifying the application. Database and network work in a handler will add to these times.
