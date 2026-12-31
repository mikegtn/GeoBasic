"""Exercise geobasic serve and bearer authentication over loopback HTTP."""
import argparse
import base64
from contextlib import contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import queue
import secrets
import shutil
import subprocess
from tempfile import TemporaryDirectory
import threading
import time
from urllib.error import HTTPError
from urllib.parse import parse_qs
from urllib.request import Request, urlopen

try:
    from cryptography.hazmat.primitives import hashes
    from cryptography.hazmat.primitives.asymmetric import padding, rsa
except ModuleNotFoundError as error:
    if error.name != 'cryptography':
        raise
    raise SystemExit('Install the HTTP smoke test dependency with: python -m pip install cryptography') from None


def b64url(data):
    return base64.urlsafe_b64encode(data).rstrip(b'=')


class TestIssuer:
    audience = 'https://geobasic.example.test'

    def __init__(self):
        self.signing_key = rsa.generate_private_key(public_exponent=65537, key_size=2048)
        self.client_secret = secrets.token_hex(24)
        self.mcp_resource = None

    def jwks(self):
        numbers = self.signing_key.public_key().public_numbers()
        key = {'kty': 'RSA', 'kid': 'smoke', 'use': 'sig', 'alg': 'RS256'}
        for field, value in (('n', numbers.n), ('e', numbers.e)):
            key[field] = b64url(value.to_bytes((value.bit_length() + 7) // 8, 'big')).decode('ascii')
        return {'keys': [key]}

    @contextmanager
    def serve(self):
        issuer = self

        class MetadataHandler(BaseHTTPRequestHandler):
            def do_GET(self):
                if self.path == '/.well-known/openid-configuration':
                    response = {'issuer': issuer.origin, 'jwks_uri': issuer.origin + '/jwks'}
                elif self.path == '/.well-known/oauth-authorization-server':
                    response = {'issuer': issuer.origin, 'token_endpoint': issuer.origin + '/token',
                                'grant_types_supported': ['client_credentials'],
                                'token_endpoint_auth_methods_supported': ['client_secret_basic'],
                                'scopes_supported': ['mcp:tools']}
                elif self.path == '/jwks':
                    response = issuer.jwks()
                else:
                    self.send_error(404)
                    return

                self.send_json(response)

            def do_POST(self):
                # The independent MCP client must request a token for the advertised resource and scope.
                credentials = base64.b64encode(f'mcp-smoke:{issuer.client_secret}'.encode()).decode()
                if self.path != '/token' or self.headers.get('Authorization') != 'Basic ' + credentials:
                    self.send_error(401)
                    return
                length = int(self.headers.get('Content-Length', '0'))
                form = parse_qs(self.rfile.read(length).decode()) if 0 < length <= 4096 else {}
                if (not issuer.mcp_resource or form.get('resource') != [issuer.mcp_resource]
                        or form.get('scope') != ['mcp:tools'] or form.get('grant_type') != ['client_credentials']):
                    self.send_error(400)
                    return
                token = issuer.token(sub='mcp-smoke', aud=issuer.mcp_resource, scope='mcp:tools')
                self.send_json({'access_token': token, 'token_type': 'Bearer', 'expires_in': 300})

            def send_json(self, response):
                body = json.dumps(response).encode('utf-8')
                self.send_response(200)
                self.send_header('Content-Type', 'application/json')
                self.send_header('Content-Length', str(len(body)))
                self.end_headers()
                self.wfile.write(body)

            def log_message(self, format, *args):
                pass

        with ThreadingHTTPServer(('127.0.0.1', 0), MetadataHandler) as server:
            self.origin = f'http://127.0.0.1:{server.server_port}'
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            try:
                yield self
            finally:
                server.shutdown()
                thread.join(timeout=5)

    def token(self, *, signing_key=None, **overrides):
        now = int(time.time())
        header = {'typ': 'JWT', 'alg': 'RS256', 'kid': 'smoke'}
        claims = {'iss': self.origin, 'aud': self.audience, 'sub': 'user-123',
                  'iat': now, 'exp': now + 300, 'scope': 'greeting:read greeting:write'}
        for claim, value in overrides.items():
            if value is None:
                claims.pop(claim, None)
            else:
                claims[claim] = value
        message = b'.'.join(b64url(json.dumps(part).encode('utf-8')) for part in (header, claims))
        signature = (signing_key or self.signing_key).sign(message, padding.PKCS1v15(), hashes.SHA256())
        return (message + b'.' + b64url(signature)).decode('ascii')


SAMPLE = Path(__file__).resolve().parents[2] / 'examples' / 'http-api.bas'


def cli(runtime):
    return ['dotnet', runtime] if runtime.suffix.lower() == '.dll' else [runtime]


def stage_applications(build, program):
    # Only the entry file travels with the sample, even for a precompiled application.
    app = Path(build) / ('test application' + program.suffix)
    alternate = Path(build) / 'alternate.bas'
    shutil.copyfile(program, app)
    shutil.copyfile(Path(__file__).with_name('alternate.bas'), alternate)
    # Running from another project's directory must not load its ASP.NET settings.
    (Path(build) / 'appsettings.json').write_text('not JSON', encoding='utf-8')
    return app, alternate


def smoke(runtime, program):
    with TemporaryDirectory(prefix='geobasic-http-') as build:
        runtime = Path(runtime).resolve()
        program, alternate = stage_applications(build, program)
        exercise_command(runtime, program)
        exercise_compiled_module(runtime, program)
        exercise_invalid_routes(runtime, build)
        with TestIssuer().serve() as issuer:
            with run_host(runtime, program) as origin:
                exercise_public_routes(origin)
                expect(origin, '/v1/greeting', 503, value={'name': 'Mike'}, token=issuer.token(),
                       case='missing authority and audience fail closed')
            with run_host(runtime, program, issuer, port=0) as origin:
                exercise_authenticated_greeting(origin, issuer)
            with run_host(runtime, alternate, issuer) as origin:
                exercise_alternate(origin, issuer)


def exercise_command(runtime, program):
    def invoke(*args):
        return subprocess.run([*cli(runtime), *args], env=host_environment(program),
                              capture_output=True, text=True, timeout=15)

    assert ' serve ' in invoke('--help').stdout
    help_result = invoke('serve', '--help')
    assert help_result.returncode == 0 and '--port' in help_result.stdout
    for args in [[], ['-'], ['absent.bas'], ['app.txt'], [program, '--port'], [program, '--port', 'bogus'],
                 [program, '--port', '-1'], [program, '--port', '65536'], [program, '--unknown']]:
        result = invoke('serve', *args)
        assert result.returncode == 2 and result.stderr and 'Listening on ' not in result.stdout, (args, result)
    modules = json.loads(invoke('query-modules', '--json').stdout)['modules']
    api, = [item for item in modules if item['name'] == 'HttpApi']
    assert api['kind'] == 'packaged' and not api['error'], api
    invalid = program.parent / 'invalid.blc'
    invalid.write_bytes(b'broken')
    for path in [api['path'], invalid]:
        result = invoke('serve', path)
        assert result.returncode == 2 and 'Cannot load GeoBasic routes.' in result.stderr, result
        assert 'Listening on ' not in result.stdout
    print('PASS serve help, argument validation and packaged HttpApi module')


def exercise_compiled_module(runtime, program):
    def dispatch(method, path, body, **extra):
        request = {'method': method, 'path': path, 'body': json.dumps(body), **extra}
        result = subprocess.run([*cli(runtime), 'run', program], input=json.dumps(request) + '\n',
                                env=host_environment(program), text=True, stdout=subprocess.PIPE, check=True, timeout=15)
        return json.loads(result.stdout)

    routes = dispatch('routes/list', '', {})
    assert routes == {'status': 200, 'body': {'routes': [
        {'method': 'GET', 'path': '/health', 'scope': ''},
        {'method': 'POST', 'path': '/echo', 'scope': ''},
        {'method': 'POST', 'path': '/v1/greeting', 'scope': 'greeting:write'},
    ]}}, routes
    identity = {'subject': 'test', 'scopes': ['greeting:write']}
    greeting = {'name': 'Mike', 'identity': identity}
    assert dispatch('POST', '/v1/greeting', greeting)['status'] == 500
    assert dispatch('tools/list', '/mcp', {}, identity=identity)['status'] == 500
    reply = dispatch('POST', '/v1/greeting', greeting, identity=identity)
    assert reply == {'status': 200, 'body': {'message': 'Hello, Mike!', 'subject': 'test'}}, reply
    print('PASS packaged HttpApi import, route metadata and identity checks inside GeoBasic')


def host_environment(program):
    env = {key: value for key, value in os.environ.items() if not key.upper().startswith('GEOBASIC_HTTP_')}
    env['GEOBASIC_MODULE_STORE'] = str(program.parent.resolve() / 'empty-store')
    env['Kestrel__Endpoints__Ambient__Url'] = 'http://127.0.0.1:0'
    return env


def exercise_invalid_routes(runtime, build):
    # A hand-written handler can bypass the module. Validate its policies before listening.
    program = Path(build) / 'invalid.bas'
    route = {'method': 'GET', 'path': '/identity', 'scope': 'identity:read'}
    reserved = 'Reserved or duplicate HTTP route'
    invalid = 'Invalid HTTP method'
    for routes, error in [
        ([route, {**route, 'path': '/IDENTITY', 'scope': ''}], reserved),
        ([{**route, 'path': '/MCP'}], reserved),
        ([{**route, 'path': '/.well-known/oauth-protected-resource/mcp'}], reserved),
        ([{**route, 'path': '/{name}'}], invalid),
        ([{**route, 'scope': 'one two'}], invalid),
        ([{**route, 'method': 'POST', 'page': True}], 'A page must use GET.'),
        ([{**route, 'page': True}, {**route, 'path': '/_GEOBASIC/updates.js'}], 'Reserved page resource'),
        ([{'method': 'GET', 'path': '/missing-scope'}], invalid),
    ]:
        reply = json.dumps({'status': 200, 'body': {'routes': routes}}).replace('"', '""')
        program.write_text(f'Dim request = ReadLine()\nPrint "{reply}"\n', encoding='utf-8')
        result = subprocess.run([*cli(runtime), 'serve', program], env=host_environment(program),
                                text=True, capture_output=True, timeout=15)
        assert result.returncode == 2 and error in result.stderr, (routes, result)
        assert 'Listening on ' not in result.stdout
    print('PASS rejected duplicate, reserved and invalid routes before listening')


@contextmanager
def run_host(runtime, program, issuer=None, *, public_resource=None, port=None, greeting=None, settings=None):
    env = host_environment(program)
    env.update(settings or {})
    if greeting is not None:
        env['GEOBASIC_HTTP_GREETING'] = greeting
    if issuer:
        env.update({
            'GEOBASIC_HTTP_AUTHORITY': issuer.origin,
            'GEOBASIC_HTTP_AUDIENCE': issuer.audience,
            'GEOBASIC_HTTP_ALLOW_LOOPBACK_AUTHORITY': '1',
        })
    if public_resource:
        env['GEOBASIC_HTTP_MCP_RESOURCE'] = public_resource
    options = [] if port is None else ['--port', str(port)]
    host = subprocess.Popen(
        [*cli(runtime), 'serve', program, *options],
        stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, encoding='utf-8',
        env=env, cwd=program.parent,
    )
    lines = queue.Queue()

    def collect():
        for line in host.stdout:
            lines.put(line.strip())
        lines.put(None)

    threading.Thread(target=collect, daemon=True).start()
    try:
        output = []
        while True:
            line = lines.get(timeout=45)
            if line is None:
                raise AssertionError('\n'.join(output))
            if line.startswith('Listening on '):
                origin = line.removeprefix('Listening on ')
                assert origin.startswith('http://127.0.0.1:'), origin
                break
            output.append(line)

        yield origin
    finally:
        host.terminate()
        try:
            host.wait(timeout=10)
        except subprocess.TimeoutExpired:
            host.kill()
            host.wait()
        host.stdout.close()


def expect(origin, path, status, *, value=None, raw_body=None, token=None,
           content_type='application/json', body=None, case=None, method=None):
    data = json.dumps(value).encode('utf-8') if value is not None else raw_body
    headers = {'Content-Type': content_type}
    if token is not None:
        headers['Authorization'] = 'Bearer ' + token
    request = Request(origin + path, data=data, headers=headers, method=method)
    try:
        response = urlopen(request, timeout=10)
    except HTTPError as error:
        response = error

    label = case or f'{request.get_method()} {path}'
    with response:
        raw_response = response.read()
        assert response.status == status, (label, status, response.status, raw_response)
        if body is not None:
            assert response.headers.get_content_type() == 'application/json', label
            assert json.loads(raw_response) == body, (label, body, raw_response)
        return response.headers


def exercise_public_routes(origin):
    expect(origin, '/health', 200, body={'status': 'ok'})
    echo = {'word': 'Cwmbrân', 'quotes': '"\n'}
    expect(origin, '/echo', 200, value=echo, body=echo)
    expect(origin, '/echo', 415, value=echo, content_type='text/plain')
    expect(origin, '/missing', 404, body={'error': 'Route not found'})
    expect(origin, '/echo', 413, value={'value': 'a' * 66000})
    expect(origin, '/echo', 400, raw_body=b'', body={'error': 'The request body is not valid JSON.'})
    expect(origin, '/echo', 400, raw_body=b'{', body={'error': 'The request body is not valid JSON.'})
    print('PASS loopback GeoBasic HTTP requests and responses')


def exercise_alternate(origin, issuer):
    # The same path has a public POST and a protected GET supplied by a different program.
    expect(origin, '/v1/greeting', 404, value={})
    expect(origin, '/routes/list', 404)
    methods = expect(origin, '/identity', 405, method='DELETE')['Allow']
    assert set(methods.split(', ')) == {'GET', 'POST'}, methods
    expect(origin, '/identity', 200, value={'subject': 'forged'}, body={'caller': ''})
    expect(origin, '/identity', 401)
    expect(origin, '/IDENTITY/', 401)
    denied = expect(origin, '/identity', 403, token=issuer.token())
    assert 'scope="identity:read"' in denied['WWW-Authenticate']
    token = issuer.token(scope='identity:read')
    expect(origin, '/identity', 200, token=token, body={'caller': 'user-123'})
    expect(origin, '/IDENTITY/', 200, token=token, body={'caller': 'user-123'})
    expect(origin, '/overflow', 502, body={'error': 'The GeoBasic handler did not produce a valid response.'})
    expect(origin, '/identity', 200, token=token, body={'caller': 'user-123'})
    print('PASS second GeoBasic router, per-method scopes, identity isolation and output limit recovery')


def exercise_authenticated_greeting(origin, issuer):
    path = '/v1/greeting'
    greeting = {'name': 'Mike'}
    expected = {'message': 'Hello, Mike!', 'subject': 'user-123'}
    valid_token = issuer.token()
    expect(origin, '/health', 200, body={'status': 'ok'})
    expect(origin, '/echo', 200, value=greeting, body=greeting)
    assert expect(origin, path, 405, body={'error': 'Use POST for this endpoint.'}).get('Allow') == 'POST'
    expect(origin, path, 200, value=greeting, token=valid_token, body=expected)
    expect(origin, path, 200, value=greeting, token=issuer.token(scope=None, scp='greeting:write'),
           body=expected, case='scp claim grants the required scope')
    expect(origin, path, 200, token=valid_token, body=expected,
           value={**greeting, 'subject': 'imposter', 'identity': {'subject': 'imposter'}},
           case='request body cannot replace the verified subject')

    untrusted_key = rsa.generate_private_key(public_exponent=65537, key_size=2048)
    invalid_tokens = {
        'missing token': None,
        'malformed token': 'not-a-jwt',
        'wrong signing key': issuer.token(signing_key=untrusted_key),
        'wrong issuer': issuer.token(iss='https://untrusted.example.test'),
        'wrong audience': issuer.token(aud='https://other-api.example.test'),
        'audience with a trailing slash': issuer.token(aud=issuer.audience + '/'),
        'missing expiry': issuer.token(exp=None),
        'expired token': issuer.token(exp=int(time.time()) - 3600),
        'missing subject': issuer.token(sub=None),
        'numeric subject': issuer.token(sub=42),
    }
    for case, token in invalid_tokens.items():
        headers = expect(origin, path, 401, value=greeting, token=token, case=case)
        challenge = headers.get('WWW-Authenticate', '')
        assert challenge.split(' ', 1)[0].lower() == 'bearer', (case, challenge)

    expect(origin, '/V1/GREETING/', 401, value=greeting,
           case='case and trailing slash route still requires authentication')

    for scope in (None, 'greeting:read', 'greeting:write-extra'):
        headers = expect(origin, path, 403, value=greeting, token=issuer.token(scope=scope),
                         case=f'insufficient scope: {scope!r}')
        challenge = headers.get('WWW-Authenticate', '')
        assert challenge.lower().startswith('bearer ') and 'error="insufficient_scope"' in challenge, challenge

    expect(origin, path, 415, value=greeting, token=valid_token, content_type='text/plain')
    for data in (b'{invalid', b'null', b'[]', b'{}', b'{"name": false}', b'{"name": "  "}'):
        expect(origin, path, 400, raw_body=data, token=valid_token, case=f'invalid JSON greeting {data!r}')
    expect(origin, path, 413, value={'name': 'x' * 66000}, token=valid_token)
    print('PASS authenticated greeting, JWT validation, scope enforcement and request limits')


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--runtime', required=True, help='Path to the geobasic executable or DLL')
    parser.add_argument('--program', type=Path, default=SAMPLE)
    args = parser.parse_args()
    smoke(args.runtime, args.program.resolve())
