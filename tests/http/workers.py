"""Black-box checks for the lifetime and isolation of HTTP application workers."""
import argparse
from concurrent.futures import ThreadPoolExecutor
from http.client import HTTPConnection
import json
import os
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
import time
from urllib.parse import urlsplit

from smoke import TestIssuer, cli, host_environment, run_host


# A test-only subprocess reports its BASIC parent's PID. No worker diagnostics are exposed by serve.
HELPER = """from pathlib import Path
import os, sys, time
print(os.getppid())
mode = sys.argv[1]
if mode in ('malformed', 'throw', 'exit'):
    with open(mode + '.calls', 'a') as calls:
        calls.write('x')
if mode.startswith('hold'):
    Path(mode + '.tmp').write_text(f'{os.getppid()} {os.getpid()}')
    Path(mode + '.tmp').rename(mode)
    for _ in range(600):
        if Path(mode + '.release').exists():
            break
        time.sleep(.05)
"""

APP = '''Import HttpApi

Function Probe(input As JsonValue, subject As String) As JsonValue
    Dim mode = JsonString(JsonGet(input, "mode"))
    Dim args = New String[2]
    args[0] = "helper.py"
    args[1] = mode
    Dim result = RunProgram("@PYTHON@", args)
    Dim pid = ToInt(Trim(result.Output))
    If mode = "throw" Then
        Throw "Private application error"
    ElseIf mode = "malformed" Then
        Print "not a response"
    ElseIf mode = "exit" Then
        SetExitCode(7)
    End If
    Dim extra = False
    Try
        Dim line = ReadLine()
        extra = True
    Catch problem
        extra = False
    End Try
    Dim prior = Environment("GB_PROBE_PRIOR", "fresh")
    SetEnvironment("GB_PROBE_PRIOR", subject)
    Dim reply = JsonSet(JsonObject(), "subject", JsonFromString(subject))
    reply = JsonSet(reply, "pid", JsonFromInt(pid))
    reply = JsonSet(reply, "prior", JsonFromString(prior))
    reply = JsonSet(reply, "extra", JsonFromBool(extra))
    Return HttpApi.Response(200, JsonSet(reply, "mode", JsonFromString(mode)))
End Function

Dim app = New HttpApi.Router()
app.MapProtected("POST", "/probe", "probe:read", AddressOf Probe As HttpApi.Handler)
Print JsonText(app.Dispatch(ParseJson(ReadLine())))
'''


def wait_for(path, limit=6):
    deadline = time.monotonic() + limit
    denied = None
    while time.monotonic() < deadline:
        try:
            return tuple(map(int, path.read_text().split()))
        except FileNotFoundError:
            pass
        except PermissionError as error:
            # On Windows the renamed marker can be visible while still locked.
            if os.name != 'nt':
                raise
            denied = error
        time.sleep(.025)
    if denied is not None:
        raise denied
    raise AssertionError(f'Worker did not create {path.name}')


def wait_for_exit(pid):
    if os.name == 'nt':
        import _winapi
        try:
            handle = _winapi.OpenProcess(_winapi.SYNCHRONIZE, False, pid)
        except OSError as error:
            if error.winerror == 87:  # The process no longer exists.
                return
            raise
        try:
            if _winapi.WaitForSingleObject(handle, 3000) == _winapi.WAIT_OBJECT_0:
                return
        finally:
            _winapi.CloseHandle(handle)
    else:
        deadline = time.monotonic() + 3
        while time.monotonic() < deadline:
            try:
                os.kill(pid, 0)
            except ProcessLookupError:
                return
            time.sleep(.025)
    raise AssertionError(f'Process {pid} survived cancellation or host shutdown')


