"""Checks the module repository website builder: python tests/module_repository_test.py --runtime PATH [--runtime PATH]"""
import argparse
import json
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'repository'))
import build as repository  # noqa: E402

RUNTIMES = []
SIGNING_PROGRAM = Path(repository.__file__).with_name('sign.cs')
KEY_VARIABLE = 'GEOBASIC_MODULE_REPOSITORY_KEY'


class Signer:
    """Runs repository/sign.cs with a key that is only used in these tests."""
    passphrase = 'a passphrase for tests'

    def __init__(self, folder):
        self.key = folder / 'keys' / 'test.pem'
        subprocess.run(['dotnet', 'build', str(SIGNING_PROGRAM), '-o', str(folder / 'signer')], check=True,
                       capture_output=True)
        self.program = folder / 'signer' / 'sign.dll'

    def run(self, *arguments, answers=None, key=None):
        return subprocess.run(['dotnet', str(self.program), *map(str, arguments), '--key', str(key or self.key)],
                              input='\n'.join(answers or [self.passphrase]) + '\n', capture_output=True, encoding='utf-8')

    def output(self, *arguments, **options):
        result = self.run(*arguments, **options)
        if result.returncode != 0:
            raise AssertionError(result.stderr)
        return result.stdout


def setUpModule():
    global SIGNER
    temporary = tempfile.TemporaryDirectory()
    unittest.addModuleCleanup(temporary.cleanup)
    SIGNER = Signer(Path(temporary.name).resolve())
    created = SIGNER.output('new-key', answers=[SIGNER.passphrase] * 2)
    os.environ[KEY_VARIABLE] = SIGNER.output('public-key').strip()
    unittest.addModuleCleanup(os.environ.pop, KEY_VARIABLE)
    assert created.strip().endswith(os.environ[KEY_VARIABLE])


def module(name, value='1', imports=(), declared=None):
    lines = [f'Module {declared or name}', *(f'Import {item}' for item in imports),
             'Function Value() As Integer', f'Return {value}', 'End Function', 'End Module', '']
    return '\n'.join(lines)


class BuildTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name).resolve()
        self.modules = self.root / 'modules'
        self.modules.mkdir()
        self.count = 0

    def add(self, name, source, version='1.0.0', description='A test module.', **extra):
        folder = self.modules / name
        folder.mkdir(exist_ok=True)
        (folder / f'{name}.bas').write_text(source, encoding='utf-8')
        details = {'version': version, 'description': description, **extra}
        (folder / 'module.json').write_text(json.dumps(details), encoding='utf-8')

    def build(self, reference=None, sign=True):
        if sign:
            SIGNER.output('sign', '--modules', self.modules)
        self.count += 1
        self.site = self.root / f'site-{self.count}'
        return repository.build(self.modules, self.site, RUNTIMES, reference)

    def rejects(self, message, reference=None, sign=True):
        with self.assertRaisesRegex(repository.BuildError, message):
            self.build(reference, sign)

    def test_empty(self):
        self.assertEqual(self.build()['modules'], [])
        self.assertIn('No modules have been published yet.', (self.site / 'index.html').read_text(encoding='utf-8'))

    def test_site(self):
        self.add('Zebra', module('Zebra'), description='Stripes <b> & "more".')
        self.add('Alpha', module('Alpha', 'Zebra.Value()', ['Zebra', 'Math']))
        index = self.build()
        alpha, zebra = index['modules']
        self.assertEqual(alpha['dependencies'], [{'name': 'Zebra', 'version': '1.0.0'}])
        self.assertEqual((self.site / zebra['source']).read_bytes(), (self.modules / 'Zebra/Zebra.bas').read_bytes())
        self.assertEqual(json.loads((self.site / 'modules.json').read_text(encoding='utf-8')), index)
        home = (self.site / 'index.html').read_text(encoding='utf-8')
        self.assertIn('Stripes &lt;b&gt; &amp; &quot;more&quot;.', home)
        page = (self.site / 'Alpha/index.html').read_text(encoding='utf-8')
        self.assertIn('geobasic install-module Zebra\ngeobasic install-module Alpha', page)
        self.assertIn('Function Value() As Integer', page)
        self.assertIn(alpha['sha256'], page)

    def test_rejected_modules(self):
        cases = [
            (dict(source=module('Bad', 'Missing()')), r'Bad: Bad\.bas:3:\d+: error: .*Missing'),
            (dict(source=module('Other')), "declares the module 'Other'"),
            (dict(source=module('Bad', imports=['Absent'])), 'Absent'),
            (dict(source=module('Bad'), version='1.0'), 'three numbers'),
            (dict(source=module('Bad'), version='01.0.0'), 'three numbers'),
            (dict(source=module('Bad'), description=''), 'one line'),
            (dict(source=module('Bad'), description='two\nlines'), 'one line'),
            (dict(source=module('Bad'), author='someone'), 'exactly two members'),
        ]
        for arguments, message in cases:
            with self.subTest(message=message):
                self.add('Bad', **arguments)
                self.rejects(message)

    def test_file_import(self):
        self.add('Alpha', module('Alpha'))
        self.add('Beta', module('Beta', 'Alpha.Value()', ['"Alpha.bas"']))
        self.rejects('Import modules by name')

    def test_names(self):
        self.add('Math', module('Math'))
        self.rejects('part of GeoBasic')

    def test_unexpected_file(self):
        self.add('Alpha', module('Alpha'))
        (self.modules / 'Alpha' / 'notes.txt').write_text('notes', encoding='utf-8')
        self.rejects('must contain only')

    def test_signatures(self):
        self.add('Alpha', module('Alpha'))
        self.rejects('Alpha: the module is not signed', sign=False)
        self.assertIn('Signed Alpha 1.0.0', SIGNER.output('sign', '--modules', self.modules))
        signature = self.modules / 'Alpha/module.sig'
        original = signature.read_bytes()
        self.assertIn('already signed', SIGNER.output('sign', '--modules', self.modules))
        self.assertEqual(signature.read_bytes(), original)
        self.assertEqual(self.build(sign=False)['modules'][0]['signature'], original.decode().strip())

        # A signature belongs to one version of one source.
        for source, version in ((module('Alpha', '2'), '1.0.0'), (module('Alpha'), '1.0.1')):
            self.add('Alpha', source, version=version)
            self.rejects('does not have a valid signature', sign=False)
        signature.write_text('damaged', encoding='ascii')
        self.rejects('module.sig is damaged', sign=False)
        self.build()

    def test_signing_key(self):
        original = SIGNER.key.read_bytes()
        self.assertIn(b'BEGIN ENCRYPTED PRIVATE KEY', original)
        if os.name == 'posix':
            self.assertEqual(SIGNER.key.stat().st_mode & 0o777, 0o600)
        new = self.root / 'new.pem'
        for command, key, answers, message in (
                ('new-key', SIGNER.key, [SIGNER.passphrase] * 2, 'already exists'),
                ('public-key', SIGNER.key, ['not the passphrase'], 'Check the passphrase'),
                ('public-key', new, [SIGNER.passphrase], 'There is no key'),
                ('new-key', new, ['short'], 'at least 12 characters'),
                ('new-key', new, ['a long passphrase', 'a different one'], 'are different')):
            with self.subTest(message=message):
                result = SIGNER.run(command, answers=answers, key=key)
                self.assertEqual(result.returncode, 1)
                self.assertIn(message, result.stderr)
        self.assertEqual(SIGNER.key.read_bytes(), original)
        self.assertFalse(new.exists())

    def test_versions(self):
        def git(*arguments):
            subprocess.run(['git', '-C', str(self.modules), '-c', 'user.name=Test', '-c', 'user.email=test@example.org',
                            '-c', 'commit.gpgsign=false', *arguments], check=True, capture_output=True)

        self.add('Alpha', module('Alpha'), version='1.9.0')
        git('init')
        git('add', '.')
        git('commit', '-m', 'First')
        self.build('HEAD')
        self.add('Alpha', module('Alpha'), version='1.9.0', description='A clearer description.')
        self.add('Beta', module('Beta'))
        self.build('HEAD')
        self.add('Alpha', module('Alpha', '2'), version='1.9.0')
        self.rejects('must be raised', 'HEAD')
        self.add('Alpha', module('Alpha', '2'), version='1.8.0')
        self.rejects('lower than', 'HEAD')
        self.add('Alpha', module('Alpha', '2'), version='1.10.0')
        self.build('HEAD')
        self.rejects('no commit', 'missing')


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--runtime', required=True, action='append')
    arguments, remaining = parser.parse_known_args()
    RUNTIMES.extend(arguments.runtime)
    unittest.main(argv=[sys.argv[0], *remaining])
