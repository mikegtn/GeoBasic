#!/usr/bin/env python3
"""Builds the GeoBasic module repository website from the modules folder.

Each module is a folder named after the module:

    modules/Railway/Railway.bas    the module's source
    modules/Railway/module.json    {"version": "1.0.0", "description": "One sentence."}
    modules/Railway/module.sig     the publisher's signature

The build stops with an explanation if a module could not be installed from the finished site. See README.md.
"""
import argparse
import base64
import binascii
import contextlib
import hashlib
import html
import http.server
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import threading
from concurrent.futures import ThreadPoolExecutor
from functools import partial
from pathlib import Path

HERE = Path(__file__).resolve().parent
ASSETS = ('site.css', 'search.js')
CATALOGUE_FORMAT = 1
SOURCE_LIMIT = 4 * 1024 * 1024
VERSION = re.compile(r'(0|[1-9][0-9]{0,5})(\.(0|[1-9][0-9]{0,5})){2}')
MODULE_NAME = re.compile(r'[^\W\d]\w*')


class BuildError(Exception):
    """A problem in the modules folder that its publisher can fix."""


class Runtime:
    """One GeoBasic command, with its own empty module store."""

    def __init__(self, command, store):
        self.command = ['dotnet', command] if command.endswith('.dll') else [command]
        self.environment = {**os.environ, 'GEOBASIC_MODULE_STORE': str(store)}
        self.environment.pop('GEOBASIC_MODULE_REPOSITORY', None)

    def run(self, *arguments, **environment):
        result = subprocess.run([*self.command, *map(str, arguments)], capture_output=True, encoding='utf-8',
                                env={**self.environment, **environment})
        if result.returncode != 0:
            raise BuildError((result.stderr or result.stdout).strip().removeprefix('error: '))
        return result.stdout


def version_key(version):
    return tuple(map(int, version.split('.')))


def read_details(name, text):
    """Returns the version and description from module.json."""
    try:
        details = json.loads(text)
    except ValueError as error:
        raise BuildError(f'{name}: module.json is not valid JSON: {error}') from error
    if not isinstance(details, dict) or set(details) != {'version', 'description'}:
        raise BuildError(f'{name}: module.json needs exactly two members, "version" and "description".')
    version, description = details['version'], details['description']
    if not isinstance(version, str) or not VERSION.fullmatch(version):
        raise BuildError(f'{name}: the version must have three numbers, such as "1.0.0".')
    if not isinstance(description, str) or not 1 <= len(description) <= 200 or not description.isprintable() \
            or description != description.strip():
        raise BuildError(f'{name}: the description must be one line of 1 to 200 characters.')
    return version, description


def read_signature(name, text):
    """Returns the signature. GeoBasic checks that it is genuine when the finished site is tested."""
    try:
        if len(base64.b64decode(text.strip(), validate=True)) == 64:
            return text.strip()
    except binascii.Error:
        pass
    raise BuildError(f'{name}: module.sig is damaged. The publisher needs to sign the module again.')


def read_modules(folder):
    modules = {}
    names = {}
    for path in sorted(folder.iterdir()):
        if not path.is_dir() or path.name.startswith('.'):
            continue
        name = path.name
        if not MODULE_NAME.fullmatch(name):
            raise BuildError(f"'{name}' is not a module name.")
        if name.casefold() in names:
            raise BuildError(f"'{name}' and '{names[name.casefold()]}' differ only in case.")
        names[name.casefold()] = name
        files = {entry.name for entry in path.iterdir()}
        if files - {'module.sig'} != {f'{name}.bas', 'module.json'}:
            raise BuildError(f'{name}: the folder must contain only {name}.bas, module.json and module.sig.')
        if 'module.sig' not in files:
            raise BuildError(f'{name}: the module is not signed. The publisher needs to sign it.')
        signature = read_signature(name, (path / 'module.sig').read_text(encoding='ascii', errors='replace'))
        source = (path / f'{name}.bas').read_bytes()
        if not 0 < len(source) <= SOURCE_LIMIT:
            raise BuildError(f'{name}: the source must be between 1 byte and 4 MB.')
        version, description = read_details(name, (path / 'module.json').read_text(encoding='utf-8'))
        modules[name] = {'name': name, 'version': version, 'description': description, 'content': source,
                         'signature': signature}
    return modules


