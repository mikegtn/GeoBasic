"""Compare the GeoBasic-written compiler with the reference compiler and VM."""

import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import os
from pathlib import Path
import re
import struct
import subprocess
import tempfile


ROOT = Path(__file__).resolve().parents[1]
COMPILER = ROOT / "compiler" / "main.bas"


def invoke(runtime, *arguments, stdin="", success=True, timeout=120, env=None):
    result = subprocess.run(
        [*runtime, *(str(argument) for argument in arguments)], cwd=ROOT,
        input=stdin, capture_output=True, text=True, encoding="utf-8",
        timeout=timeout, check=False, env=env,
    )
    if (result.returncode == 0) != success:
        raise AssertionError(
            f"{arguments}: unexpected exit code {result.returncode}\n"
            f"stdout:\n{result.stdout}\nstderr:\n{result.stderr}"
        )
    return result


def compile_with(runtime, compiler, source, destination, success=True, timeout=120, env=None):
    return invoke(runtime, "run", compiler, stdin=f"{source}\n{destination}\n",
                  success=success, timeout=timeout, env=env)


def assert_artifact_equal(actual, reference):
    actual_bytes = actual.read_bytes()
    reference_bytes = reference.read_bytes()
    if actual_bytes != reference_bytes:
        offset = next((i for i, (left, right) in enumerate(zip(actual_bytes, reference_bytes))
                       if left != right), min(len(actual_bytes), len(reference_bytes)))
        raise AssertionError(
            f"{actual.name} differs from {reference.name} at byte {offset} "
            f"(sizes {len(actual_bytes)} and {len(reference_bytes)})"
        )


def compare(runtime, compilers, directory, name, source, expected, *, unordered=False, env=None):
    path = directory / f"{name}.bas"
    path.write_bytes(source.encode("utf-8"))
    reference = directory / f"{name}-reference.blc"
    invoke(runtime, "compile", path, reference, env=env)
    reference_output = invoke(runtime, "run", reference, env=env).stdout.splitlines()
    if unordered:
        assert sorted(reference_output) == sorted(expected), (name, reference_output, expected)
    else:
        assert reference_output == expected, (name, reference_output, expected)
    instructions = invoke(runtime, "disassemble", reference, env=env).stdout

    for index, compiler in enumerate(compilers):
        destination = directory / f"{name}-{index}.blc"
        compile_with(runtime, compiler, path, destination, env=env)
        invoke(runtime, "check", destination, env=env)
        actual_output = invoke(runtime, "run", destination, env=env).stdout.splitlines()
        if unordered:
            assert sorted(actual_output) == sorted(expected), (name, compiler, actual_output, expected)
        else:
            assert actual_output == expected, (name, compiler, actual_output, expected)
        actual_instructions = invoke(runtime, "disassemble", destination, env=env).stdout
        assert actual_instructions == instructions, (name, compiler, "instruction mismatch")
        assert_artifact_equal(destination, reference)
    print(f"PASS {name}")


def rejects(runtime, compilers, directory, name, source, diagnostic, diagnostic_source=None, *, diagnostic_position=None):
    path = directory / f"{name}.bas"
    path.write_text(source, encoding="utf-8")
    diagnostic_source = diagnostic_source or path
    for index, compiler in enumerate(compilers):
        destination = directory / f"{name}-{index}.blc"
        result = compile_with(runtime, compiler, path, destination, success=False)
        location = re.search(r"error: (.+?):([1-9]\d*):([1-9]\d*):", result.stderr)
        assert location and Path(location[1]).samefile(diagnostic_source), result.stderr
        if diagnostic_position is not None:
            assert (int(location[2]), int(location[3])) == diagnostic_position, result.stderr
        assert diagnostic.casefold() in result.stderr.casefold(), result.stderr
        assert not destination.exists(), (name, "failed compile created bytecode")

        original = b"existing destination"
        destination.write_bytes(original)
        compile_with(runtime, compiler, path, destination, success=False)
        assert destination.read_bytes() == original, (name, "failed compile replaced destination")
    print(f"PASS rejects {name} and preserves existing output")


