"""Exercise the GeoBasic server with the official Python MCP client over real loopback HTTP."""
import argparse
import asyncio
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
import time

import httpx2
from mcp import Client, MCPError
from mcp.client.oauth import InMemoryOAuthStore, OAuthApp, RegisteredClient, ServerSettings, client_credentials

from smoke import SAMPLE, TestIssuer, cli, run_host, stage_applications


async def exercise_http(origin, issuer):
    url = origin + '/mcp'
    metadata = origin + '/.well-known/oauth-protected-resource/mcp'
    async with httpx2.AsyncClient(timeout=15, trust_env=False) as http:
        response = await http.post(url, json={})
        assert response.status_code == 401, response.status_code
        challenge = response.headers['WWW-Authenticate']
        assert challenge.startswith('Bearer ') and f'resource_metadata="{metadata}"' in challenge, challenge
        assert 'scope="mcp:tools"' in challenge
        response = await http.get(metadata, headers={'Host': 'untrusted.example'})
        assert response.status_code == 200
        document = response.json()
        assert document['resource'] == url
        assert document['authorization_servers'] == [issuer.origin]
        assert document['scopes_supported'] == ['mcp:tools']
        assert document['bearer_methods_supported'] == ['header']

        for token in ('invalid', issuer.token(scope='mcp:tools'), issuer.token(aud=url + '/', scope='mcp:tools')):
            response = await http.post(url, headers={'Authorization': 'Bearer ' + token}, json={})
            assert response.status_code == 401
            assert 'invalid_token' in response.headers['WWW-Authenticate']
        for scope in (None, 'greeting:write', 'mcp:tools-extra'):
            token = issuer.token(aud=url, scope=scope)
            response = await http.post(url, headers={'Authorization': 'Bearer ' + token}, json={})
            assert response.status_code == 403
            challenge = response.headers['WWW-Authenticate']
            assert 'insufficient_scope' in challenge and 'scope="mcp:tools"' in challenge
            assert f'resource_metadata="{metadata}"' in challenge

        headers = {'Authorization': 'Bearer ' + issuer.token(aud=url, scope='mcp:tools greeting:write'),
                   'Accept': 'application/json, text/event-stream'}
        response = await http.post(origin + '/v1/greeting', headers=headers, json={'name': 'Mike'})
        assert response.status_code == 401
        response = await http.post(origin + '/v1/greeting', json={'name': 'Mike'},
                                   headers={'Authorization': 'Bearer ' + issuer.token()})
        assert response.status_code == 200
        assert response.json() == {'message': 'Croeso, Mike!', 'subject': 'user-123'}, response.text
        print('PASS captured greeting through the authenticated HTTP route')
        response = await http.post(url, headers={**headers, 'Origin': 'https://foreign.example'}, json={})
        assert response.status_code == 403
        response = await http.post(url, headers={**headers, 'Origin': origin}, content=b'{}')
        assert response.status_code == 415
        assert (await http.post(url, content=b'{}')).status_code == 401
        response = await http.post(url, headers=headers, json={})
        assert response.status_code == 400 and response.json()['error']['code'] == -32600
        assert (await http.post(origin + '/MCP/', json={})).status_code == 401
        assert (await http.get(url, headers=headers)).status_code == 405
        assert (await http.post(url, headers=headers, json={'large': 'a' * 66000})).status_code == 413
    print('PASS resource metadata, bearer challenges, audience isolation, origin and request limits')


def exercise_public_resource(origin, issuer, public_resource):
    # A TLS gateway can forward to the loopback listener. No external requests are made here.
    with httpx2.Client(base_url=origin, trust_env=False) as http:
        metadata = '/.well-known/oauth-protected-resource/mcp'
        assert http.get(metadata).json()['resource'] == public_resource
        challenge = http.post('/mcp', json={}).headers['WWW-Authenticate']
        assert f'resource_metadata="https://api.example.test{metadata}"' in challenge
        for audience, expected in [(origin + '/mcp', 401), (public_resource, 200)]:
            token = issuer.token(aud=audience, scope='mcp:tools')
            headers = {'Authorization': 'Bearer ' + token, 'Origin': 'https://api.example.test',
                       'Accept': 'application/json, text/event-stream', 'MCP-Protocol-Version': '2025-11-25'}
            response = http.post('/mcp', headers=headers, json={'jsonrpc': '2.0', 'id': 1, 'method': 'ping'})
            assert response.status_code == expected, response.status_code
    print('PASS explicit public MCP resource, challenge and audience')


def exercise_timeout(runtime, issuer, build):
    # Program exit waits for the watch. This holds a handler open without a busy loop.
    fixture = Path(build) / 'timeout.bas'
    fixture.write_text('''Sub Changed(path As String)
End Sub
Dim method = JsonString(JsonGet(ParseJson(ReadLine()), "method"))
If method = "routes/list" Then
    Print "{""status"":200,""body"":{""routes"":[{""method"":""GET"",""path"":""/health"",""scope"":""""}]}}"
Else
    If method = "tools/list" Then
        Watch("timeout.bas", Changed, Seconds(20))
    End If
    Print "{""status"":200,""body"":{""tools"":[]}}"
End If
''', encoding='utf-8')

    def slow_upload():
        yield b'{"jsonrpc":"2.0",'
        time.sleep(3)  # Longer than the two seconds reserved for sending the error.
        yield b'"id":42,"method":"tools/list"}'

    with run_host(runtime, fixture, issuer) as origin, httpx2.Client(timeout=18, trust_env=False) as http:
        url = origin + '/mcp'
        headers = {'Authorization': 'Bearer ' + issuer.token(aud=url, scope='mcp:tools'),
                   'Accept': 'application/json, text/event-stream', 'Content-Type': 'application/json',
                   'MCP-Protocol-Version': '2025-11-25'}
        response = http.post(url, headers=headers, content=slow_upload())
        assert response.headers['Content-Type'].startswith('text/event-stream')
        messages = [json.loads(line[5:]) for line in response.iter_lines() if line.startswith('data:')]
        assert len(messages) == 1 and messages[0]['id'] == 42, messages
        error = messages[0]['error']
        assert error['code'] == -32603 and 'timed out' in error['message'], error
        assert http.get(origin + '/health').json() == {'tools': []}
    print('PASS slow upload, complete MCP timeout error and handler recovery')