def check_versions(modules, folder, reference):
    """Requires a higher version for each source that differs from the one at a Git commit."""
    def git(*arguments):
        return subprocess.run(['git', '-C', str(folder), *arguments], capture_output=True)

    if git('rev-parse', '--verify', '--quiet', reference + '^{commit}').returncode != 0:
        raise BuildError(f"Git has no commit named '{reference}'.")
    for name, module in modules.items():
        # Compare Git's own copy of both files, because a checkout can change line endings.
        previous = git('show', f'{reference}:./{name}/module.json')
        if previous.returncode != 0:
            continue
        old_version, _ = read_details(name, previous.stdout.decode('utf-8'))
        changed = git('diff', '--quiet', reference, '--', f'./{name}/{name}.bas').returncode != 0
        if version_key(module['version']) < version_key(old_version):
            raise BuildError(f"{name}: version {module['version']} is lower than the published version {old_version}.")
        if changed and module['version'] == old_version:
            raise BuildError(f'{name}: the source has changed, so version {old_version} must be raised in module.json. '
                             'Otherwise search-updates cannot offer the change.')


def inspect(modules, runtime, workspace, jobs):
    """Reads each module's imports and declarations by compiling all sources together."""
    names = {name.casefold(): name for name in modules}
    bundled = {entry['name'].casefold() for entry in json.loads(runtime.run('query-modules', '--json'))['modules']
               if entry['kind'] == 'bundled'}
    for name, module in modules.items():
        if name.casefold() in bundled:
            raise BuildError(f"{name}: this name belongs to a module that is part of GeoBasic.")
        (workspace / f'{name}.bas').write_bytes(module['content'])
    # Compile against one immutable source tree. Otherwise a worker could see a sibling's
    # .blc in preference to its .bas depending on when the sibling finished.
    compiled = workspace / 'compiled'
    compiled.mkdir()

    def compile_module(name):
        try:
            runtime.run('compile', workspace / f'{name}.bas', compiled / f'{name}.blc')
        except BuildError as error:
            raise BuildError(f'{name}: {str(error).replace(str(workspace) + os.sep, "")}') from error

    if jobs > 1 and len(modules) > 1:
        with ThreadPoolExecutor(max_workers=min(jobs, len(modules))) as pool:
            # Read results in catalogue order, including diagnostics.
            for _ in pool.map(compile_module, modules):
                pass
    else:
        for name in modules:
            compile_module(name)

    for name in modules:
        (compiled / f'{name}.blc').replace(workspace / f'{name}.blc')
    for name, module in modules.items():
        # The other compiled modules are alongside, so the runtime can resolve every import.
        symbols = json.loads(runtime.run('symbols', workspace / f'{name}.blc'))
        if symbols['name'] != name:
            raise BuildError(f"{name}: the source declares the module '{symbols['name']}'.")
        imports = []
        for entry in symbols['imports']:
            if 'path' in entry:
                raise BuildError(f"{name}: Import \"{entry['path']}\" names a file. Import modules by name instead.")
            if entry['name'].casefold() not in bundled:
                imports.append(names[entry['name'].casefold()])
        module['imports'] = list(dict.fromkeys(imports))
        module['declarations'] = symbols['declarations']


def install_order(modules, names):
    """Lists modules with each one after the modules it imports. The compiler has already rejected cycles."""
    order = []

    def visit(name):
        if name not in order:
            for dependency in modules[name]['imports']:
                visit(dependency)
            order.append(name)

    for name in names:
        visit(name)
    return order


def catalogue(modules, language_version):
    return {
        'format': CATALOGUE_FORMAT,
        'modules': [{
            'name': name,
            'version': module['version'],
            'description': module['description'],
            'geoBasic': language_version,
            'source': f"{name}/{module['version']}/{name}.bas",
            'size': len(module['content']),
            'sha256': hashlib.sha256(module['content']).hexdigest(),
            'signature': module['signature'],
            'dependencies': [{'name': dependency, 'version': modules[dependency]['version']}
                             for dependency in module['imports']],
        } for name, module in modules.items()],
    }


# Website -----------------------------------------------------------------------------------------------------------