def modular_fixture(directory):
    (directory / "FixtureModel.bas").write_text('''Module FixtureModel
    Enum ServiceKind
        Regular = 1
        Special = 3
    End Enum

    Class Item
        Private Label As String
        Public Miles As Integer

        Public Sub New(label As String, miles As Integer)
            Me.Label = label
            Me.Miles = miles
        End Sub

        Public Function Describe() As String
            Return Me.Label & ":" & ToStr(Me.Miles)
        End Function
    End Class

    Function CreateItem(label As String, miles As Integer) As Item
        Return New Item(label, miles)
    End Function
End Module
''', encoding="utf-8")
    (directory / "FixtureStats.bas").write_text('''Module FixtureStats
    Import FixtureModel

    Function Total(items As List(Of FixtureModel.Item)) As Integer
        Dim total = 0
        For Each item In items
            total = total + item.Miles
        Next item
        Return total
    End Function
End Module
''', encoding="utf-8")
    return '''Import FixtureStats
Import "FixtureModel.bas"

Dim items = New List(Of FixtureModel.Item)()
items.Add(FixtureModel.CreateItem("Bath", 3))
items.Add(New FixtureModel.Item("Wells", 5))
Dim copies = items.ToArray()
copies[1].Miles = 6
Print copies[0].Describe()
Print FixtureStats.Total(items)
Dim counts = New Dictionary(Of String,Integer)()
counts.Add("Bath", 3)
counts.Add("Wells", 6)
For Each entry In counts
    Print entry.Key & "=" & ToStr(entry.Value)
Next entry
Print counts["Bath"] + counts["Wells"]
Dim grouped As Dictionary(Of String,List(Of FixtureModel.Item)) = New Dictionary(Of String,List(Of FixtureModel.Item))()
grouped.Add("tour", items)
Print grouped["tour"][1].Miles
Print ToInt(FixtureModel.ServiceKind.Special)
Dim numbers = New Integer[2]
numbers[0] = 4
numbers[1] = 5
For Each number In numbers
    Print number
Next number
Try
    Throw "expected"
Catch err As Exception
    Print err.Message
Finally
    Print "finished"
End Try
''', ["Bath:3", "9", "Bath=3", "Wells=6", "9", "6", "3", "4", "5", "expected", "finished"]


def module_rejections(runtime, compilers, directory):
    (directory / "CycleA.bas").write_text("Module CycleA\nImport CycleB\nEnd Module\n", encoding="utf-8")
    cycle_b = directory / "CycleB.bas"
    cycle_b.write_text("Module CycleB\nImport CycleA\nEnd Module\n", encoding="utf-8")
    rejects(runtime, compilers, directory, "module-cycle", "Import CycleA\nPrint 1\n", "cycle", cycle_b)

    (directory / "duplicate-a.bas").write_text("Module Duplicate\nEnd Module\n", encoding="utf-8")
    (directory / "duplicate-b.bas").write_text("Module Duplicate\nEnd Module\n", encoding="utf-8")
    rejects(runtime, compilers, directory, "duplicate-module",
            'Import "duplicate-a.bas"\nImport "duplicate-b.bas"\nPrint 1\n', "already declared")
    rejects(runtime, compilers, directory, "missing-import", 'Import "missing.bas"\nPrint 1\n', "Cannot read import")
    rejects(runtime, compilers, directory, "unimported-module",
            'Import FixtureStats\nDim item As FixtureModel.Item\n', "not imported")
    rejects(runtime, compilers, directory, "private-field",
            'Import FixtureModel\nDim item = New FixtureModel.Item("Bath", 3)\nPrint item.Label\n', "not accessible")
    rejects(runtime, compilers, directory, "constructor-arity",
            'Import FixtureModel\nDim item = New FixtureModel.Item("Bath")\n', "arguments")
    snoop = directory / "FixtureSnoop.bas"
    snoop.write_text("Module FixtureSnoop\nImport Credentials\nFunction Take() As String?\n"
                     "Return Credentials.Read(\"a\")\nEnd Function\nEnd Module\n", encoding="utf-8")
    for index, imports in enumerate(("Import FixtureSnoop\n", "Import Credentials\nImport FixtureSnoop\n")):
        rejects(runtime, compilers, directory, f"module-credentials-{index}", imports + "Print 1\n",
                "Only a program can import Credentials", snoop)
    rejects(runtime, compilers, directory, "credentials-type",
            'Import Credentials\nDim value As String = Credentials.Read("a")\n', "String?")
    rejects(runtime, compilers, directory, "collection-property-call",
            'Dim items = New List(Of Integer)()\nPrint items.Count()\n', "not a method")


