"""Exercise the repository's JsonUtils source and compiled module with each GeoBasic compiler."""
import argparse
import json
import os
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
MODULE = ROOT / 'repository/modules/JsonUtils/JsonUtils.bas'
RUNTIMES = []


class JsonUtilsTests(unittest.TestCase):
    def run_program(self, program, expected):
        for runtime in RUNTIMES:
            with self.subTest(runtime=runtime), tempfile.TemporaryDirectory() as directory:
                folder = Path(directory)
                command = ['dotnet', runtime] if runtime.endswith('.dll') else [runtime]
                env = {**os.environ, 'GEOBASIC_MODULE_STORE': str(folder / 'store')}

                def run(*args):
                    result = subprocess.run([*command, *args], cwd=folder, env=env, timeout=60,
                                            capture_output=True, encoding='utf-8')
                    self.assertEqual(result.returncode, 0, result.stderr or result.stdout)
                    return result.stdout

                shutil.copyfile(MODULE, folder / 'JsonUtils.bas')
                (folder / 'main.bas').write_text('Import JsonUtils\n' + program, encoding='utf-8')
                self.assertEqual(run('run', 'main.bas'), expected)
                run('compile', 'JsonUtils.bas', 'JsonUtils.blc')
                (folder / 'JsonUtils.bas').unlink()
                run('compile', 'main.bas', 'main.blc')
                (folder / 'JsonUtils.blc').unlink()
                self.assertEqual(run('run', 'main.blc'), expected)

    def test_format(self):
        # Keep numeric spellings, original escape sequences and key order, including non-ASCII keys.
        text = r'{ "\u0062": [ -0.00e+012, "x\"\\,:}{[]", {} ], "é" : {"a":[], "n":null} }'
        pretty = r'''{
  "\u0062": [
    -0.00e+012,
    "x\"\\,:}{[]",
    {}
  ],
  "é": {
    "a": [],
    "n": null
  }
}'''
        self.run_program('Dim raw = "' + text.replace('"', '""') + '''"
Dim pretty = JsonUtils.FormatText(raw)
Print pretty
Print JsonUtils.Format(ParseJson(pretty)) = pretty
Print JsonUtils.FormatIfJson("  " & raw) = pretty
Print JsonUtils.FormatWithIndent(ParseJson("[true,false]"), CharFromCode(9))
Print JsonUtils.FormatIfJson("  [partial")
Print JsonUtils.FormatIfJson("not JSON")
Print JsonUtils.FormatText("  123456789012345678901234567890  ")
Try
    Print JsonUtils.FormatText("[1,]")
Catch err
    Print "Invalid JSON"
End Try
Try
    Print JsonUtils.FormatWithIndent(JsonObject(), ".")
Catch err
    Print "Invalid indent"
End Try
''', pretty + '\nTrue\nTrue\n[\n\ttrue,\n\tfalse\n]\n  [partial\nnot JSON\n123456789012345678901234567890\n'
              'Invalid JSON\nInvalid indent\n')

    def test_pointers(self):
        self.run_program('''
Dim doc = ParseJson("{""a/b"":[{""~x"":42},null],"""":{""~1"":true},""01"":0,""A"":""value""}")
Dim path = JsonUtils.MakePointer(Split("a/b|0|~x", "|"))
Print path
Print JsonInt(JsonUtils.ResolvePointer(doc, path))
Print JsonUtils.MakePointer(New String[0]) = ""
Print JsonUtils.ResolvePointer(doc, "") = doc
Print JsonBool(JsonUtils.ResolvePointer(doc, "//~01"))
Print JsonInt(JsonUtils.ResolvePointer(doc, "/01"))
Print JsonKind(JsonUtils.ResolvePointer(doc, "/a~1b/1"))
For Each missing In Split("/a|/a~1b/01|/a~1b/2|/a~1b/-|/a~1b/|/a~1b/+1|/a~1b/12345678901234567890123|/A/0", "|")
    Print JsonUtils.ResolvePointer(doc, missing) = Nothing
Next missing
For Each bad In Split("a|#/a|/a~|/missing/~2|/~~0", "|")
    Try
        Print JsonUtils.ResolvePointer(doc, bad) = Nothing
    Catch err
        Print "Invalid pointer"
    End Try
Next bad
''', '/a~1b/0/~0x\n42\nTrue\nTrue\nTrue\n0\nNull\n' + 'True\n' * 8 + 'Invalid pointer\n' * 5)

    def test_merge_patch(self):
        cases = [
            ({'a': 1, 'A': None}, {'a': None, 'b': 2}, {'A': None, 'b': 2}),
            ({'a': {'b': 1, 'c': 2}, 'keep': [0]}, {'a': {'b': None, 'd': 3}},
             {'a': {'c': 2, 'd': 3}, 'keep': [0]}),
            ({'a': [1, 2]}, {'a': [3, None]}, {'a': [3, None]}),
            ([1], {'a': {'absent': None}}, {'a': {}}),
            ({'a': 1}, [True], [True]),
            ({'a': 1}, None, None),
            (False, {'a': 5}, {'a': 5}),
            ({'q': None}, {}, {'q': None}),
        ]
        def literal(value):
            return '"' + json.dumps(value, separators=(',', ':')).replace('"', '""') + '"'

        program = []
        for n, (original, patch, expected) in enumerate(cases):
            program.append(f'Dim original{n} = ParseJson({literal(original)})')
            program.append(f'Print JsonText(JsonUtils.MergePatch(original{n}, ParseJson({literal(patch)})))')
            program.append(f'Print JsonText(original{n}) = {literal(original)}')
        # A final scalar must not consume another call frame at the JSON depth limit.
        program.append('''Dim deep = "42"
For level As Integer = 1 To 256
    deep = "{""n"":" & deep & "}"
Next level
Print JsonText(JsonUtils.MergePatch(JsonObject(), ParseJson(deep))) = deep''')
        output = ''.join(json.dumps(result, separators=(',', ':')) + '\nTrue\n' for _, _, result in cases)
        self.run_program('\n'.join(program), output + 'True\n')


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--runtime', required=True, action='append')
    args, remaining = parser.parse_known_args()
    RUNTIMES.extend(str(Path(r).resolve()) if Path(r).exists() else r for r in args.runtime)
    unittest.main(argv=[__file__, *remaining])
