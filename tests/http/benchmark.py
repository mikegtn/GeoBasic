"""Compare two serve builds on the same source and linked bytecode over loopback."""
import argparse
from http.client import HTTPConnection
import json
import math
from pathlib import Path
import shutil
import statistics
import subprocess
from tempfile import TemporaryDirectory
from time import perf_counter
from urllib.parse import urlsplit

from smoke import SAMPLE, TestIssuer, cli, host_environment, run_host


def measure(runtime, program, issuer, samples):
    start = perf_counter()
    with run_host(runtime, program, issuer) as origin:
        ready = (perf_counter() - start) * 1000
        connection = HTTPConnection(urlsplit(origin).netloc, timeout=15)
        greeting = {'message': 'Hello, Mike!', 'subject': 'user-123'}
        mcp_token = issuer.token(aud=origin + '/mcp', scope='mcp:tools')
        cases = [
            ('GET', '/health', None, {}, {'status': 'ok'}),
            ('POST', '/v1/greeting', '{"name":"Mike"}',
             {'Content-Type': 'application/json', 'Authorization': 'Bearer ' + issuer.token()}, greeting),
            ('POST', '/mcp', json.dumps({'jsonrpc': '2.0', 'id': 1, 'method': 'tools/call',
                                         'params': {'name': 'greet', 'arguments': {'name': 'Mike'}}}),
             {'Content-Type': 'application/json', 'Authorization': 'Bearer ' + mcp_token,
              'Accept': 'application/json, text/event-stream', 'MCP-Protocol-Version': '2025-11-25'}, greeting),
        ]
        elapsed = {path: [] for _, path, *_ in cases}
        try:
            # Use one connection. Separate the first application and issuer lookup from steady state.
            for _ in range(samples + 1):
                for method, path, body, headers, expected in cases:
                    start = perf_counter()
                    connection.request(method, path, body, headers)
                    response = connection.getresponse()
                    data = response.read()
                    elapsed[path].append((perf_counter() - start) * 1000)
                    if response.status != 200:
                        raise AssertionError((path, response.status, data))
                    if path == '/mcp':
                        message, = [json.loads(line[5:]) for line in data.splitlines() if line.startswith(b'data:')]
                        assert message['id'] == 1 and not message['result'].get('isError'), message
                        actual = message['result']['structuredContent']
                    else:
                        actual = json.loads(data)
                    if actual != expected:
                        raise AssertionError((path, actual))
        finally:
            connection.close()
    print(f'{program.suffix} {runtime} ready in {ready:.1f} ms', flush=True)
    for path, (first, *times) in elapsed.items():
        print(f'  {path} first {first:.2f} ms, median {statistics.median(times):.2f} ms, '
              f'p95 {sorted(times)[math.ceil(samples * .95) - 1]:.2f} ms', flush=True)
    return {path: statistics.median(times[1:]) for path, times in elapsed.items()}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--baseline', type=Path, required=True)
    parser.add_argument('--runtime', type=Path, required=True)
    parser.add_argument('--samples', type=int, default=20)
    args = parser.parse_args()
    if args.samples < 1:
        parser.error('--samples must be positive')
    baseline = args.baseline.resolve(strict=True)
    candidate = args.runtime.resolve(strict=True)
    print(f'{args.samples} measured requests per endpoint after one warm-up each')
    with TemporaryDirectory(prefix='geobasic-benchmark-') as tmp, TestIssuer().serve() as issuer:
        source = Path(tmp) / 'http-api.bas'
        shutil.copyfile(SAMPLE, source)
        compiled = source.with_suffix('.blc')
        subprocess.run([*cli(baseline), 'compile', source, compiled], check=True, env=host_environment(source))
        for program in (source, compiled):
            before = measure(baseline, program, issuer, args.samples)
            after = measure(candidate, program, issuer, args.samples)
            for path in before:
                print(f'{program.suffix} {path} median speed-up {before[path] / after[path]:.1f}x')


if __name__ == '__main__':
    main()