def exercise(runtime, program, issuer):
    directory = program.parent
    with run_host(runtime, program, issuer) as origin:
        def send(mode, who='alice'):
            connection = HTTPConnection(urlsplit(origin).netloc, timeout=15)
            connection.request('POST', '/probe', json.dumps({'mode': mode}), {
                'Authorization': 'Bearer ' + issuer.token(sub=who, scope='probe:read'),
                'Content-Type': 'application/json'})
            return connection

        def invoke(mode, who='alice', expected=200):
            connection = send(mode, who)
            try:
                response = connection.getresponse()
                data = json.loads(response.read())
                assert response.status == expected, (mode, response.status, data)
                if expected != 200:
                    assert 'Private application error' not in str(data)
                    return
                pid = data.pop('pid')
                assert data == {'prior': 'fresh', 'subject': who, 'extra': False, 'mode': mode}, data
                return pid
            finally:
                connection.close()

        first = invoke('first')
        assert invoke('second', 'bob') == first, 'sequential requests must reuse a worker'
        print(f'PASS {program.suffix} process reuse, distinct identities, environment and input EOF')

        # Every replacement must use the same linked application as routes/list.
        program.unlink()
        for failure in ('malformed', 'throw', 'exit'):
            invoke(failure, expected=502)
            assert (directory / f'{failure}.calls').read_text() == 'x', 'failed requests must not be replayed'
            wait_for_exit(first)
            next_pid = invoke('recovered')
            assert next_pid != first, failure
            first = next_pid
        print('PASS request failures discard the worker and retain the application snapshot')

        with ThreadPoolExecutor(max_workers=4) as pool:
            try:
                holds = [pool.submit(invoke, f'hold{i}', f'caller{i}') for i in range(4)]
                pids = [wait_for(directory / f'hold{i}')[0] for i in range(4)]
                assert len(set(pids)) == 4
                invoke('busy', expected=503)
            finally:
                for i in range(4):
                    (directory / f'hold{i}.release').touch()
            assert [job.result() for job in holds] == pids
        assert invoke('after-load') in pids
        print('PASS four independent concurrent executions, back pressure and recovery')

        start = time.monotonic()
        with ThreadPoolExecutor(max_workers=1) as pool:
            blocked = pool.submit(invoke, 'hold-timeout', expected=504)
            stuck, child = wait_for(directory / 'hold-timeout')
            assert invoke('while-blocked') != stuck
            blocked.result()
        elapsed = time.monotonic() - start
        assert 9 <= elapsed < 14, elapsed
        wait_for_exit(stuck)
        wait_for_exit(child)
        assert invoke('after-timeout') != stuck
        print('PASS HTTP deadline and recovery after terminating a blocked process tree')

        disconnected = send('hold-disconnect')
        abandoned, child = wait_for(directory / 'hold-disconnect')
        disconnected.close()
        # Closing the client socket precedes the server noticing the disconnect.
        wait_for_exit(abandoned)
        wait_for_exit(child)
        # The other slots must still work, and the cancelled request must release its slot.
        with ThreadPoolExecutor(max_workers=4) as pool:
            try:
                jobs = []
                active = set()
                for i in range(4):
                    jobs.append(pool.submit(invoke, f'hold-again{i}'))
                    active.add(wait_for(directory / f'hold-again{i}')[0])
                assert len(active) == 4 and abandoned not in active
            finally:
                for i in range(4):
                    (directory / f'hold-again{i}.release').touch()
            assert {job.result() for job in jobs} == active
        print('PASS disconnected client releases its worker without affecting the other slots')
    for pid in active:
        wait_for_exit(pid)
    print('PASS host shutdown releases the idle workers')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--runtime', type=Path, required=True)
    args = parser.parse_args()
    runtime = args.runtime.resolve(strict=True)
    with TestIssuer().serve() as issuer:
        for compiled in (False, True):
            with TemporaryDirectory(prefix='geobasic-workers-') as tmp:
                source = Path(tmp) / 'workers.bas'
                source.write_text(APP.replace('@PYTHON@', sys._base_executable.replace('"', '""')), encoding='utf-8')
                (source.parent / 'helper.py').write_text(HELPER, encoding='utf-8')
                program = source
                if compiled:
                    program = source.with_suffix('.blc')
                    subprocess.run([*cli(runtime), 'compile', source, program], check=True, env=host_environment(source))
                    source.unlink()
                exercise(runtime, program, issuer)


if __name__ == '__main__':
    main()
