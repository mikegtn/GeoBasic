# GeoBasic HTTP prototype

Run the host with a local GeoBasic executable or DLL and a BASIC handler. The optional port defaults to a port chosen by the operating system. The host prints its address once it starts.

```sh
dotnet run --project prototypes/http -- /path/to/geobasic prototypes/http/api.bas 8080
```

The example serves `GET /health`, `POST /echo` and the authenticated `POST /v1/greeting`. The host sends one UTF-8 JSON line to the handler's standard input. Its fields are `method`, `path`, `query`, `contentType` and `body`. Read it with `ParseJson(ReadLine())`. Print one JSON object with an integer `status` and a JSON `body`. Exit with zero to send the response.

Use a local handler you trust. The host binds to IPv4 loopback and runs each request in its own GeoBasic process. It accepts up to four handler runs at a time, caps request bodies at 64 KiB and gives each request ten seconds. It returns ordinary JSON error responses if the request or handler exceeds a limit. Handler diagnostics stay out of HTTP responses. The smoke fixture uses the same public entry point.

## Authenticated greeting

Set `GEOBASIC_HTTP_AUTHORITY` to the HTTPS authority for an OpenID Connect provider and `GEOBASIC_HTTP_AUDIENCE` to the API's access-token audience. ASP.NET Core obtains the issuer and public signing keys from discovery and validates the token's signature, issuer, audience and lifetime. The endpoint requires a string `sub` claim and `greeting:write` in `scope` or `scp`. A token issued for the API can then call the endpoint.

```sh
export GEOBASIC_HTTP_AUTHORITY=https://issuer.example
export GEOBASIC_HTTP_AUDIENCE=https://api.example/geobasic
dotnet run --project prototypes/http -- /path/to/geobasic prototypes/http/api.bas 8080
```

With `ACCESS_TOKEN` set to an access token issued for this API, call the loopback host from the same computer.

```sh
curl http://127.0.0.1:8080/v1/greeting \
  -H "Authorization: Bearer $ACCESS_TOKEN" \
  -H 'Content-Type: application/json' \
  --data '{"name":"Mike"}'
```

The endpoint returns `{"message":"Hello, Mike!","subject":"user-123"}` for a token whose subject is `user-123`. The protected request adds a host-supplied `identity` object to the BASIC envelope, with `subject` and `scopes`. The host keeps the `Authorization` header outside that envelope. BASIC reads the name from the body and the subject from the verified identity.

Missing or invalid credentials return `401` with a Bearer challenge. A token with insufficient scope returns `403` with the required scope. The greeting returns `503` when the authentication settings are absent. Keep the host on loopback and terminate TLS at a maintained gateway for remote access.

## Verification

The smoke test runs an isolated loopback issuer with an ephemeral signing key. Its `GEOBASIC_HTTP_ALLOW_LOOPBACK_AUTHORITY=1` setting permits HTTP discovery at that issuer's own origin. The test verifies the JSON exchange, credential and scope failures, and the original public endpoints.

```sh
python -m pip install cryptography
python prototypes/http/smoke.py --runtime /path/to/geobasic
```

## GeoBasic 0.51 development focus

- **HTTP.** The signed-token greeting exercises the boundary between ASP.NET Core and a BASIC handler. Use that same identity and request boundary for subsequent endpoints.
- **MCP.** Add Streamable HTTP, protected-resource discovery and the OAuth challenges an MCP client needs to discover the issuer and obtain the right scopes. Verify the flow with an independent MCP client. [MCP authorisation specification](https://modelcontextprotocol.io/specification/2025-11-25/basic/authorization) · [OAuth protected-resource metadata](https://www.rfc-editor.org/rfc/rfc9728.html)
- **Routine values.** `HandleGreeting` takes a typed `GreetingHandler` and invokes `Greet` after validating the request. Both compilers accept that interface and reject passing a bare routine name in the same call. A first-class routine reference could remove the interface and its stateless implementation. Use the MCP tool dispatcher to see whether the saving recurs across several handlers before extending the language.