def language_parity(runtime, compilers, directory):
    examples = {
        "abstract-fleet": [
            "Three-car unit: 216 seats", "Carriages: 3", "Excursion train: 480 seats",
            "Fleet capacity: 696", "First unit carriages: 3",
        ],
        "generic-collections": ["Bath Spa", "2", "2", "Nothing", "0", "2"],
        "generic-interfaces": ["Bath Spa", "42", "Station trace", "Base trace", "Bristol"],
        "generic-methods-and-iteration": [
            "Bath Spa", "Bristol Temple Meads", "Bath Spa: 2", "Bristol Temple Meads: 15", "3", "5",
        ],
        "transactions": [
            "Insufficient availability", "3", "0", "Bath Spa reserved",
            "Bristol reservation rejected", "Weston-super-Mare reserved", "1", "2",
        ],
        "wait": ["Result: 42", "Completion handler returned", "Result: 20"],
        "file-operations": [
            "bristol.csv is in inbox", "Still there: True", "Platform count confirmed",
            "Changed today: True", "Work folder left: False",
        ],
        "file-watch": [
            "The program carries on while it watches", "booking.txt: Two seats to Bath Spa",
            "booking.txt has been dealt with",
        ],
    }
    for name, expected in examples.items():
        source = (ROOT / "examples" / f"{name}.bas").read_text(encoding="utf-8")
        compare(runtime, compilers, directory, name, source, expected)

    # Completion handlers can be dispatched in different orders as workers finish.
    async_source = (ROOT / "examples" / "async.bas").read_text(encoding="utf-8")
    compare(runtime, compilers, directory, "async", async_source, [
        "Main program continues", "Notification sent", "Completed without a value",
        "Result: 42", "Result: 42",
    ], unordered=True)

    (directory / "FixtureWatch.bas").write_text('''Module FixtureWatch
    Class Counter(Of T)
        Public Last As T
        Public Sub Changed(path As String)
            Print "generic " & path.FileName()
        End Sub
        Public Sub Begin(folder As String)
            folder.Watch(Me.Changed, 0.5)
        End Sub
    End Class
    Sub Changed(path As String)
        Print "module " & path.FileName()
    End Sub
    Sub Begin(folder As String)
        folder.Watch(Changed, Seconds(0.5))
        Watch(folder, Changed, 0.5)
    End Sub
End Module
''', encoding="utf-8")
    compare(runtime, compilers, directory, "watch-binding", '''Import FixtureWatch
Class Train
    Public Sub Watch(text As String)
        Print "method " & text
    End Sub
End Class
Dim folder = CreateTempDirectory()
Dim train = New Train()
train.Watch(folder.FileExtension() & "own")
Dim counter = New FixtureWatch.Counter(Of Integer)()
counter.Begin(folder)
FixtureWatch.Begin(folder)
Watch(folder, FixtureWatch.Changed, 0.5)
WriteText(folder.JoinPath("a.txt"), "1")
''', ["method own", "generic a.txt", "module a.txt", "module a.txt", "module a.txt"])
    for name, source, diagnostic in [
        ("watch-value", 'Print Watch(".", 1)', "Watch"),
        ("watch-arguments", 'Sub Changed(path As String)\nEnd Sub\n".".Watch(Changed, 1, 2)', "Watch expects"),
        ("watch-handler", 'Sub Changed(count As Integer)\nEnd Sub\n".".Watch(Changed)', "Watch handler parameter"),
        ("watch-timeout", 'Sub Changed(path As String)\nEnd Sub\nWatch(".", Changed, "1")', "Watch timeout"),
        ("list-files-arguments", 'Print ListFiles().Length', "'ListFiles' expects 1 or 2 or 3 arguments, but received 0."),
        ("writable-value", 'Writable("a", "b")', "'Writable' expects Boolean for argument 2, but received String."),
    ]:
        rejects(runtime, compilers, directory, name, source, diagnostic)

    compare(runtime, compilers, directory, "custom-accessors", '''Interface ICounter
    Property Value As Integer
End Interface
Class Counter
    Private stored As Integer
    Public Overridable Property Value As Integer
        Get
            Return Me.stored
        End Get
        Set
            Me.stored = value
        End Set
    End Property
    Public Overridable Function Describe() As String
        Return ToStr(Me.Value)
    End Function
End Class
Class Doubled Inherits Counter Implements ICounter
    Public Overrides Property Value As Integer
        Get
            Return MyBase.Value * 2
        End Get
        Set
            MyBase.Value = value
        End Set
    End Property
    Public Overrides Function Describe() As String
        Return "Doubled:" & MyBase.Describe()
    End Function
End Class
Dim instance As Counter = New Doubled()
Dim counter As ICounter = Cast(instance, ICounter)
counter.Value = 9
Print instance.Describe()
Print instance.Value
''', ["Doubled:18", "18"])

    compare(runtime, compilers, directory, "records-rethrow", '''Type Measurement
    Value As Integer
End Type
Type Snapshot
    Reading As Measurement
End Type
Dim first As Snapshot
first.Reading.Value = 6
Dim second = first
second.Reading.Value = 9
Print first.Reading.Value
Print second.Reading.Value
Try
    Try
        Throw "again"
    Catch err
        Throw
    End Try
Catch outer
    Print outer.Message
End Try
''', ["6", "9", "again"])

    environment = dict(os.environ, GEOBASIC_PARITY_SET="clé=42")
    environment.pop("GEOBASIC_PARITY_MISSING", None)
    compare(runtime, compilers, directory, "environment", '''Dim key = Environment("GEOBASIC_PARITY_SET")
Dim missing As String? = Environment("GEOBASIC_PARITY_MISSING")
Dim port As String = Environment("GEOBASIC_PARITY_MISSING", "8080")
Print ToStr(key)
Print missing = Nothing
Print port
Transaction
    Print "GEOBASIC_PARITY_SET".Environment("unused")
End Transaction
''', ["clé=42", "True", "8080", "clé=42"], env=environment)
    rejects(runtime, compilers, directory, "environment-needs-conversion",
            'Dim key As String = Environment("GEOBASIC_PARITY_MISSING")\n', "String?")
    rejects(runtime, compilers, directory, "environment-default-type",
            'Print Environment("GEOBASIC_PARITY_MISSING", 8080)\n', "expects String for argument 2")
    rejects(runtime, compilers, directory, "environment-arity",
            'Print Environment()\n', "expects 1 or 2 arguments")

    rejects(runtime, compilers, directory, "base-instance-in-constructor-arguments", '''
Class Base
    Public Sub New(value As Integer)
    End Sub
    Public Function Value() As Integer
        Return 1
    End Function
End Class
Class Derived Inherits Base
    Public Sub New()
        MyBase.New(MyBase.Value())
    End Sub
End Class
Dim instance = New Derived()
''', "MyBase requires")

    rejects(runtime, compilers, directory, "type-arguments-on-ordinary-function", '''
Function Identity(value As Integer) As Integer
    Return value
End Function
Print Identity(Of Integer)(1)
''', "generic arguments")

    compare(runtime, compilers, directory, "generic-native-base", '''Class Client(Of T) Inherits API
    Public Function Identity(value As T) As T
        Return value
    End Function
End Class
Function AsApi(Of T As API)(client As T) As API
    Return client
End Function
Dim client = New Client(Of Integer)()
Dim service = AsApi(client)
Print client.Identity(12)
''', ["12"])

    compare(runtime, compilers, directory, "generic-member-index-refresh", '''Class Base
    Public Function Label() As String
        Return "base"
    End Function
End Class
Class Child Inherits Base
    Public Function Echo(Of T)(value As T) As T
        Return value
    End Function
End Class
Dim instance As child = New CHILD()
Print instance.Label()
Print instance.Echo(7)
Print instance.LABEL()
Print instance.ECHO("second")
Print instance.echo(Of Integer)(8)
''', ["base", "7", "base", "second", "8"])

    rejects(runtime, compilers, directory, "duplicate-indexed-member", '''Class Duplicate
    Public Field As Integer
    Public fIELD As Integer
End Class
''', "already declared")

    rejects(runtime, compilers, directory, "write-only-interface-property", '''Interface ISecret
    Property AuthToken As String
End Interface
Class Secret Inherits API Implements ISecret
End Class
''', "implement member")

    rejects(runtime, compilers, directory, "reserved-void-record", '''Type Void
    Value As Integer
End Type
''', "built-in type")

    rejects(runtime, compilers, directory, "abstract-base-handler", '''Function Send() As Integer
    Return 1
End Function
Abstract Class HandlerBase
    Public Abstract Sub Handle(value As Integer)
End Class
Class HandlerDerived Inherits HandlerBase
    Public Overrides Sub Handle(value As Integer)
    End Sub
    Public Sub Start()
        Async(Send() As Integer, MyBase.Handle)
    End Sub
End Class
''', "abstract base member")