async def discover(issuer):
    url = issuer.mcp_resource
    registration = RegisteredClient(issuer=issuer.origin, client_id='mcp-smoke', client_secret=issuer.client_secret)
    settings = ServerSettings(client=registration, grant=client_credentials, scopes=['mcp:tools'])
    app = OAuthApp('GeoBasic smoke', store=InMemoryOAuthStore(), server_settings={url: settings})
    auth = app.auth(url, user_id='test')
    discovery = await auth.discover()
    assert discovery.resource == url and discovery.scopes == ('mcp:tools',)
    assert discovery.authorization_server.issuer == issuer.origin
    assert discovery.authorization_server.token_endpoint == issuer.origin + '/token'
    return auth


async def exercise_alternate(issuer):
    auth = await discover(issuer)
    async with Client(issuer.mcp_resource, auth=auth) as client:
        tools = (await client.list_tools()).tools
        assert [tool.name for tool in tools] == ['who_am_i']
        result = await client.call_tool('who_am_i', {})
        assert not result.is_error and result.structured_content == {'caller': 'mcp-smoke'}, result
        assert (await client.call_tool('who_am_i', {'subject': 'forged'})).is_error
    print('PASS independent Python client with the second GeoBasic tool registry')


async def exercise_client(issuer, version_text):
    url = issuer.mcp_resource
    auth = await discover(issuer)

    for mode, version in [('auto', '2026-07-28'), ('legacy', '2025-11-25')]:
        async with Client(url, auth=auth, mode=mode) as client:
            assert client.protocol_version == version
            assert client.server_info.version == version_text, client.server_info
            assert client.server_capabilities.tools is not None
            listed = (await client.list_tools()).tools
            assert [tool.name for tool in listed] == ['greet', 'journey_minutes']
            tools = {tool.name: tool for tool in listed}
            assert tools['greet'].input_schema['required'] == ['name']
            assert tools['journey_minutes'].input_schema['required'] == ['departure', 'arrival']
            cases = [
                ('greet', {'name': 'Siân'}, {'message': 'Croeso, Siân!', 'subject': 'mcp-smoke'}),
                ('journey_minutes', {'departure': '23:55', 'arrival': '00:20'}, {'minutes': 25, 'nextDay': True}),
                ('journey_minutes', {'departure': '09:01', 'arrival': '10:00'}, {'minutes': 59, 'nextDay': False}),
                ('journey_minutes', {'departure': '00:00', 'arrival': '00:00'}, {'minutes': 0, 'nextDay': False}),
            ]
            for name, arguments, expected in cases:
                result = await client.call_tool(name, arguments)
                assert not result.is_error and result.structured_content == expected, result
                assert json.loads(result.content[0].text) == expected
            for name, arguments in [
                ('greet', {'name': ' '}),
                ('greet', {}),
                ('greet', {'name': 'Mike', 'subject': 'spoof'}),
                ('journey_minutes', {'departure': '24:00', 'arrival': '00:00'}),
                ('journey_minutes', {'departure': 1234}),
            ]:
                result = await client.call_tool(name, arguments)
                assert result.is_error and result.content[0].text, result
            try:
                await client.call_tool('unknown_tool', {})
            except MCPError as error:
                assert error.code == -32602, error
            else:
                raise AssertionError('Unknown tool was accepted')
            print(f'PASS Python MCP {client.protocol_version} over HTTP, OAuth discovery and both GeoBasic tools')


def smoke(runtime, program):
    version = subprocess.check_output([*cli(runtime), '--version'], text=True).strip().removeprefix('GeoBasic ')
    with TemporaryDirectory(prefix='geobasic-mcp-') as build:
        program, alternate = stage_applications(build, program)
        with run_host(runtime, program) as origin:
            assert httpx2.post(origin + '/mcp', json={}, trust_env=False).status_code == 503
        with TestIssuer().serve() as issuer:
            public = 'https://api.example.test/mcp'
            with run_host(runtime, program, issuer, public_resource=public) as origin:
                exercise_public_resource(origin, issuer, public)
            exercise_timeout(runtime, issuer, build)
            with run_host(runtime, program, issuer, greeting='Croeso') as origin:
                issuer.mcp_resource = origin + '/mcp'
                asyncio.run(exercise_http(origin, issuer))
                asyncio.run(exercise_client(issuer, version))
            with run_host(runtime, alternate, issuer) as origin:
                issuer.mcp_resource = origin + '/mcp'
                asyncio.run(exercise_alternate(issuer))


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--runtime', type=Path, required=True, help='Path to a GeoBasic executable or DLL')
    parser.add_argument('--program', type=Path, default=SAMPLE,
                        help='Use a compiled copy of the HTTP sample')
    args = parser.parse_args()
    smoke(args.runtime.resolve(), args.program.resolve())
