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
from module_signing import ThrowawayKey  # noqa: E402

RUNTIMES = []
KEY_VARIABLE = 'GEOBASIC_MODULE_REPOSITORY_KEY'


def setUpModule():
    global SIGNER
    SIGNER = ThrowawayKey()
    os.environ[KEY_VARIABLE] = SIGNER.public
    unittest.addModuleCleanup(os.environ.pop, KEY_VARIABLE)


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
            SIGNER.sign_modules(self.modules)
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

    def test_parallel_site_matches_serial(self):
        self.add('Alpha', module('Alpha', 'Zebra.Value()', ['Zebra']))
        self.add('Beta', module('Beta', 'Zebra.Value()', ['Zebra']))
        self.add('Zebra', module('Zebra'))
        serial = self.build()
        serial_folder = self.site
        parallel_folder = self.root / 'site-parallel'

        self.assertEqual(repository.build(self.modules, parallel_folder, RUNTIMES, jobs=3), serial)
        files = sorted(path.relative_to(serial_folder) for path in serial_folder.rglob('*') if path.is_file())
        self.assertEqual(files, sorted(path.relative_to(parallel_folder)
                                       for path in parallel_folder.rglob('*') if path.is_file()))
        for path in files:
            self.assertEqual((serial_folder / path).read_bytes(), (parallel_folder / path).read_bytes())

        # Keep the input paths identical while comparing the intermediate compiled modules.
        sources = self.root / 'sources'
        sources.mkdir()
        runtime = repository.Runtime(RUNTIMES[0], self.root / 'inspect-store')
        binaries = []
        for jobs in (1, 3):
            modules = repository.read_modules(self.modules)
            repository.inspect(modules, runtime, sources, jobs)
            compiled = [sources / f'{name}.blc' for name in modules]
            binaries.append([file.read_bytes() for file in compiled])
            for file in compiled:
                file.unlink()
            (sources / 'compiled').rmdir()
        self.assertEqual(binaries[0], binaries[1])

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
        published = self.build()['modules'][0]['signature']
        signature = self.modules / 'Alpha/module.sig'
        self.assertEqual(signature.read_text(encoding='ascii').strip(), published)

        # A signature belongs to one version of one source.
        for source, version in ((module('Alpha', '2'), '1.0.0'), (module('Alpha'), '1.0.1')):
            self.add('Alpha', source, version=version)
            self.rejects('does not have a valid signature', sign=False)
        signature.write_text('damaged', encoding='ascii')
        self.rejects('module.sig is damaged', sign=False)
        self.build()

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