def compiled_module_parity(runtime, compilers, directory):
    source = directory / "ParityLibrary.bas"
    source.write_text('''Module ParityLibrary
    Interface IBox(Of T)
        ReadOnly Property Value As T
    End Interface
    Class Box(Of T) Implements IBox(Of T)
        Private stored As T
        Public Sub New(value As T)
            Me.stored = value
        End Sub
        Public ReadOnly Property Value As T
            Get
                Return Me.stored
            End Get
        End Property
    End Class
    Function Echo(Of T)(value As T) As T
        Return value
    End Function
    Function BuildNumber(value As Integer) As IBox(Of Integer)
        Return New Box(Of Integer)(value)
    End Function
End Module
''', encoding="utf-8")
    reference = directory / "ParityLibrary-reference.blc"
    invoke(runtime, "compile", source, reference)
    invoke(runtime, "check", reference)
    compiled_modules = [reference]
    for index, compiler in enumerate(compilers):
        module = directory / f"ParityLibrary-{index}.blc"
        compile_with(runtime, compiler, source, module)
        invoke(runtime, "check", module)
        assert_artifact_equal(module, reference)
        compiled_modules.append(module)
    print("PASS compiled module artifacts")

    # Consumers must work from compiled metadata even when the module source is absent.
    source.unlink()
    consumer = '''Import ParityLibrary
Import "ParityLibrary.blc"
Dim number As ParityLibrary.IBox(Of Integer) = ParityLibrary.BuildNumber(4)
Print number.Value
Dim word = New ParityLibrary.Box(Of String)("Bath")
Print word.Value
Print ParityLibrary.Echo(Of Integer)(7)
Print ParityLibrary.Echo("Wells")
'''
    installed = directory / "ParityLibrary.blc"
    for index, module in enumerate(compiled_modules):
        installed.write_bytes(module.read_bytes())
        compare(runtime, compilers, directory, f"compiled-consumer-{index}",
                consumer, ["4", "Bath", "7", "Wells"])

    # A digest alone does not make arbitrary compiled instructions safe to import.
    corrupt = bytearray(reference.read_bytes())
    metadata_length = struct.unpack_from("<i", corrupt, 9)[0]
    first_body = 13 + metadata_length + 4
    key_length = struct.unpack_from("<i", corrupt, first_body)[0]
    first_opcode = first_body + 4 + key_length + 4
    corrupt[first_opcode] ^= 1
    corrupt[-32:] = hashlib.sha256(corrupt[:-32]).digest()
    installed.write_bytes(corrupt)
    caller = directory / "corrupt-module-consumer.bas"
    caller.write_text(consumer, encoding="utf-8")
    for index, compiler in enumerate(compilers):
        destination = directory / f"corrupt-module-consumer-{index}.blc"
        original = b"existing destination"
        destination.write_bytes(original)
        result = compile_with(runtime, compiler, caller, destination, success=False)
        assert "bytecode" in result.stderr.casefold(), result.stderr
        assert destination.read_bytes() == original
    print("PASS rejects altered compiled module instructions despite valid checksum")