def page(title, body, root='', script=False):
    scripts = f'<script src="{root}search.js" defer></script>\n' if script else ''
    return f'''<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'self'; script-src 'self'; form-action 'self'; base-uri 'none'">
<title>{html.escape(title)}</title>
<link rel="stylesheet" href="{root}site.css">
{scripts}</head>
<body>
<div class="listing">
{body}
<footer><p><a href="https://github.com/mikegtn/GeoBasic">GeoBasic on GitHub</a>
<a href="https://github.com/mikegtn/GeoBasic/releases">Install GeoBasic</a>
<a href="https://github.com/mikegtn/GeoBasic/issues">Report a problem with a module</a></p></footer>
</div>
</body>
</html>
'''


def home_page(modules):
    rows = ''.join(f'''<li><a href="{html.escape(name)}/">{html.escape(name)}</a>
<span class="version">{module['version']}</span>
<span class="description">{html.escape(module['description'])}</span></li>
''' for name, module in modules.items())
    listing = f'''<ul class="bars modules" id="modules">
{rows}</ul>
<p id="none" hidden>No module matches. Try part of the name, or use * for any characters and ? for one.</p>''' if modules \
        else '<p class="empty">No modules have been published yet.</p>'
    return page('GeoBasic modules', f'''<header>
<h1>GeoBasic modules</h1>
<p>Search here or from the command line. When you install a module, GeoBasic checks its publisher's signature and
compiles it with your version of the language.</p>
<form id="search" role="search">
<label for="name">geobasic search-module</label>
<input id="name" name="name" type="search" placeholder="*" autocomplete="off" autocapitalize="off" spellcheck="false" maxlength="128">
</form>
</header>
<main>
{listing}
</main>''', script=True)


def type_parameters(symbol):
    names = symbol.get('typeParameters') or []
    return f"(Of {', '.join(names)})" if names else ''


def signature(symbol):
    """Writes a declaration as it would appear in GeoBasic source."""
    name, kind, type_name = symbol['name'], symbol['kind'], symbol['type']
    if kind == 'routine':
        text = f"{'Function' if type_name else 'Sub'} {name}{type_parameters(symbol)}({', '.join(symbol.get('parameters') or [])})"
        text += f' As {type_name}' if type_name else ''
        return f'Abstract {text}' if symbol.get('abstract') else text
    if kind == 'property':
        return f"{'ReadOnly ' if symbol.get('readOnly') else ''}Property {name} As {type_name}"
    if kind == 'field':
        return f'{name} As {type_name}'
    if kind == 'enumMember':
        return f"{name} = {symbol['value']}"
    text = f"{ {'class': 'Class', 'interface': 'Interface', 'type': 'Type', 'enum': 'Enum'}[kind]} {name}{type_parameters(symbol)}"
    return f'Abstract {text}' if symbol.get('abstract') else text


def declaration_lines(symbols, depth=0):
    for symbol in symbols:
        if symbol.get('access') in ('private', 'protected'):
            continue
        yield depth, signature(symbol)
        yield from declaration_lines(symbol.get('members') or [], depth + 1)


def module_page(modules, entry):
    name = entry['name']
    module = modules[name]
    commands = [f'geobasic install-module {item}' for item in install_order(modules, [name])]
    needs = ''
    if module['imports']:
        links = ', '.join(f'<a href="../{html.escape(item)}/">{html.escape(item)}</a>' for item in module['imports'])
        needs = f'<p>{html.escape(name)} imports {links}. Skip the command for any module that you already have.</p>'
    declarations = ''.join(f'<li class="depth-{depth}">{html.escape(text)}</li>\n'
                           for depth, text in declaration_lines(module['declarations']))
    return page(f'{name}, GeoBasic modules', f'''<header>
<p><a href="../">All modules</a></p>
<h1 class="name">{html.escape(name)}</h1>
<p>{html.escape(module['description'])}</p>
</header>
<main>
<h2>Install</h2>
<pre>{html.escape(chr(10).join(commands))}</pre>
{needs}
<p>Then start your program with <code>Import {html.escape(name)}</code>.</p>
<h2>Declarations</h2>
<ul class="bars declarations">
{declarations}</ul>
<h2>This version</h2>
<dl>
<dt>Version</dt><dd>{module['version']}</dd>
<dt>Checked with</dt><dd>GeoBasic {entry['geoBasic']}</dd>
<dt>Source</dt><dd><a href="{module['version']}/{html.escape(name)}.bas">{html.escape(name)}.bas</a>, {entry['size']:,} bytes</dd>
<dt>SHA-256</dt><dd class="digest">{entry['sha256']}</dd>
</dl>
</main>''', root='../')


