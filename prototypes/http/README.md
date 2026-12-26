# GeoBasic HTTP prototype

Run the host with a local GeoBasic executable or DLL and a BASIC handler. The optional port defaults to a port chosen by the operating system. The host prints its address once it starts.

```sh
dotnet run --project prototypes/http -- /path/to/geobasic prototypes/http/api.bas 8080
```

The example serves `GET /health` and `POST /echo`. The host sends one UTF-8 JSON line to the handler's standard input. Its fields are `method`, `path`, `query`, `contentType` and `body`. Read it with `ParseJson(ReadLine())`. Print one JSON object with an integer `status` and a JSON `body`. Exit with zero to send the response.

Use a local handler you trust. The host binds to IPv4 loopback and runs each request in its own GeoBasic process. It accepts up to four handler runs at a time, caps request bodies at 64 KiB and gives each request ten seconds. It returns ordinary JSON error responses if the request or handler exceeds a limit. Handler diagnostics stay out of HTTP responses. The smoke fixture uses the same public entry point.

```sh
python prototypes/http/smoke.py --runtime /path/to/geobasic
```

## OAuth and MCP

For deployment, put authentication and TLS in a maintained host or gateway. Configure a trusted issuer, the canonical resource URL and required scopes there. The next host contract can pass a small, verified identity to BASIC, such as the subject and authorised scopes. It should keep access tokens and client secrets inside the authentication layer. GeoBasic's Credentials module can supply application-owned secrets where production provisioning gives the service account access to a credential store.

An HTTP MCP service also needs the protocol transport, resource discovery metadata and the correct authentication challenges, including distinctions between missing credentials and missing scopes. Keep those mechanics in a tested adapter above the request and response example. [MCP authorisation specification](https://modelcontextprotocol.io/specification/2025-11-25/basic/authorization) · [OAuth protected-resource metadata](https://www.rfc-editor.org/rfc/rfc9728.html)