def store_parity(runtime, compiler, directory):
    work = directory / "store-fixture"
    library = work / "library"
    consumers = work / "consumers"
    library.mkdir(parents=True)
    consumers.mkdir()
    env = os.environ.copy()
    env["GEOBASIC_MODULE_STORE"] = str(work / "store")
    module_name = "ParityStoreChoice"

    def module_source(value):
        return f'''Module {module_name}
    Function Value() As String
        Return "{value}"
    End Function
End Module
'''

    source = library / f"{module_name}.bas"
    source.write_text(module_source("store"), encoding="utf-8")
    reference = library / f"{module_name}.blc"
    invoke(runtime, "compile", source, reference, env=env)
    invoke(runtime, "install-module", reference, env=env)
    named = f"Import {module_name}\nPrint {module_name}.Value()\n"
    compare(runtime, [compiler], consumers, "central-store", named, ["store"], env=env)

    local_source = consumers / f"{module_name}.bas"
    local_source.write_text(module_source("compiled"), encoding="utf-8")
    invoke(runtime, "compile", local_source, local_source.with_suffix(".blc"), env=env)
    local_source.write_text(module_source("source"), encoding="utf-8")
    compare(runtime, [compiler], consumers, "local-compiled-precedence", named, ["compiled"], env=env)
    compare(runtime, [compiler], consumers, "explicit-source-precedence",
            f'Import "{module_name}.bas"\nPrint {module_name}.Value()\n', ["source"], env=env)
    compare(runtime, [compiler], consumers, "explicit-compiled-precedence",
            f'Import "{module_name}.blc"\nPrint {module_name}.Value()\n', ["compiled"], env=env)


