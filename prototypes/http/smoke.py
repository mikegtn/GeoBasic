"""Exercises the loopback HTTP prototype with a real GeoBasic handler."""
import argparse
import json
import os
from pathlib import Path
import queue
import subprocess
from tempfile import TemporaryDirectory
import threading
from urllib.error import HTTPError
from urllib.request import Request, urlopen


def smoke(runtime):
    root = Path(__file__).resolve().parent
    with TemporaryDirectory(prefix='geobasic-http-') as build:
        subprocess.run(['dotnet', 'build', str(root / 'GeoBasic.HttpPrototype.csproj'),
                        '-o', build, '--artifacts-path', str(Path(build) / 'artifacts')], check=True)
        sample = (root / 'api.bas').read_text(encoding='utf-8-sig')
        fixture = Path(build) / 'fixture.bas'
        fixture.write_text(sample.replace('    Case Else', """    Case "GET /overflow"
        For item As Integer = 1 To 10000
            Print "Simulated handler diagnostics that exceed the output limit."
        Next item
    Case Else"""), encoding='utf-8')
        exercise(Path(build) / 'GeoBasic.HttpPrototype.dll', Path(runtime).resolve(), fixture)


def exercise(host_dll, runtime, program):
    host = subprocess.Popen(
        ['dotnet', str(host_dll), str(runtime), str(program)],
        stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, encoding='utf-8',
        env={**os.environ, 'Kestrel__Endpoints__Ambient__Url': 'http://127.0.0.1:0'},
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

        def call(path, value=None):
            data = None if value is None else json.dumps(value).encode('utf-8')
            request = Request(origin + path, data=data, headers={'Content-Type': 'application/json'})
            try:
                with urlopen(request, timeout=10) as response:
                    assert response.headers.get_content_type() == 'application/json'
                    return response.status, json.load(response)
            except HTTPError as error:
                with error:
                    return error.code, json.load(error)

        assert call('/health') == (200, {'status': 'ok'})
        assert call('/echo', {'word': 'Cwmbrân', 'quotes': '"\n'}) == (200, {'word': 'Cwmbrân', 'quotes': '"\n'})
        assert call('/missing') == (404, {'error': 'Route not found'})
        assert call('/echo', {'value': 'a' * 66000})[0] == 413
        assert call('/overflow') == (502, {'error': 'The GeoBasic handler did not produce a valid response.'})
        assert call('/health') == (200, {'status': 'ok'})
        print('PASS loopback GeoBasic HTTP requests and responses')
    finally:
        host.terminate()
        host.wait(timeout=10)


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--runtime', required=True, help='Path to the geobasic executable or DLL')
    smoke(parser.parse_args().runtime)
