"""Check rate limits and schema enforcement before any tool side effects."""
import argparse
import asyncio
from concurrent.futures import ThreadPoolExecutor
import json
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory
import time

import httpx2
from mcp import Client, MCPError

from mcp_smoke import discover
from smoke import SAMPLE, TestIssuer, cli, host_environment, run_host


TOOL = '''Import HttpApi

Function RecordCall(input As JsonValue, subject As String) As JsonValue
    WriteText("invoked.txt", subject)
    Return HttpApi.Response(200, input)
End Function

Dim app = New HttpApi.Router()
app.Tool("record", "Record a journey.", ParseJson(ReadText("schema.json")), AddressOf RecordCall As HttpApi.Handler)
Print JsonText(app.Dispatch(ParseJson(ReadLine())))
'''

SCHEMA = {
    '$schema': 'https://json-schema.org/draft/2020-12/schema',
    'type': 'object', 'additionalProperties': False, 'required': ['train', 'stops'],
    '$defs': {'code': {'type': 'string', 'pattern': '^[A-Z]{3}$'}},
    'properties': {
        'train': {'type': 'string', 'minLength': 2, 'maxLength': 4, 'pattern': '^[0-9][A-Z]'},
        'stops': {'type': 'array', 'minItems': 1, 'maxItems': 3, 'uniqueItems': True,
                  'items': {'$ref': '#/$defs/code'}},
        'options': {'type': 'object', 'required': ['count'], 'additionalProperties': False,
                    'properties': {'count': {'type': 'integer', 'minimum': 1, 'maximum': 4},
                                   'fare': {'type': 'number', 'exclusiveMinimum': 0, 'multipleOf': 0.5},
                                   'via': {'enum': ['direct', 'loop']}, 'return': {'type': 'boolean'},
                                   'note': {'type': ['string', 'null'], 'maxLength': 1}}},
    },
}
GOOD = {'train': '1A01', 'stops': ['PAD', 'RDG'], 'options': {'count': 2, 'fare': 3.5, 'note': None}}

# A hand-written application can supply different schemas to different callers.
# Like older linked copies of HttpApi, it only reports routes when it starts.
DYNAMIC = '''Dim request = ParseJson(ReadLine())
Dim method = JsonString(JsonGet(request, "method"))
If method = "routes/list" Then
    Print "{""status"":200,""body"":{""routes"":[]}}"
ElseIf method = "tools/list" Then
    Dim subject = JsonString(JsonGet(JsonGet(request, "identity"), "subject"))
    Dim rule = JsonSet(JsonObject(), "const", JsonFromString(subject))
    Dim schema = ParseJson("{""type"":""object"",""required"":[""owner""]}")
    schema = JsonSet(schema, "properties", JsonSet(JsonObject(), "owner", rule))
    Dim tool = JsonSet(JsonObject(), "name", JsonFromString("save"))
    tool = JsonSet(tool, "inputSchema", schema)
    Dim body = JsonSet(JsonObject(), "tools", JsonAppend(JsonArray(), tool))
    Print JsonText(JsonSet(ParseJson("{""status"":200}"), "body", body))
Else
    WriteText("invoked.txt", "saved")
    Print "{""status"":200,""body"":{""saved"":true}}"
End If
'''


def rejected(response, seconds):
    assert response.status_code == 429, (response.status_code, response.text)
    assert 1 <= int(response.headers['Retry-After']) <= seconds, response.headers
    assert response.json()['error'], response.text


