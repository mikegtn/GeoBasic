"""Exercises the loopback HTTP prototype and bearer authentication with GeoBasic."""
import argparse
import base64
from contextlib import contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import queue
import secrets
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


def build_host(build):
    root = Path(__file__).resolve().parent
    subprocess.run(['dotnet', 'build', str(root / 'GeoBasic.HttpPrototype.csproj'),
                    '-o', build, '--artifacts-path', str(Path(build) / 'artifacts')], check=True)
    return Path(build) / 'GeoBasic.HttpPrototype.dll'


def smoke(runtime):
    root = Path(__file__).resolve().parent
    with TemporaryDirectory(prefix='geobasic-http-') as build:
        host_dll = build_host(build)
        sample = (root / 'api.bas').read_text(encoding='utf-8-sig')
        fixture = Path(build) / 'fixture.bas'
        fixture.write_text(sample.replace('    Case Else', """    Case "GET /overflow"
        For item As Integer = 1 To 10000
            Print "Simulated handler diagnostics that exceed the output limit."
        Next item
    Case Else"""), encoding='utf-8')
        runtime = Path(runtime).resolve()
        with TestIssuer().serve() as issuer:
            with run_host(host_dll, runtime, fixture) as origin:
                exercise_public_routes(origin)
                expect(origin, '/v1/greeting', 503, value={'name': 'Mike'}, token=issuer.token(),
                       case='missing authority and audience fail closed')
            with run_host(host_dll, runtime, fixture, issuer) as origin:
                exercise_authenticated_greeting(origin, issuer)


@contextmanager
def run_host(host_dll, runtime, program, issuer=None, *, public_resource=None):
    env = {key: value for key, value in os.environ.items() if not key.upper().startswith('GEOBASIC_HTTP_')}
    env['Kestrel__Endpoints__Ambient__Url'] = 'http://127.0.0.1:0'
    if issuer:
        env.update({
            'GEOBASIC_HTTP_AUTHORITY': issuer.origin,
            'GEOBASIC_HTTP_AUDIENCE': issuer.audience,
            'GEOBASIC_HTTP_ALLOW_LOOPBACK_AUTHORITY': '1',
        })
    if public_resource:
        env['GEOBASIC_HTTP_MCP_RESOURCE'] = public_resource
    host = subprocess.Popen(
        ['dotnet', str(host_dll), str(runtime), str(program)],
        stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, encoding='utf-8',
        env=env,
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
           content_type='application/json', body=None, case=None):
    data = json.dumps(value).encode('utf-8') if value is not None else raw_body
    headers = {'Content-Type': content_type}
    if token is not None:
        headers['Authorization'] = 'Bearer ' + token
    request = Request(origin + path, data=data, headers=headers)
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
    expect(origin, '/missing', 404, body={'error': 'Route not found'})
    expect(origin, '/echo', 413, value={'value': 'a' * 66000})
    expect(origin, '/overflow', 502, body={'error': 'The GeoBasic handler did not produce a valid response.'})
    expect(origin, '/health', 200, body={'status': 'ok'})
    print('PASS loopback GeoBasic HTTP requests and responses')


def exercise_authenticated_greeting(origin, issuer):
    path = '/v1/greeting'
    greeting = {'name': 'Mike'}
    expected = {'message': 'Hello, Mike!', 'subject': 'user-123'}
    valid_token = issuer.token()
    expect(origin, '/health', 200, body={'status': 'ok'})
    expect(origin, '/echo', 200, value=greeting, body=greeting)
    assert expect(origin, path, 405).get('Allow') == 'POST'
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
    smoke(parser.parse_args().runtime)
