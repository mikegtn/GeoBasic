"""Run the HTTP release checks against both commands from one distribution."""
import argparse
from importlib.metadata import version
import os
from pathlib import Path
import platform
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory

from smoke import SAMPLE, cli, host_environment


HERE = Path(__file__).resolve().parent


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--directory', type=Path, required=True, help='Extracted portable or VSIX runtime directory')
    parser.add_argument('--rid', required=True, choices=('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64',
                                                        'osx-x64', 'osx-arm64', 'vsix'))
    args = parser.parse_args()
    if not __debug__ or os.environ.get('PYTHONOPTIMIZE'):
        parser.error('The conformance tests require Python assertions')
    directory = args.directory.resolve(strict=True)
    systems = {'win': 'Windows', 'linux': 'Linux', 'osx': 'Darwin'}
    if args.rid != 'vsix' and platform.system() != systems[args.rid.split('-')[0]]:
        parser.error('Run this suite on the target operating system')
    extension = '.dll' if args.rid == 'vsix' else '.exe' if os.name == 'nt' else ''
    print(f'{args.rid} on {platform.system()} {platform.machine()}, Python {platform.python_version()}, MCP {version("mcp")}')
    for module in ('HttpApi', 'Xml', 'Data'):
        if not (directory / 'modules' / f'{module}.blc').is_file():
            raise SystemExit(f'The distribution is missing modules/{module}.blc')

    failures = []
    with TemporaryDirectory(prefix='GeoBasic HTTP release ') as tmp:
        source = Path(tmp) / SAMPLE.name
        shutil.copyfile(SAMPLE, source)
        outputs = []
        for name, identity in [('geobasic', 'GeoBasic (self-hosted)'), ('geobasic-cs', 'C# (reference)')]:
            runtime = (directory / (name + extension)).resolve(strict=True)
            if args.rid != 'vsix':
                subprocess.run([sys.executable, HERE.parent / 'native_bundle_conformance.py',
                                '--runtime', runtime, '--rid', args.rid], check=True)
            env = host_environment(source)
            help_text = subprocess.check_output([*cli(runtime), '--help'], env=env, text=True, timeout=30)
            assert f'Compiler: {identity}' in help_text.splitlines(), help_text
            output = source.with_name(name + '.blc')
            subprocess.run([*cli(runtime), 'compile', source, output], check=True, env=env, timeout=90)
            outputs.append((runtime, output))
        assert outputs[0][1].read_bytes() == outputs[1][1].read_bytes(), 'Compiler output differs'
        source.unlink()
        print('PASS both compiler identities and identical linked HttpApi applications')

        # Each suite starts isolated hosts. Keep the other results if a suite fails.
        for runtime, output in outputs:
            cases = [('workers', 'both', [])]
            for compiled in (False, True):
                option = ['--program', output] if compiled else []
                kind = 'bytecode' if compiled else 'source'
                cases.extend([('smoke', kind, option), ('mcp_smoke', kind, option),
                              ('pages', kind, ['--compiled'] if compiled else []),
                              ('hardening', kind, ['--compiled'] if compiled else [])])
            for suite, kind, extra in cases:
                label = f'{runtime.name} {suite} {kind}'
                print(f'Running {label}', flush=True)
                try:
                    subprocess.run([sys.executable, '-B', '-u', HERE / (suite + '.py'), '--runtime', runtime,
                                    *extra], check=True, timeout=240)
                except (subprocess.CalledProcessError, subprocess.TimeoutExpired) as error:
                    print(f'FAIL {label} ({error})', file=sys.stderr, flush=True)
                    failures.append(label)
    if failures:
        raise SystemExit('Failed checks: ' + ', '.join(failures))
    print(f'PASS {args.rid} HTTP, HTML pages and MCP with both commands, source and bytecode')


if __name__ == '__main__':
    main()