def rate_limits(runtime, app, issuer):
    settings = {'GEOBASIC_HTTP_RATE_LIMIT': '2', 'GEOBASIC_HTTP_RATE_WINDOW_SECONDS': '3'}
    with run_host(runtime, app, issuer, settings=settings) as origin, httpx2.Client(
            base_url=origin, timeout=15, trust_env=False) as http:
        assert http.get('/health').status_code == 200
        assert http.post('/echo', json={'a': 1}).status_code == 200
        response = http.get('/health', headers={'X-Forwarded-For': '192.0.2.2', 'X-Real-IP': '192.0.2.3'})
        rejected(response, 3)

        def greet(subject):
            token = issuer.token(sub=subject)
            return http.post('/v1/greeting', headers={'Authorization': 'Bearer ' + token}, json={'name': 'Mike'})

        assert greet('alice').status_code == 200
        headers = {'Authorization': 'Bearer ' + issuer.token(sub='alice', aud=origin + '/mcp', scope='mcp:tools'),
                   'Accept': 'application/json, text/event-stream', 'MCP-Protocol-Version': '2025-11-25'}
        call = {'jsonrpc': '2.0', 'id': 1, 'method': 'tools/call',
                'params': {'name': 'greet', 'arguments': {'name': 'Mike'}}}
        first = http.post('/mcp', headers=headers, json=call)
        assert first.status_code == 200 and 'Hello, Mike!' in first.text, first.text
        denied = http.post('/mcp', headers=headers, json=call)
        rejected(denied, 3)
        rejected(greet('alice'), 3)
        assert greet('bob').status_code == 200
        assert http.post('/mcp', json=call).status_code == 401
        time.sleep(int(denied.headers['Retry-After']) + .25)
        assert greet('alice').status_code == 200
        assert http.get('/health').status_code == 200
    print('PASS peer and verified subject limits, shared HTTP/MCP budget, Retry-After and recovery')

    with run_host(runtime, app, settings={'GEOBASIC_HTTP_RATE_LIMIT': '2'}) as origin:
        with httpx2.Client(base_url=origin, trust_env=False) as http, ThreadPoolExecutor(max_workers=8) as pool:
            replies = list(pool.map(lambda i: http.get('/health', headers={'X-Forwarded-For': f'192.0.2.{i}'}), range(8)))
            assert sorted(r.status_code for r in replies) == [200] * 2 + [429] * 6, replies
    print('PASS simultaneous public requests cannot overdraw or spoof the peer allowance')

    with run_host(runtime, app, issuer, settings={'GEOBASIC_HTTP_GLOBAL_RATE_LIMIT': '2'}) as origin:
        with httpx2.Client(base_url=origin, trust_env=False) as http:
            assert http.get('/.well-known/oauth-protected-resource/mcp').status_code == 200
            assert http.post('/mcp', json={}).status_code == 401
            rejected(http.get('/health'), 60)
    for name, value in [('RATE_LIMIT', '0'), ('GLOBAL_RATE_LIMIT', '-1'), ('RATE_WINDOW_SECONDS', 'bogus')]:
        key = 'GEOBASIC_HTTP_' + name
        result = subprocess.run([*cli(runtime), 'serve', app], capture_output=True, text=True, timeout=8,
                                env={**host_environment(app), key: value})
        assert result.returncode == 2 and key in result.stderr and 'Listening on' not in result.stdout, result
    print('PASS host limit includes discovery and unauthenticated traffic, invalid settings stop startup')


async def check_schema(issuer, marker):
    auth = await discover(issuer)
    for mode in ('auto', 'legacy'):
        async with Client(issuer.mcp_resource, auth=auth, mode=mode) as client:
            # The first request is deliberately a call. Clients need not list tools first.
            for field, args in [
                ('train', {**GOOD, 'train': 123}), ('train', {**GOOD, 'train': 'secret-input'}),
                ('train', {**GOOD, 'train': '1A234'}), ('train', {'stops': ['PAD']}),
                ('stops', {**GOOD, 'stops': []}), ('stops', {**GOOD, 'stops': ['PAD', 'PAD']}),
                ('stops', {**GOOD, 'stops': ['RDG', 'bad']}), ('stops', {**GOOD, 'stops': ['ABC'] * 4}),
                ('options', {**GOOD, 'options': {}}), ('options', {**GOOD, 'options': {'count': True}}),
                ('options', {**GOOD, 'options': {'count': 1.1}}), ('options', {**GOOD, 'options': {'count': 5}}),
                ('options', {**GOOD, 'options': {'count': 0}}), ('options', {**GOOD, 'options': {'count': 1, 'fare': 0}}),
                ('options', {**GOOD, 'options': {'count': 1, 'fare': 1.3}}),
                ('options', {**GOOD, 'options': {'count': 1, 'return': 'false'}}),
                ('options', {**GOOD, 'options': {'count': 1, 'via': 'elsewhere'}}),
                ('options', {**GOOD, 'options': {'count': 1, 'other': 1}}),
                ('options', {**GOOD, 'options': {'count': 1, 'note': 'ab'}}),
                ('', {**GOOD, 'subject': 'spoof'}),
            ]:
                result = await client.call_tool('record', args)
                assert result.is_error and not marker.exists(), (field, args, result)
                message = result.content[0].text
                assert message and field in message and 'secret-input' not in message, message
            try:
                await client.call_tool('absent', GOOD)
            except MCPError as error:
                assert error.code == -32602, error
            else:
                raise AssertionError('Unknown tool accepted')
            assert not marker.exists()
            listed, = (await client.list_tools()).tools
            assert listed.name == 'record' and listed.input_schema == SCHEMA, listed
            for args in (GOOD, {**GOOD, 'options': {'count': 4, 'return': False, 'via': 'loop', 'note': '🚂'}}):
                result = await client.call_tool('record', args)
                assert not result.is_error and result.structured_content == args, result
                assert marker.read_text(encoding='utf-8-sig') == 'mcp-smoke'
                marker.unlink()
            print(f'PASS MCP {client.protocol_version} nested schemas, direct calls and no rejected-call side effects')