def write_site(modules, index, output):
    for asset in ASSETS:
        shutil.copyfile(HERE / asset, output / asset)
    (output / 'modules.json').write_text(json.dumps(index, ensure_ascii=False, indent=1) + '\n', encoding='utf-8')
    (output / 'index.html').write_text(home_page(modules), encoding='utf-8')
    (output / '404.html').write_text(page('Page not found, GeoBasic modules', '''<header>
<h1>Page not found</h1>
<p>The module may have a new version or have been withdrawn. <a href="/">See all modules</a>.</p>
</header>''', root='/'), encoding='utf-8')
    for entry in index['modules']:
        source = output / entry['source']
        source.parent.mkdir(parents=True)
        source.write_bytes(modules[entry['name']]['content'])
        (output / entry['name'] / 'index.html').write_text(module_page(modules, entry), encoding='utf-8')


# Verification ------------------------------------------------------------------------------------------------------

class QuietHandler(http.server.SimpleHTTPRequestHandler):
    def log_message(self, *arguments):
        pass


@contextlib.contextmanager
def serve(folder):
    """Serves a finished site on this computer and yields its address."""
    server = http.server.ThreadingHTTPServer(('127.0.0.1', 0), partial(QuietHandler, directory=str(folder)))
    threading.Thread(target=server.serve_forever, daemon=True).start()
    try:
        yield f'http://127.0.0.1:{server.server_port}/'
    finally:
        server.shutdown()
        server.server_close()


def check_installation(modules, site, command, store):
    """Installs every module from the finished site, as a user would."""
    runtime = Runtime(command, store)
    with serve(site) as address:
        for name in install_order(modules, modules):
            try:
                runtime.run('install-module', name, GEOBASIC_MODULE_REPOSITORY=address)
            except BuildError as error:
                raise BuildError(f'{name} cannot be installed from the finished website: {error}') from error


def build(folder, output, runtimes, reference=None, *, jobs=1):
    if not 1 <= jobs <= 16:
        raise BuildError('The number of parallel compiler jobs must be between 1 and 16.')
    if output.exists() and any(output.iterdir()):
        raise BuildError(f'The output folder {output} is not empty.')
    modules = read_modules(folder)
    if reference:
        check_versions(modules, folder, reference)
    with tempfile.TemporaryDirectory(prefix='geobasic-repository-') as temporary:
        workspace = Path(temporary).resolve()
        runtime = Runtime(runtimes[0], workspace / 'store')
        language_version = re.match(r'GeoBasic (\S+)', runtime.run('--help')).group(1)
        sources = workspace / 'sources'
        sources.mkdir()
        inspect(modules, runtime, sources, jobs)
        index = catalogue(modules, language_version)
        output.mkdir(parents=True, exist_ok=True)
        write_site(modules, index, output)
        for number, command in enumerate(runtimes):
            check_installation(modules, output, command, workspace / f'installed-{number}')
    return index


def main():
    parser = argparse.ArgumentParser(description='Build the GeoBasic module repository website.')
    parser.add_argument('--geobasic', required=True, action='append', metavar='PATH',
                        help='geobasic executable or DLL. Repeat it to check that every module installs with each one.')
    parser.add_argument('--output', required=True, type=Path, help='new or empty folder for the website')
    parser.add_argument('--modules', type=Path, default=HERE / 'modules', help='folder of module sources')
    parser.add_argument('--against', metavar='COMMIT', help='published commit, to check that changed modules have a higher version')
    parser.add_argument('--jobs', type=int, default=1, metavar='N', help='parallel module compilations (1–16, default 1)')
    arguments = parser.parse_args()
    try:
        index = build(arguments.modules, arguments.output, arguments.geobasic, arguments.against, jobs=arguments.jobs)
    except BuildError as error:
        print(f'error: {error}', file=sys.stderr)
        return 1
    count = len(index['modules'])
    print(f"Built {count} {'module' if count == 1 else 'modules'} in {arguments.output}")
    return 0


if __name__ == '__main__':
    sys.exit(main())