def example_conformance(runtime, compiler, directory):
    examples = ROOT / "examples"
    paths = sorted(examples.rglob("*.bas"))
    outputs = directory / "examples"

    def compile_example(source):
        relative = source.relative_to(examples)
        reference = (outputs / "reference" / relative).with_suffix(".blc")
        actual = (outputs / "actual" / relative).with_suffix(".blc")
        reference.parent.mkdir(parents=True, exist_ok=True)
        actual.parent.mkdir(parents=True, exist_ok=True)
        accepted = relative.as_posix() != "type-error.bas"
        invoke(runtime, "compile", source, reference, success=accepted)
        compile_with(runtime, compiler, source, actual, success=accepted)
        if accepted:
            assert_artifact_equal(actual, reference)
        else:
            assert not actual.exists(), relative
        return actual if accepted else None

    # These examples include GUI and network operations. Verify compilation and
    # portable instruction metadata without running any of their external effects.
    with ThreadPoolExecutor(max_workers=min(3, os.cpu_count() or 1)) as workers:
        artifacts = [result for result in workers.map(compile_example, paths) if result]
        # Check named modules only after their dependencies are also available.
        for _ in workers.map(lambda artifact: invoke(runtime, "check", artifact), artifacts):
            pass
    print(f"PASS examples: {len(artifacts)} exact artifacts; {len(paths) - len(artifacts)} rejected")