def schemas(runtime, tool, issuer):
    schema = tool.parent / 'schema.json'
    schema.write_text(json.dumps(SCHEMA), encoding='utf-8')
    with run_host(runtime, tool, issuer) as origin:
        issuer.mcp_resource = origin + '/mcp'
        asyncio.run(check_schema(issuer, tool.parent / 'invoked.txt'))


def dynamic_schemas(runtime, program, issuer):
    marker = program.parent / 'invoked.txt'
    with run_host(runtime, program, issuer) as origin, httpx2.Client(base_url=origin, trust_env=False) as http:
        for caller, owner in [('alice', 'alice'), ('bob', 'alice'), ('bob', 'bob'), ('alice', 'bob')]:
            token = issuer.token(sub=caller, aud=origin + '/mcp', scope='mcp:tools')
            headers = {'Authorization': 'Bearer ' + token, 'Accept': 'application/json, text/event-stream',
                       'MCP-Protocol-Version': '2025-11-25'}
            call = {'jsonrpc': '2.0', 'id': 1, 'method': 'tools/call',
                    'params': {'name': 'save', 'arguments': {'owner': owner}}}
            response = http.post('/mcp', headers=headers, json=call)
            assert response.status_code == 200, response.text
            message, = [json.loads(line[5:]) for line in response.iter_lines() if line.startswith('data:')]
            assert message['result'].get('isError', False) == (caller != owner), message
            assert marker.exists() == (caller == owner)
            marker.unlink(missing_ok=True)
    print('PASS authenticated tool declarations stay with the caller when startup only lists routes')


def invalid_schemas(runtime, tool):
    rules = [{'type': 'invented'}, {'pattern': '['}, {'minLength': -1}, {'unsupported': True},
             {'$ref': 'https://example.invalid/rule'}, {'$ref': '#/properties/field'}]
    schemas = [{'type': 'object', '$schema': 'https://json-schema.org/draft-07/schema#'}]
    schemas.extend({'type': 'object', 'properties': {'field': rule}} for rule in rules)
    for schema in schemas:
        (tool.parent / 'schema.json').write_text(json.dumps(schema))
        result = subprocess.run([*cli(runtime), 'serve', tool], cwd=tool.parent, env=host_environment(tool),
                                text=True, capture_output=True, timeout=10)
        assert result.returncode == 2 and 'Listening on' not in result.stdout, result
        assert 'record' in result.stderr and 'schema' in result.stderr.lower(), result
    print('PASS malformed, unsupported, remote and recursive input schemas rejected before listening')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--runtime', type=Path, required=True)
    parser.add_argument('--compiled', action='store_true')
    parser.add_argument('--only', choices=['rate', 'schema', 'startup'])
    args = parser.parse_args()
    runtime = args.runtime.resolve(strict=True)
    with TemporaryDirectory(prefix='geobasic-hardening-') as tmp, TestIssuer().serve() as issuer:
        app = Path(tmp) / 'app.bas'
        shutil.copyfile(SAMPLE, app)
        tool = Path(tmp) / 'tool.bas'
        tool.write_text(TOOL, encoding='utf-8')
        dynamic = Path(tmp) / 'dynamic.bas'
        dynamic.write_text(DYNAMIC, encoding='utf-8')
        if args.compiled:
            for program in (app, tool, dynamic):
                subprocess.run([*cli(runtime), 'compile', program], check=True, env=host_environment(program))
                program.unlink()
            app, tool, dynamic = (program.with_suffix('.blc') for program in (app, tool, dynamic))
        if args.only in (None, 'rate'):
            rate_limits(runtime, app, issuer)
        if args.only in (None, 'schema'):
            schemas(runtime, tool, issuer)
            dynamic_schemas(runtime, dynamic, issuer)
        if args.only in (None, 'startup'):
            invalid_schemas(runtime, tool)


if __name__ == '__main__':
    main()