def bootstrap(runtime, stage0, directory):
    stage1 = directory / "compiler-stage1.blc"
    stage2 = directory / "compiler-stage2.blc"
    compile_with(runtime, stage0, COMPILER, stage1, timeout=600)
    invoke(runtime, "check", stage1, timeout=600)
    assert_artifact_equal(stage1, stage0)
    print("PASS bootstrap stage1 exactly matches the reference compiler artifact", flush=True)
    compile_with(runtime, stage1, COMPILER, stage2, timeout=600)
    invoke(runtime, "check", stage2, timeout=600)
    assert_artifact_equal(stage2, stage1)
    print("PASS bootstrap stage2 exactly matches stage1", flush=True)

    source, expected = modular_fixture(directory)
    compare(runtime, [stage2], directory, "self-hosted-modular", source, expected)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", required=True, type=Path)
    parser.add_argument("--bootstrap-only", action="store_true", help="run just the self-bootstrap and stage2 fixture")
    args = parser.parse_args()
    executable = args.runtime.resolve()
    runtime = ["dotnet", str(executable)] if executable.suffix == ".dll" else [str(executable)]

    with tempfile.TemporaryDirectory(prefix="geobasic compiler ") as temporary:
        directory = Path(temporary)
        compiled_compiler = directory / "compiler-stage0.blc"
        invoke(runtime, "check", COMPILER)
        invoke(runtime, "compile", COMPILER, compiled_compiler)
        invoke(runtime, "check", compiled_compiler)
        compilers = [COMPILER, compiled_compiler]

        if args.bootstrap_only:
            bootstrap(runtime, compiled_compiler, directory)
            return

        compare(runtime, compilers, directory, "empty", "' no statements\n", [])
        compare(runtime, compilers, directory, "scalars", '''' a comment
Dim café As Integer = 4
Dim count = 3
Dim message As String = "Bath ""Spa"""
Dim ready As Boolean
Let count = count + café * 2
Print count
Print message & " 🚆"
Print ready
Print 1.5e1 / 2
Print -9223372036854775808
''', ["11", 'Bath "Spa" 🚆', "False", "7.5", "-9223372036854775808"])
        # The names are refused before the store is used, so this never touches a real credential.
        compare(runtime, compilers, directory, "credential-names", '''Import Credentials
Sub Keep(name As String, secret As String)
    Credentials.Save(name, secret)
    Dim saved = Credentials.Read(name)
    Print saved = Nothing
    Print Credentials.Remove(name)
End Sub

Try
    Keep("", "secret")
Catch err
    Print Left(err.Message, 17)
End Try
Try
    Credentials.Remove(" spaced")
Catch err
    Print Left(err.Message, 17)
End Try
''', ["A credential name", "A credential name"])
        compare(runtime, compilers, directory, "control", '''Dim total As Integer
Dim value = 1
While value <= 4
    If value Mod 2 = 0 Then
        total = total + value
    Else
        total = total + 10
    End If
    value = value + 1
End While
Print total
Print False And (1 \\ 0 = 0)
Print True Or (1 \\ 0 = 0)
Print Not False
''', ["26", "False", "True", "True"])
        compare(runtime, compilers, directory, "for", '''Dim total As Integer
For value As Integer = 4 To 1 Step -1
    total = total + value
Next value
Print total
''', ["10"])
        compare(runtime, compilers, directory, "routines", '''Function Factorial(n As Integer) As Integer
    If n <= 1 Then
        Return 1
    Else
        Return n * Factorial(n - 1)
    End If
End Function

Sub Display(value As Integer)
    Print value
End Sub

Display(Factorial(5))
''', ["120"])
        compare(runtime, compilers, directory, "scopes-and-builtins", '''dIm value As integer = 9
If True Then
    Dim VALUE As INTEGER = 4
    Print ToStr(value) & LCase("X")
End If
Print VALUE
Print Min(3, 2.5)
Print Len("é")
Dim i As Integer
For i = 1 To 3
    Print i
Next
'''.replace("\n", "\r\n"), ["4x", "9", "2.5", "1", "1", "2", "3"])
        compare(runtime, compilers, directory, "literal-boundaries", 'Print .5\rPrint 001E+2\rPrint -0009223372036854775808\rPrint Nothing\rPrint ""\rPrint """"\r', ["0.5", "100", "-9223372036854775808", "Nothing", "", '"'])
        literal = ('GeoBasic "text" é😀 ' * 4096)
        escaped = literal.replace('"', '""')
        compare(runtime, compilers, directory, "long-string-and-comments",
                "'" + "comment " * 4096 + '\r\nDim value = "' + escaped + '"\r\nPrint Len(value)\nPrint Right(value, 3)\n',
                [str(len(literal.encode("utf-16-le")) // 2), "😀 "])
        compare(runtime, compilers, directory, "unicode-ordinal-names", '''Function ſub() As Integer
    Return 7
End Function
Dim ſ = 1
Dim S = 2
Dim café = 3
Print ſ
Print s
Print CAFÉ
Print ſub()
''', ["1", "2", "3", "7"])
        compare(runtime, compilers, directory, "url-text", '''Dim name = "Bath & Wells"
Print name.URLEncode()
Print URLDecode(name.URLEncode()) = name
Function FirstValue(response As HttpResponse, query As String) As String
    Dim values As Dictionary(Of String,String[]) = response.QueryValues()
    Return response.Url & values[query][0]
End Function
Dim response As HttpResponse
Try
    Print FirstValue(response, "name")
Catch error
    Print error.Message
End Try
''', ["Bath%20%26%20Wells", "True", "Cannot access a member of Nothing."])
        rejects(runtime, compilers, directory, "url-encode-number", "Print URLEncode(42)\n", "URLEncode")
        rejects(runtime, compilers, directory, "query-values-argument",
                'Dim response As HttpResponse\nPrint response.QueryValues("name").Count\n', "QueryValues")
        rejects(runtime, compilers, directory, "response-url-assignment",
                'Dim response As HttpResponse\nresponse.Url = ""\n', "read-only")
        compare(runtime, compilers, directory, "batched-output", "Print 1\n" * 1000, ["1"] * 1000)
        # The first 512 tokens end with an escaped string and newline. The next
        # batch must preserve Unicode spelling, mixed newlines and source spans.
        batch = "Dim café١ = 0\r\n" + "".join(
            "\tcafé١ = café١ + 1 ' comment" + ("\r", "\n", "\r\n")[index % 3]
            for index in range(84)
        ) + 'Print "edge ""🚂"""\r\n'
        compare(runtime, compilers, directory, "lexer-batch-boundary",
                batch + "Dim ſ = 2\nPrint café١ + ſ\n", ['edge "🚂"', "86"])
        error_batch = "Dim café١ = 0\n" + "café١ = café١ + 1\n" * 84 + 'Print "edge ""🚂"""\n'
        rejects(runtime, compilers, directory, "lexer-batch-error", error_batch + "Print 1e+\n",
                "exponent", diagnostic_position=(87, 7))
        rejects(runtime, compilers, directory, "type-mismatch", 'Dim amount As Integer = "four"\n', "Integer")
        rejects(runtime, compilers, directory, "unknown-variable", 'Print unknownValue\n', "unknownValue")
        rejects(runtime, compilers, directory, "unterminated-string", 'Print "unfinished\n', "string")
        rejects(runtime, compilers, directory, "wrong-arity", 'Print Len("x", "y")\n', "arguments")
        rejects(runtime, compilers, directory, "missing-return", 'Function Value() As Integer\n    Print 42\nEnd Function\n', "return")
        rejects(runtime, compilers, directory, "out-of-scope", 'If True Then\n    Dim inside = 1\nEnd If\nPrint inside\n', "inside")
        rejects(runtime, compilers, directory, "malformed-exponent", 'Print 1e+\n', "exponent")
        rejects(runtime, compilers, directory, "integer-overflow", 'Print 9223372036854775808\n', "range")
        rejects(runtime, compilers, directory, "mismatched-next", 'For i As Integer = 1 To 3\n    Print i\nNext j\n', "Next i")
        rejects(runtime, compilers, directory, "distinct-unicode-names", 'Dim ſ = 1\nPrint S\n', "Unknown variable")

        source, expected = modular_fixture(directory)
        compare(runtime, compilers, directory, "modular-collections", source, expected)
        nested = directory / "nested"
        nested.mkdir()
        (nested / "Relative.bas").write_text('''Module Relative
    Import "../FixtureModel.bas"
    Function MakeName() As String
        Return FixtureModel.CreateItem("Bath", 5).Describe()
    End Function
End Module
''', encoding="utf-8")
        compare(runtime, compilers, directory, "relative-import", 'Import "nested/Relative.bas"\nPrint Relative.MakeName()\n', ["Bath:5"])
        module_rejections(runtime, compilers, directory)
        language_parity(runtime, compilers, directory)
        compiled_module_parity(runtime, compilers, directory)
        store_parity(runtime, compiled_compiler, directory)
        example_conformance(runtime, compiled_compiler, directory)

        default_source = directory / "default output.bas"
        default_source.write_text("Print 42\n", encoding="utf-8")
        invoke(runtime, "run", COMPILER, stdin=f"{default_source}\n\n")
        default_destination = default_source.with_suffix(".blc")
        invoke(runtime, "check", default_destination)
        assert invoke(runtime, "run", default_destination).stdout.splitlines() == ["42"]
        print("PASS default bytecode output")
        bootstrap(runtime, compiled_compiler, directory)


if __name__ == "__main__":
    main()
