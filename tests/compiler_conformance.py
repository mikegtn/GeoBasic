"""Compare the GeoBasic-written compiler with the reference compiler and VM."""

import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import os
from pathlib import Path
import re
import struct
import subprocess
import sys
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


def compare(runtime, compilers, directory, name, source, expected, *, unordered_from=None, env=None):
    def check_output(lines, *compiler):
        detail = (name, *compiler, lines, expected)
        if unordered_from is None:
            assert lines == expected, detail
        else:
            assert lines[:unordered_from] == expected[:unordered_from], detail
            assert sorted(lines[unordered_from:]) == sorted(expected[unordered_from:]), detail

    path = directory / f"{name}.bas"
    path.write_bytes(source.encode("utf-8"))
    reference = directory / f"{name}-reference.blc"
    invoke(runtime, "compile", path, reference, env=env)
    reference_output = invoke(runtime, "run", reference, env=env).stdout.splitlines()
    check_output(reference_output)
    instructions = invoke(runtime, "disassemble", reference, env=env).stdout

    for index, compiler in enumerate(compilers):
        destination = directory / f"{name}-{index}.blc"
        compile_with(runtime, compiler, path, destination, env=env)
        invoke(runtime, "check", destination, env=env)
        actual_output = invoke(runtime, "run", destination, env=env).stdout.splitlines()
        check_output(actual_output, compiler)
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
    # Serializing this left-associated tree can fail before a missing import
    # would be resolved. Linking retains diagnostic priority.
    additions = " + ".join(["1"] * 300)
    rejects(runtime, compilers, directory, "module-metadata-error-order",
            "Module MetadataFailure\nImport MissingMetadataDependency\n"
            "Function Total() As Integer\n"
            f"Return {additions}\nEnd Function\nEnd Module\n",
            "Cannot import module 'MissingMetadataDependency'", diagnostic_position=(2, 1))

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


def parallel_module_imports(runtime, compilers, directory):
    work = directory / "parallel-module-imports"
    work.mkdir()
    # Pad the two siblings past the minimum combined size for a parallel batch.
    # The routine bodies still exercise ordinary AST construction and linking.
    additions = "        total = total + increment\n" * 320
    padding = "'" + " " * (256 * 1024) + "\n"

    def module_source(name, imports, initial):
        return f"""Module {name}
{imports}
    Function Total() As Integer
        Dim total = {initial}
        Dim increment = 1
{additions}        Return total
    End Function
End Module
""" + padding

    shared = work / "ParallelShared.bas"
    shared.write_text("""Module ParallelShared
    Function Value() As Integer
        Return 7
    End Function
End Module
""", encoding="utf-8")
    left = work / "ParallelLeft.bas"
    left.write_text(module_source("ParallelLeft", "    Import ParallelShared",
                                  "ParallelShared.Value() + 1"), encoding="utf-8")
    right = work / "ParallelRight.bas"
    right_source = module_source("ParallelRight", '    Import "./ParallelShared.bas"',
                                 "ParallelShared.Value() + 2")
    # Exercise resuming the worker's token scan after a text interpolation.
    right_source = right_source.replace("Dim increment = 1", 'Dim increment = ToInt($"{1}")')
    right.write_text(right_source, encoding="utf-8")
    imports = 'Import ParallelLeft\nImport "ParallelRight.bas"\n'
    program = imports + "Print ParallelLeft.Total()\nPrint ParallelRight.Total()\n"
    compare(runtime, compilers, work, "parallel-import-diamond", program, ["328", "329"])

    choice = work / "ParallelChoice.bas"
    choice.write_text(module_source("ParallelChoice", "", "10"), encoding="utf-8")
    invoke(runtime, "compile", choice, choice.with_suffix(".blc"))
    choice.write_text(module_source("ParallelChoice", "", "20"), encoding="utf-8")
    compare(runtime, compilers, work, "parallel-import-compiled-precedence",
            "Import ParallelChoice\n" + program + "Print ParallelChoice.Total()\n",
            ["328", "329", "330"])

    # The first sibling's transitive error must keep its original path and position.
    shared.write_text('Module ParallelShared\n    Import "missing-earlier.bas"\nEnd Module\n',
                      encoding="utf-8")
    for name, later_source in (
        ("later-syntax", right_source.replace("        Return total", "        Return )")),
        ("later-import", module_source("ParallelRight", '    Import "missing-later.bas"', "9")),
    ):
        right.write_text(later_source, encoding="utf-8")
        rejects(runtime, compilers, work, f"parallel-import-{name}", imports + "Print 1\n",
                "Cannot read import 'missing-earlier.bas'", shared, diagnostic_position=(2, 5))

    left.write_text(module_source("ParallelLeft", "    Import ParallelRight", "8"), encoding="utf-8")
    right.write_text(module_source("ParallelRight", "    Import ParallelLeft", "9"), encoding="utf-8")
    rejects(runtime, compilers, work, "parallel-import-cycle", imports + "Print 1\n",
            "Import cycle", right, diagnostic_position=(2, 5))

    left.write_text(module_source("ParallelLeft", "", "8"), encoding="utf-8")
    right.write_text(module_source("ParallelLeft", "", "9"), encoding="utf-8")
    rejects(runtime, compilers, work, "parallel-import-duplicate", imports + "Print 1\n",
            "Module name 'ParallelLeft' is already declared", diagnostic_position=(2, 1))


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
        "everyday-language": [
            "Trains to Bath Spa", "07:30 nearly full, fast train", "08:00 full, fast train",
            "08:13 seats available, calls at all stations", "09:30 plenty of room, fast train",
            "Seats left: 642", "Booked on the 07:30 for 53.60", "Digits in the reference: 6", "Succeeded after 3 tries",
            "Found the name of the account",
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
    ], unordered_from=0)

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
    # The method prints first. Each independent watch can then report in any order.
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
''', ["method own", "generic a.txt", "module a.txt", "module a.txt", "module a.txt"], unordered_from=1)
    for name, source, diagnostic in [
        ("watch-value", 'Print Watch(".", 1)', "Watch"),
        ("watch-arguments", 'Sub Changed(path As String)\nEnd Sub\n".".Watch(Changed, 1, True, 2)', "Watch expects"),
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


def same_rejection(runtime, compilers, directory, name, source, diagnostic):
    """Both compilers must refuse a program at the same place and in the same words."""
    path = directory / f"{name}.bas"
    path.write_text(source, encoding="utf-8")
    # Windows can give the temporary folder a short name, and the diagnostic its long one.
    located = re.compile(re.escape(path.name) + r":(\d+:\d+): (?:error: )?(.+)$", re.MULTILINE)
    reference = invoke(runtime, "check", path, success=False).stderr
    expected = located.search(reference)
    assert expected and diagnostic in expected[2], (name, reference)
    for index, compiler in enumerate(compilers):
        destination = directory / f"{name}-{index}.blc"
        actual = compile_with(runtime, compiler, path, destination, success=False).stderr
        found = located.search(actual)
        assert found and found.groups() == expected.groups(), (name, actual, reference)
        assert not destination.exists(), (name, "failed compile created bytecode")
    print(f"PASS both compilers reject {name} alike")


def function_references(runtime, compilers, directory):
    """Exercise named functions and closures in programs and module metadata."""
    compare(runtime, compilers, directory, "function-references", """Delegate Function Transform(n As Integer) As Integer
Interface Supplier
    Function Invoke() As Integer
End Interface
Function Apply(f As Transform, x As Integer) As Integer
    Return f.Invoke(x)
End Function
Function Pick() As Transform
    Return AddressOf Increment As Transform
End Function
Function Increment(value As Integer) As Integer
    Print "increment"
    Return value + 1
End Function
Function Start() As Integer
    Return 40
End Function
Dim deferred = Pick()
Dim initial = AddressOf Start As Supplier
Print "ready"
Print Apply(AddressOf increment As transform, deferred.Invoke(initial.Invoke()))
Print AddressOf Start As Supplier.Invoke()
Dim Delegate = 4
Dim AddressOf = True
Print AddressOf And Delegate = 4
""", ["ready", "increment", "increment", "42", "40", "True"])

    compare(runtime, compilers, directory, "closure-snapshots", """Delegate Function Calculator(amount As Integer, other As Integer) As Integer
Function MakeCalculator(rate As Integer) As Calculator
    Dim fee = 10
    Dim calculate = Function(units, discount) Captures(Rate As Integer, fee As Integer) As Calculator
        Dim total = units * rate + fee
        Return total - discount
    End Function
    rate = 0
    fee = 0
    Return calculate
End Function
Function Apply(operation As Calculator) As Integer
    Return operation.Invoke(3, 1)
End Function
Dim first = MakeCalculator(2)
Dim second = MakeCalculator(5)
Print Apply(first)
Print Apply(second)
Print first.Invoke(4, 2)
Dim saved = New List(Of Calculator)()
For i As Integer = 1 To 3
    saved.Add(Function(x, y) Captures(i As Integer) As Calculator
        Return x * i - y
    End Function)
Next i
For Each item In saved
    Print item.Invoke(5, 2)
Next item
""", ["15", "24", "16", "3", "8", "13"])

    compare(runtime, compilers, directory, "closure-scalars", """Delegate Function Summary() As String
Dim enabled = True
Dim fare = 7
Dim label As String? = "due"
Dim platform As Integer?
Dim start = MakeDateTime(2026, 7, 1, 8, 30, 0)
Dim delay = Minutes(15)
Dim summaryText = Function() Captures(enabled As Boolean, fare As Double, label As String?, platform As Integer?, start As DateTime, delay As Duration) As Summary
    If enabled And platform = Nothing Then
        Dim arrival = FormatDateTime(start + delay, "HH:mm")
        Return ValueOr(label, "?") & " " & arrival & " " & FormatNumber(fare, "0.00")
    End If
    Return "unexpected"
End Function
label = Nothing
platform = 4
Print summaryText.Invoke()
Dim Captures = Function() Captures() As Summary
    Return "empty"
End Function.Invoke()
Print Captures
""", ["due 08:45 7.00", "empty"])

    compare(runtime, compilers, directory, "closure-nested", """Delegate Function Transform(n As Integer) As Integer
Delegate Function Factory(offset As Integer) As Transform
Dim scale = 3
Dim make = Function(offset) Captures(scale As Integer) As Factory
    Return Function(value) Captures(scale As Integer, offset As Integer) As Transform
        Return value * scale + offset
    End Function
End Function
scale = 9
Dim first = make.Invoke(2)
Dim second = make.Invoke(5)
Print second.Invoke(4)
Print first.Invoke(4)
Function() Captures(scale As Integer) As TransformSource
    Print scale
    Return 0
End Function.Invoke()
Delegate Function TransformSource() As Integer
""", ["17", "14", "9"])

    compare(runtime, compilers, directory, "closure-generic-factory", """Delegate Function Price() As Integer
Function Make(Of T)(label As T, amount As Integer) As Price
    Return Function() Captures(amount As Integer) As Price
        Return amount
    End Function
End Function
Print Make(Of String)("Adult", 120).Invoke()
""", ["120"])

    # A lifted body has no enclosing type parameters. A same-named class must not replace one.
    same_rejection(runtime, compilers, directory, "closure-outer-type", """Delegate Function Price() As Integer
Class T
    Public Function Amount() As Integer
        Return 77
    End Function
End Class
Function Make(Of T)() As Price
    Return Function() Captures() As Price
        Dim item As T = New T()
        Return item.Amount()
    End Function
End Function
Print Make(Of Integer)().Invoke()
""", "An anonymous Function cannot use enclosing type parameter 'T'.")

    module = directory / "FixtureActions.bas"
    module.write_text("""Module FixtureActions
    Delegate Function FormatValue(text As String, copies As Integer) As String
    Function Formatter() As FormatValue
        Return AddressOf Describe As FormatValue
    End Function
    Function Describe(label As String, count As Integer) As String
        Return label & " x " & ToStr(count)
    End Function
    Function WithSuffix(suffix As String) As FormatValue
        Return Function(label, count) Captures(suffix As String) As FormatValue
            Return Describe(label, count) & suffix
        End Function
    End Function
    Delegate Function Predicate(item As RegexMatchResult) As Boolean
    Function HasMatch(found As RegexMatchResult) As Boolean
        Return found <> Nothing
    End Function
    Function Filter() As Predicate
        Return AddressOf HasMatch As Predicate
    End Function
End Module
""", encoding="utf-8")
    program = """Import FixtureActions
Dim formatter = FixtureActions.Formatter()
Print formatter.Invoke("ticket", 2)
formatter = AddressOf FixtureActions.Describe As FixtureActions.FormatValue
Print formatter.Invoke("seat", 3)
Print AddressOf FixtureActions.Describe As FixtureActions.FormatValue.Invoke("pass", 1)
formatter = FixtureActions.WithSuffix(" each")
Print formatter.Invoke("seat", 4)
Dim prefix = "book "
formatter = Function(label, count) Captures(prefix As String) As FixtureActions.FormatValue
    Return prefix & FixtureActions.Describe(label, count)
End Function
Print formatter.Invoke("ticket", 5)
Dim predicate = FixtureActions.Filter()
Print predicate.Invoke(RegexMatch("Bath", "B"))
Print predicate.Invoke(Nothing)
"""
    expected = ["ticket x 2", "seat x 3", "pass x 1", "seat x 4 each", "book ticket x 5", "True", "False"]
    compare(runtime, compilers, directory, "source-function-module", program, expected)
    compiled = module.with_suffix(".blc")
    invoke(runtime, "compile", module, compiled)
    for index, compiler in enumerate(compilers):
        candidate = directory / f"actions-{index}.blc"
        compile_with(runtime, compiler, module, candidate)
        assert_artifact_equal(candidate, compiled)
    module.unlink()
    compare(runtime, compilers, directory, "compiled-function-module", program, expected)

    preamble = """Delegate Function Transform(n As Integer) As Integer
Function PlusOne(x As Integer) As Integer
    Return x + 1
End Function
"""
    target_error = "AddressOf requires a named non-generic Function"
    signature_error = "does not match delegate signature"
    # No final newline. A trailing dot leaves no second token for the member-call lookahead.
    same_rejection(runtime, compilers, directory, "function-ref-trailing-dot",
                   preamble + "Dim f = AddressOf PlusOne As Transform.", "Expected an identifier")
    for name, source, diagnostic in [
        ("wrong-arity", "Delegate Function Pair(a As Integer, b As Integer) As Integer\nDim f = AddressOf PlusOne As Pair", signature_error),
        ("wrong-parameter", "Function Round(x As Double) As Integer\nReturn 1\nEnd Function\nDim f = AddressOf Round As Transform", signature_error),
        ("wrong-result", "Delegate Function Wide(n As Integer) As Double\nDim f = AddressOf PlusOne As Wide", signature_error),
        ("not-a-signature", "Interface Empty\nEnd Interface\nDim f = AddressOf PlusOne As Empty", "requires a delegate signature"),
        ("missing", "Dim f = AddressOf Missing As Transform", target_error),
        ("sub", "Sub Announce(x As Integer)\nEnd Sub\nDim f = AddressOf Announce As Transform", target_error),
        ("generic", "Function Id(Of T)(x As T) As T\nReturn x\nEnd Function\nDim f = AddressOf Id As Transform", target_error),
        ("builtin", "Dim f = AddressOf Len As Transform", target_error),
        ("method", "Class Box\nPublic Function Read(x As Integer) As Integer\nReturn x\nEnd Function\nEnd Class\n"
                   "Dim box = New Box()\nDim f = AddressOf box.Read As Transform", target_error),
        ("generic-delegate", "Delegate Function Mapper(Of T)(x As T) As T", "delegate signature cannot be generic"),
    ]:
        same_rejection(runtime, compilers, directory, f"function-ref-{name}", preamble + source + "\n", diagnostic)

    context = """Delegate Function Transform(n As Integer) As Integer
Delegate Function Pair(a As Integer, b As Integer) As Integer
Const Limit = 5
Dim rate = 2
Dim items = New List(Of Integer)()
"""
    header = "(x) Captures(rate As Integer) As Transform"
    same_rejection(runtime, compilers, directory, "closure-unfinished",
                   context + f"Dim f = Function{header}\nReturn x\n", "Expected End Function.")
    for name, signature, body, diagnostic in [
        ("missing-clause", "(x) As Transform", "Return x", "Expected 'Captures'"),
        ("typed-parameter", "(x As Integer) Captures() As Transform", "Return x", "Expected ')'"),
        ("untyped-capture", "(x) Captures(rate) As Transform", "Return x", "Expected 'As'"),
        ("not-a-delegate", "(x) Captures() As Integer", "Return x", "requires a delegate signature"),
        ("arity", "() Captures() As Transform", "Return 1", "expects 1 parameter for delegate signature"),
        ("duplicate-parameter", "(x, X) Captures() As Pair", "Return x", "Duplicate closure parameter"),
        ("duplicate-capture", "(x) Captures(rate As Integer, RATE As Integer) As Transform",
         "Return x", "Duplicate closure parameter or capture"),
        ("name-conflict", "(RATE) Captures(rate As Integer) As Transform", "Return rate", "Duplicate closure parameter or capture"),
        ("missing-variable", "(x) Captures(absent As Integer) As Transform", "Return x", "requires a visible variable"),
        ("constant", "(x) Captures(Limit As Integer) As Transform", "Return x", "requires a visible variable"),
        ("collection", "(x) Captures(items As List(Of Integer)) As Transform", "Return x", "requires a scalar type"),
        ("collection-as-integer", "(x) Captures(items As Integer) As Transform", "Return x",
         "Closure capture 'items' expects Integer"),
        ("type-mismatch", "(x) Captures(rate As String) As Transform", "Return x", "Closure capture 'rate' expects String, but received Integer"),
        ("implicit", "(x) Captures() As Transform", "Return x * rate", "Unknown variable 'rate'"),
        ("assign", header, "RATE = x\nReturn x", "is read-only"),
        ("shorthand", header, "rate += x\nReturn x", "is read-only"),
        ("counter", header, "For rate = 1 To 2\nNext rate\nReturn x", "is read-only"),
        ("me", header, "Return Me.Amount", "cannot use Me or MyBase"),
        ("mybase", header, "Return MyBase.Amount", "cannot use Me or MyBase"),
        ("return-type", header, 'Return "wrong"', "Return expects Integer"),
        ("fall-through", header, "If x > 0 Then\nReturn x\nEnd If", "must return a value on every path"),
    ]:
        source = f"{context}Dim f = Function{signature}\n{body}\nEnd Function\n"
        same_rejection(runtime, compilers, directory, f"closure-{name}", source, diagnostic)


def everyday_language(runtime, compilers, directory):
    """ElseIf, loop exits, constants and shorthand assignment, added in 0.48."""
    compare(runtime, compilers, directory, "else-if", """Function Band(score As Integer) As String
    If score >= 70 Then
        Return "first"
    ElseIf score >= 60 Then
        Return "second"
    elseif (score >= 50) Then
        Return "third"
    Else If score >= 40 Then
        Return "pass"
    Else
        Return "fail"
    End If
End Function
Sub ElseIf(value As Integer)
    Print value
End Sub
For score As Integer = 75 To 35 Step -10
    Print Band(score)
Next score
Dim elseif = 1
If elseif = 2 Then
    Print "wrong"
ElseIf elseif = 1 Then
    elseif = 3
    ElseIf(4)
    Print elseif
End If
""", ["first", "second", "third", "pass", "fail", "4", "3"])
    clauses = "".join(f"    ElseIf value = {index} Then\n        Return {index} * 10\n" for index in range(1, 80))
    compare(runtime, compilers, directory, "else-if-long", f"""Function Choose(value As Integer) As Integer
    If value = 0 Then
        Return 0
{clauses}    Else
        Return -1
    End If
End Function
Print Choose(0)
Print Choose(33)
Print Choose(79)
Print Choose(80)
""", ["0", "330", "790", "-1"])
    compare(runtime, compilers, directory, "loop-exits", """Sub Exit()
    Print "exit"
End Sub
Dim continue = 0
Exit()
For i As Integer = 1 To 9
    Dim held = i
    If i = 2 Then
        Continue For
    End If
    Dim n = 0
    While True
        n += 1
        If n = 3 Then
            Exit While
        ElseIf i = 4 Then
            Exit For
        End If
        For Each word In Split("a,b", ",")
            If word = "b" Then
                Continue While
            End If
            continue += 1
        Next word
    End While
    Try
        If i = 3 Then
            Continue For
        End If
        Print held
    Finally
        Print "done " & ToStr(i)
        For Each word In Split("a,b", ",")
            Exit For
        Next word
    End Try
Next i
Transaction
    For i As Integer = 1 To 3
        Transaction
            continue += 10
            Exit For
        End Transaction
    Next i
End Transaction
Print continue
""", ["exit", "1", "done 1", "done 3", "14"])
    compare(runtime, compilers, directory, "constants", """Const Rate = 0.2
Const Day = 24 * 60 * 60
Const Place As String = "Bath"
Const Greeting = "Hello, " & Place & "!"
Const Whole As Double = 7
Const Small = -Rate / 2
Const Lowest = -9223372036854775808
Const Flag = Not False And (True Or False)
Const Part = 17 Mod 5 + 17 \\ 5 - 1
Const Mixed = 1.5 + 2 - 0.5 * 2
Function Vat(net As Double) As Double
    Const Extra = 1
    Return net * RATE + Extra
End Function
Function Shadow(rate As Integer) As Integer
    If rate > 0 Then
        Const rate = 5
        Return rate
    End If
    Return rate
End Function
Class Till
    Public Limit As Integer
    Public Property Level As Integer
        Get
            Return Day
        End Get
        Set
            Me.Limit = Value + Day
        End Set
    End Property
End Class
Type Pair
    First As Integer
End Type
Print Vat(50)
Print Day
Print UCase(Greeting)
Print Whole / 2
Print Small
Print Lowest
Print Flag
Print Part
Print Mixed
Print Shadow(1)
Print Shadow(-1)
Print New Till().Level
Select Case 86400
    Case Day
        Print "a day"
End Select
Dim numbers = New Integer[Part]
numbers[Part - 1] = Day
For Each number In numbers
    Dim Place = number
    Print Place
Next number
""", [
        "11", "86400", "HELLO, BATH!", "3.5", "-0.1", "-9223372036854775808", "True", "4", "2.5", "5", "-1",
        "86400", "a day", "0", "0", "0", "86400"])
    (directory / "FixtureUnits.bas").write_text("""Module FixtureUnits
    Const MetresPerMile = 1609.344
    Const Name = "miles"
    Const Double2 As Double = 2
    Class Box(Of T)
        Public Function Size() As Double
            Const Sides = 2
            Return MetresPerMile * Sides
        End Function
    End Class
    Function Metres(miles As Double) As Double
        Dim done = False
        While Not done
            done = True
            Exit While
        End While
        Return miles * MetresPerMile
    End Function
End Module
""", encoding="utf-8")
    module_program = """Import FixtureUnits
Const Name = 1
Const Marathon = FixtureUnits.MetresPerMile * 26.2
Print FixtureUnits.Metres(FixtureUnits.Double2)
Print FixtureUnits.Name
Print Name
Print Marathon > 42164.8 And Marathon < 42164.9
Print New FixtureUnits.Box(Of String)().Size()
"""
    module_output = ["3218.688", "miles", "1", "True", "3218.688"]
    compare(runtime, compilers, directory, "module-constants", module_program, module_output)
    units = directory / "FixtureUnits.bas"
    compiled_units = directory / "FixtureUnits-reference.blc"
    invoke(runtime, "compile", units, compiled_units)
    for index, compiler in enumerate(compilers):
        candidate = directory / f"FixtureUnits-{index}.blc"
        compile_with(runtime, compiler, units, candidate)
        assert_artifact_equal(candidate, compiled_units)
        candidate.unlink()
    compiled_units.rename(directory / "FixtureUnits.blc")
    units.unlink()
    compare(runtime, compilers, directory, "compiled-module-constants", module_program, module_output)

    compare(runtime, compilers, directory, "shorthand-assignment", """Type Person
    Age As Integer
End Type
Class Shelf
    Public Items As Integer[]
    Public Calls As Integer
    Public Property Level As Integer
    Public Sub New()
        Me.Items = New Integer[20]
    End Sub
    Public Function NextIndex() As Integer
        Me.Calls += 1
        Return Me.Calls
    End Function
    Public Function Self() As Shelf
        Me.Calls += 10
        Return Me
    End Function
End Class
Class Crate Inherits Shelf
    Public Sub New()
        MyBase.New()
        MyBase.Calls -= 1
    End Sub
End Class
Dim n = 10
n += 5
n -= 3 - 1
n *= 2 + 1
Let n += 1
Print n
Dim ratio = 9.0
ratio /= 2
Print ratio
Dim text = "a"
text &= "b" & "c"
Print text
Dim shelf As Shelf = New Crate()
shelf.Items[shelf.NextIndex()] += 7
shelf.Items[shelf.NextIndex() + 0] += 1
shelf.Self().Items[shelf.NextIndex()] -= 2
shelf.Self().Level += 1
Print shelf.Items[0]
Print shelf.Items[1] + shelf.Items[12]
Print shelf.Calls
Dim people = New Person[2]
people[2 - 1].Age += 31
Print people[1].Age
""", ["40", "4.5", "abc", "7", "-1", "22", "31"])

    for name, source, diagnostic in (
        ("late-else-if", "If True Then\nPrint 1\nElse\nPrint 2\nElseIf True Then\nPrint 3\nEnd If\n", "Else must be the final clause"),
        ("stray-else-if", "While True\n  ElseIf True Then\nEnd While\n", "must follow the Then part"),
        ("else-if-without-then", "If True Then\nPrint 1\nElseIf 1 = 2\nPrint 3\nEnd If\n", "Expected 'Then'"),
        ("exit-outside", "Print 1\nExit For\n", "Exit For is only permitted inside a For loop"),
        ("continue-other-loop", "For i As Integer = 1 To 2\n  Continue While\nNext i\n", "Continue While is only permitted"),
        ("exit-routine", "Sub S()\n  Exit Sub\nEnd Sub\n", "Expected Exit For or Exit While"),
        ("continue-alone", "While True\n  Continue\nEnd While\n", "Expected Continue For or Continue While"),
        ("exit-finally", "While True\nTry\nPrint 1\nFinally\nExit While\nEnd Try\nEnd While\n", "leave a Finally block"),
        ("constant-assigned", "Const Rate = 1\n Rate = 2\n", "Cannot assign to constant 'Rate'"),
        ("constant-shorthand", "Const Rate = 1\nRate += 2\n", "Cannot assign to constant 'Rate'"),
        ("constant-counter", "Const Rate = 1\nFor Rate = 1 To 2\nNext Rate\n", "Cannot assign to constant 'Rate'"),
        ("module-constant-assigned", "Import FixtureUnits\nFixtureUnits.Name = \"x\"\n", "Cannot assign to constant 'FixtureUnits.Name'"),
        ("module-constant-called", "Import FixtureUnits\nFixtureUnits.Name()\n", "Only a routine or method can be called"),
        ("constant-twice", "Const Rate = 1\nConst rate = 2\n", "'rate' is already declared"),
        ("constant-variable", "Dim rate = 2\nConst Rate = 1\n", "'rate' is already declared"),
        ("constant-routine", "Const Total = 1\nSub Total()\nEnd Sub\n", "'Total' is already declared"),
        ("constant-type", "Const Total = 1\nClass Total\nEnd Class\n", "'Total' is already declared"),
        ("constant-import", "Import FixtureUnits\nConst FixtureUnits = 1\n", "'FixtureUnits' is already declared"),
        ("local-constant-twice", "Sub S(a As Integer)\nConst a = 2\nEnd Sub\n", "'a' is already declared"),
        ("local-constant-variable", "Sub S()\nConst a = 2\nDim a = 1\nEnd Sub\n", "'a' is already declared"),
        ("constant-order", "Const Early = Late\nConst Late = 1\n", "declared before it"),
        ("constant-call", "Const Started = Now()\n", "declared before it"),
        ("constant-comparison", "Const Larger = 2 > 1\n", "declared before it"),
        ("constant-nothing", "Const None = Nothing\n", "Integer, Double, Decimal, String or Boolean"),
        ("constant-other-type", "Const Price As DateTime = 1\n", "Integer, Double, Decimal, String or Boolean"),
        ("constant-mismatch", "Const Price As Integer = 1.5\n", "'Price' expects Integer, but received Double"),
        ("constant-operator", "Const Mixed = 1 & \"a\"\n", "Operator '&' does not accept Integer and String"),
        ("constant-not", "Const Mixed = not 1\n", "Operator 'NOT' does not accept Integer"),
        ("constant-mod", "Const Mixed = 1.5 mod 1\n", "Operator 'MOD' does not accept Double and Integer"),
        ("constant-overflow", "Const Huge = 2 * (9223372036854775807 + 1)\n", "cannot be calculated"),
        ("constant-infinite", "Const Huge = 1e308 * 10\n", "cannot be calculated"),
        ("constant-division", "Const Broken = 1 \\ 0\n", "cannot be calculated"),
        ("constant-without-value", "Const Missing As Integer\n", "requires a value"),
        ("shorthand-target", "Print 1\n1 += 1\n", "assignment target"),
        ("shorthand-type", "Dim n = 1\nn += \"a\"\n", "'+'"),
    ):
        same_rejection(runtime, compilers, directory, name, source, diagnostic)



def text_with_values(runtime, compilers, directory):
    """Text such as $"Platform {number}", added in 0.48."""
    compare(runtime, compilers, directory, "text-with-values", """Enum Status
    Late
End Enum
Function Name(index As Integer) As String
    Return $"train {index}"
End Function
Class Box(Of T)
    Public Item As T
    Public Function Shown(extra As Integer) As String
        Return $"{Me.Item}+{extra}"
    End Function
End Class
Dim number = 4
Dim missing As String?
Dim stations = New Dictionary(Of String, Integer)()
stations["Bath Spa"] = 2
Dim box = New Box(Of String)()
box.Item = "a"
Print $"Platform {number}"
Print $"{number}"
Print $"no values" & "!"
Print $"Fare {12.5}, {number > 10}, {Status.Late}, {missing}"
Print $"He said ""{ Name(number + 1) }"" {{{number}}} {{}}"
Print $"Bath Spa has {stations["Bath Spa"]} platforms"
Print $"outer {$"inner {ToStr(number) & "}"}"} end"
Print $"{number.FormatNumber("000")}" & $"{MakeDate(2026, 7, 1).FormatDateTime("yyyy")}"
Print box.Shown(3)
Print $"🚂 {"café"}: {number * 2}".UCase()\t' an "ordinary" {comment}
Print "a" & $"{number}" = "a4"
""", ["Platform 4", "4", "no values!", "Fare 12.5, False, Status.Late, Nothing", 'He said "train 5" {4} {}',
        "Bath Spa has 2 platforms", "outer inner 4} end", "0042026", "a+3", "🚂 CAFÉ: 8", "True"])
    compare(runtime, compilers, directory, "text-own-names", """Function ToStr(value As Integer) As String
    Return "mine"
End Function
Const Braces = $"{{}}"
Print $"{4}" & ToStr(4) & Braces
""", ["4mine{}"])
    # The pieces of one text must survive the end of a batch of 512 tokens.
    for shift in range(4):
        lines = "Print 1\n" * 168 + "Print " + "1 + " * shift + "2\n"
        compare(runtime, compilers, directory, f"text-lexer-batch-{shift}",
                lines + 'Print $"a{1}b{"c" & $"d{2}e"}f"\n', ["1"] * 168 + [str(shift + 2), "a1bcd2ef"])
    for name, source, diagnostic in [
        ("text-unterminated", 'Dim number = 4\nPrint $"Platform {number"', "Unterminated string literal."),
        ("text-unterminated-expression", 'Print 1 & $"Platform {4\nPrint 1\n', "Unterminated string literal."),
        ("text-unterminated-comment", "Print $\"Platform {4 ' comment }\"\nPrint 1\n", "Unterminated string literal."),
        ("text-unterminated-start", 'Print 1 & $"Platform\n', "Unterminated string literal."),
        ("text-unterminated-end", 'Print 1 & $"Platform {4} and\n', "Unterminated string literal."),
        ("text-unterminated-inner", 'Print $"Platform {4 & $"b {5"}\n', "Unterminated string literal."),
        ("text-closing-brace", 'Print $"Platform {4} ""a}"\n', "Write }} to show a } in text that begins with $."),
        ("text-first-closing-brace", 'Print $"Plat""form}"\n', "Write }} to show a } in text that begins with $."),
        ("text-empty-expression", 'Print $"Platform {}"\n', "Expected an expression between { and }."),
        ("text-two-expressions", 'Print $"Platform {4 5}"\n', "Expected } after the expression, but received '5'."),
        ("text-format", 'Print $"{4.5:0.00}"\n', "Unexpected character ':'. Use a routine such as FormatNumber"),
        ("text-unknown", 'Print $"Platform {unknown}"\n', "unknown"),
        ("text-operator", 'Print $"ab {1 + "x"}"\n', "Operator '+' does not accept Integer and String."),
        ("text-dollar", "Print $4\n", "Unexpected character '$'."),
        ("text-constant", 'Const Name = $"Platform {4}"\n', "constant"),
    ]:
        same_rejection(runtime, compilers, directory, name, source, diagnostic)
    rejects(runtime, compilers, directory, "text-list", 'Print $"ab {New List(Of String)()}"\n', "'ToStr' expects",
            diagnostic_position=(1, 13))


def run_program(runtime, compilers, directory):
    """RunProgram and ProgramResult, added in 0.48. Python is the program that the tests run."""
    def quoted(text):
        return '"' + str(text).replace('"', '""') + '"'

    script = "import sys; sys.stdout.write(sys.argv[1]); sys.stderr.write('low paper'); sys.exit(3)"
    setup = (f"Dim python = {quoted(sys.executable)}\nDim script = New String[3]\nscript[0] = \"-c\"\n"
             f"script[1] = {quoted(script)}\nscript[2] = \"Bath Spa\"\n")
    compare(runtime, compilers, directory, "run-program", setup + """Function Describe(result As ProgramResult) As String
    Return $"{result.ExitCode} {result.Output} {result.ErrorOutput}"
End Function
Class Report(Of T)
    Public Function Text(python As String, script As String[]) As String
        Return python.RunProgram(script).Describe()
    End Function
End Class
Sub Finished(result As ProgramResult)
    Print result.Output
End Sub
Print Describe(RunProgram(python, script))
Print python.RunProgram(script, 30).ExitCode + 1
Dim last As ProgramResult
Print last = Nothing
last = RunProgram(python, script, Minutes(1))
Dim results = New List(Of ProgramResult)()
results.Add(last)
Print results[0].Output.UCase()
Print New Report(Of Integer)().Text(python, script)
Wait(RunProgram(python, script) As ProgramResult, Finished)
""", ["3 Bath Spa low paper", "4", "True", "BATH SPA", "3 Bath Spa low paper", "Bath Spa"])
    environment_script = "import os; print(os.getenv('GEOBASIC_PROGRAM_TEST', 'missing'))"
    environment_setup = (f'Dim python = {quoted(sys.executable)}\nDim script = New String[2]\nscript[0] = "-c"\n'
                         f'script[1] = {quoted(environment_script)}\n')
    compare(runtime, compilers, directory, "set-environment-and-run-program", environment_setup + """Sub Finished(result As ProgramResult)
    Print result.Output.Trim()
End Sub
SetEnvironment("GEOBASIC_PROGRAM_TEST", "Bath Spa")
Print Environment("GEOBASIC_PROGRAM_TEST")
Wait(RunProgram(python, script) As ProgramResult, Finished)
SetEnvironment("GEOBASIC_PROGRAM_TEST", Nothing)
Async(RunProgram(python, script) As ProgramResult, Finished)
""", ["Bath Spa", "Bath Spa", "missing"])
    compare(runtime, compilers, directory, "run-program-own-name", """Function RunProgram(name As String) As String
    Return "own " & name
End Function
Print RunProgram("a")
""", ["own a"])
    for name, source, diagnostic in [
        ("set-environment-arity", 'SetEnvironment("key")\n', "'SetEnvironment' expects 2 arguments, but received 1."),
        ("set-environment-type", 'SetEnvironment("key", 1)\n', "'SetEnvironment' expects String? for argument 2, but received Integer."),
        ("run-program-arity", "Print RunProgram().Output\n", "'RunProgram' expects 1 or 2 or 3 arguments, but received 0."),
        ("run-program-name", "Print RunProgram(4).Output\n", "'RunProgram' expects String for argument 1, but received Integer."),
        ("run-program-arguments", 'Print RunProgram("git", "status").Output\n', "'RunProgram' expects String[] for argument 2, but received String."),
        ("run-program-limit", 'Print "git".RunProgram(Split("a", " "), "60").Output\n',
            "'RunProgram' expects Duration or Number for argument 3, but received String."),
        ("run-program-optional", 'Print RunProgram(Environment("EDITOR")).Output\n', "Use ValueOr to supply a String when it is Nothing."),
    ]:
        same_rejection(runtime, compilers, directory, name, source, diagnostic)
    result = "Dim result As ProgramResult\n"
    rejects(runtime, compilers, directory, "program-result-write", result + 'result.Output = "x"\n', "read-only")
    rejects(runtime, compilers, directory, "program-result-member", result + "Print result.Text\n", "Text")
    rejects(runtime, compilers, directory, "program-result-new", "Print New ProgramResult()\n", "cannot be constructed directly")
    rejects(runtime, compilers, directory, "program-result-class", "Class ProgramResult\nEnd Class\n", "ProgramResult")

    # Only a program can run another program. A module can read a result, and a class of the program can hold
    # a type of a module.
    tools = directory / "ProgramTools.bas"
    refused = "Only a program can use RunProgram, but 'ProgramTools' is a module. Call it in the program and pass the result to the module."
    for index, (body, use) in enumerate([
        ('Function Version() As String\nReturn RunProgram("git").Output\nEnd Function', "Print 1"),
        ('Function Version() As String\nReturn "git".RunProgram().Output\nEnd Function', "Print 1"),
        ('Class Git\nPublic ReadOnly Property Version As String\nGet\nReturn RunProgram("git").Output\nEnd Get\nEnd Property\nEnd Class', "Print 1"),
        ('Sub Finished(result As ProgramResult)\nEnd Sub\nSub Start()\nAsync(RunProgram("git") As ProgramResult, Finished)\nEnd Sub', "Print 1"),
        ('Class Git(Of T)\nPublic Function Version() As String\nReturn "git".RunProgram().Output\nEnd Function\nEnd Class',
            "Print New ProgramTools.Git(Of String)().Version()"),
    ]):
        tools.write_text(f"Module ProgramTools\n{body}\nEnd Module\n", encoding="utf-8")
        rejects(runtime, compilers, directory, f"module-run-program-{index}", f"Import ProgramTools\n{use}\n", refused, tools)
    tools.write_text('Module ProgramTools\nSub Configure()\nSetEnvironment("key", "value")\nEnd Sub\nEnd Module\n',
                     encoding="utf-8")
    rejects(runtime, compilers, directory, "module-set-environment", "Import ProgramTools\nProgramTools.Configure()\n",
            "Only a program can use SetEnvironment, but 'ProgramTools' is a module. Set it in the program before calling the module.",
            tools)
    tools.write_text("Module ProgramTools\nClass Item\nEnd Class\nFunction Report(result As ProgramResult) As String\n"
                     "Return result.Output\nEnd Function\nEnd Module\n", encoding="utf-8")
    compare(runtime, compilers, directory, "module-reads-program-result", "Import ProgramTools\n" + setup + """Function Shown(text As String) As String
    Return text & "!"
End Function
Class Crate(Of T)
    Public Function Text(python As String, script As String[]) As String
        Return ProgramTools.Report(python.RunProgram(script)).Shown()
    End Function
End Class
Print New Crate(Of ProgramTools.Item)().Text(python, script)
""", ["Bath Spa!"])
    tools.unlink()


def watch_subdirectories(runtime, compilers, directory):
    """The Watch option for subdirectories, added in 0.48."""
    changed = "Sub Changed(path As String)\n    Print path.FileName()\nEnd Sub\n"
    compare(runtime, compilers, directory, "watch-subdirectories", changed + """Dim folder = CreateTempDirectory()
Dim inside = folder.JoinPath("inside")
CreateDirectory(inside)
folder.Watch(Changed, 0.5, True)
Watch(folder, Changed, Seconds(0.5), Len(inside) = 0)
WriteText(inside.JoinPath("a.txt"), "1")
""", ["a.txt"])
    compare(runtime, compilers, directory, "watch-subdirectories-only", """Sub Changed(path As String)
    Print path.FileName()
    StopWatching(path.ParentDirectory().ParentDirectory())
End Sub
Dim folder = CreateTempDirectory()
CreateDirectory(folder.JoinPath("inside"))
Watch(folder, Changed, True)
WriteText(folder.JoinPath("inside").JoinPath("a.txt"), "1")
""", ["a.txt"])
    expects = "Watch expects a path and a handler, then optionally a timeout and True to include subdirectories."
    for name, call, diagnostic in [
        ("watch-no-handler", 'Watch(".")', expects),
        ("watch-too-many", 'Watch(".", Changed, 1, True, 2)', expects),
        ("watch-timeout-type", 'Watch(".", Changed, "1")', "Watch timeout must be a Duration or number of seconds."),
        ("watch-timeout-last", 'Watch(".", Changed, True, 1)', "Watch timeout must be a Duration or number of seconds."),
        ("watch-option-type", '".".Watch(Changed, 1, 2)', "Watch includeSubdirectories expects Boolean, but received Integer."),
        ("watch-as-value", 'Print Watch(".", 1)', "Watch is a statement which takes a path and a handler, then optionally"),
    ]:
        same_rejection(runtime, compilers, directory, name, changed + call + "\n", diagnostic)


def patterns(runtime, compilers, directory):
    compare(runtime, compilers, directory, "regular-expressions", r'''Function Platform(found As RegexMatchResult) As String
    Return ValueOr(found.Group("platform"), "missing")
End Function

Dim results = New List(Of RegexMatchResult)()
results.Add("Up PAD:42".RegexMatch("[A-Z]+:(?<platform>[0-9]+)"))
Dim found = results[0]
Print Platform(found)
Print found.Value
Print found.Index
Print found.Length
Print found.GroupCount
Print ValueOr(found.Group(0), "missing")
Print RegexMatch("PAD", "[0-9]+") = Nothing
Print RegexReplace("PAD:42 BRI:5", "([A-Z]+):([0-9]+)", "$2-$1")
Print GlobMatch("report.TXT", "*.txt", True)
''', ["42", "PAD:42", "3", "6", "2", "PAD:42", "True", "42-PAD 5-BRI", "True"])
    rejects(runtime, compilers, directory, "regex-match-constructor",
            "Dim result = New RegexMatchResult()\n", "cannot be constructed directly")
    rejects(runtime, compilers, directory, "regex-read-only",
            'Dim result = RegexMatch("f", "f")\nresult.Index = 1\n', "read-only")


def everyday_library(runtime, compilers, directory):
    """Arguments, exit codes, random values, number formats, time zones and ValueOr, added in 0.48."""
    compare(runtime, compilers, directory, "command-line", """Function Count(values As String[]) As Integer
    Return values.Length
End Function
Print Count(Arguments())
Print Arguments().Len
Dim arguments = Arguments()
Print arguments.Length
SetExitCode(0)
""", ["0", "0", "0"])
    compare(runtime, compilers, directory, "random-values", """Dim roll = RandomInteger(2, 2)
Print roll + 1
Dim part As Double = RandomDouble()
Print part >= 0 And part < 1
Dim key = RandomBytes(16)
Print key.Length
Print 3.RandomInteger(3)
""", ["3", "True", "16", "3"])
    compare(runtime, compilers, directory, "number-formats", """Dim fare = 1234.5
Print fare.FormatNumber("N2")
Print FormatNumber(7, "000")
Print Round(2.71828, 3)
Print Round(2.5)
Print fare.Round(0) + 1
""", ["1,234.50", "007", "2.718", "2", "1235"])
    compare(runtime, compilers, directory, "time-zones", """Const Zone = "Europe/London"
Dim clock = MakeDateTime(2026, 7, 1, 8, 30, 0).ToTimeZone(Zone)
Print FormatDateTime(clock, "HH:mm")
Print Hour(clock.FromTimeZone(Zone))
Print Len(LocalTimeZone()) > 0
""", ["09:30", "8", "True"])
    compare(runtime, compilers, directory, "value-or", """Sub Sign(key As String, retries As Integer)
    Print key & ToStr(retries)
End Sub
Dim missing As String?
Dim count As Integer? = 4
Sign(ValueOr(missing, "none"), count.ValueOr(3))
Sign(ValueOr("plain", "none"), ValueOr(7, 3))
Dim values As String[]
Print ValueOr(ArrayLen(values), 0) + 1
""", ["none4", "plain7", "1"])
    compare(runtime, compilers, directory, "own-library-names", """Function ValueOr(value As Integer, other As Integer) As Integer
    Return value * other
End Function
Function Arguments() As String
    Return "mine"
End Function
Dim randomBytes = 2
Print ValueOr(3, randomBytes)
Print Arguments()
""", ["6", "mine"])

    optional = "Dim text As String?\nDim count As Integer?\nDim values As Integer[]\n"
    text = "Use ValueOr to supply a String when it is Nothing."
    number = "Use ValueOr to supply an Integer when it is Nothing."
    for name, source, diagnostic in [
        ("arguments-arity", "Print Arguments(1).Length\n", "'Arguments' expects 0 arguments, but received 1."),
        ("arguments-type", "Dim count As Integer = Arguments()\n", "expects Integer, but received String[]."),
        ("exit-code-arity", "SetExitCode()\n", "'SetExitCode' expects 1 arguments, but received 0."),
        ("exit-code-type", 'SetExitCode("1")\n', "'SetExitCode' expects Integer for argument 1, but received String."),
        ("random-integer-type", "Print RandomInteger(1, 6.5)\n", "expects Integer for argument 2, but received Double."),
        ("random-double-arity", "Print RandomDouble(6)\n", "expects 0 arguments, but received 1."),
        ("random-bytes-type", 'Print RandomBytes("4").Length\n', "expects Integer for argument 1, but received String."),
        ("round-arity", "Print Round()\n", "'Round' expects 1 or 2 arguments, but received 0."),
        ("round-places", "Print Round(1.5, 1.5)\n", "'Round' expects Integer for argument 2, but received Double."),
        ("round-text", 'Print Round("1.5")\n', "'Round' expects Number for argument 1, but received String."),
        ("format-number-text", 'Print FormatNumber("1", "N2")\n', "expects Number for argument 1, but received String."),
        ("format-number-arity", "Print FormatNumber(1)\n", "expects 2 arguments, but received 1."),
        ("time-zone-text", 'Print ToStr(ToTimeZone("now", "UTC"))\n', "expects DateTime for argument 1, but received String."),
        ("time-zone-arity", "Print ToStr(UtcNow().FromTimeZone())\n", "expects 2 arguments, but received 1."),
        ("value-or-nothing", 'Print ValueOr(Nothing, "x")\n',
         "'ValueOr' expects (String?, String) or (Integer?, Integer), but received (Nothing, String)."),
        ("value-or-mixed", optional + "Print ValueOr(text, 3)\n", "but received (String?, Integer)."),
        ("value-or-decimal", "Dim amount As Decimal?\nPrint ValueOr(amount, 1.0)\n",
         "or (Decimal?, Decimal), but received (Decimal?, Double)."),
        ("value-or-double", "Print ValueOr(1.5, 2.5)\n", "but received (Double, Double)."),
        ("value-or-arity", 'Print ValueOr("x")\n', "'ValueOr' expects 2 arguments, but received 1."),
        ("optional-variable", optional + "Dim key As String = text\n", "expects String, but received String?. " + text),
        ("optional-assignment", optional + "Dim total = 1\ntotal = count\n", "expects Integer, but received Integer?. " + number),
        ("optional-argument", optional + "Sub Sign(key As String)\nEnd Sub\nSign(text)\n", text),
        ("optional-return", optional + "Function Size(sizes As Integer[]) As Integer\n    Return sizes.Len\nEnd Function\n", number),
        ("optional-loop", optional + "For i As Integer = 1 To ArrayLen(values)\nNext i\n", number),
        ("optional-double", optional + "Dim size As Double = count\n", number),
        ("optional-routine", optional + "Print Trim(text)\n",
         "'Trim' expects String for argument 1, but received String?. " + text),
        ("optional-number", optional + "Print Sqrt(count)\n", number),
        ("optional-date", optional + "Print ToStr(Days(count))\n", number),
        ("optional-file", optional + "Print FileExists(text)\n", text),
        ("optional-list-index", optional + "Dim names = New List(Of String)()\nPrint names[count]\n", number),
        ("optional-other-type", optional + "Dim total As Integer = text\n", "expects Integer, but received String?."),
    ]:
        same_rejection(runtime, compilers, directory, name, source, diagnostic)
    rejects(runtime, compilers, directory, "optional-method-argument",
            optional + "Dim names = New List(Of String)()\nnames.Add(text)\n", text)


def compiled_module_parity(runtime, compilers, directory):
    source = directory / "ParityLibrary.bas"
    source.write_text('''Module ParityLibrary
    Const Prefix = "Train"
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
    Function Describe(Of T)(value As T) As String
        Return $"{Prefix} {value}"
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
Print ParityLibrary.Describe("Bath")
'''
    installed = directory / "ParityLibrary.blc"
    for index, module in enumerate(compiled_modules):
        installed.write_bytes(module.read_bytes())
        compare(runtime, compilers, directory, f"compiled-consumer-{index}",
                consumer, ["4", "Bath", "7", "Wells", "Train Bath"])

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


def named_import_lookup(runtime, compilers, directory):
    work = directory / "named-import-fixture"
    work.mkdir()
    source = work / "sAmPlE.BAS"
    sample = 'Module Sample\nFunction Value() As String\nReturn "source"\nEnd Function\nEnd Module\n'
    source.write_text(sample, encoding="utf-8")
    (work / "CAFÉ.BaS").write_text('Module Café\nFunction Value() As Integer\nReturn 42\nEnd Function\nEnd Module\n',
                                  encoding="utf-8")
    # Ordinal case folding treats a long s as distinct from ASCII S.
    (work / "ſAMPLE.blc").write_bytes(b"this is not a GeoBasic artifact")
    consumer = "Import sample\nImport café\nPrint Sample.Value()\nPrint CAFÉ.Value()\n"
    compare(runtime, compilers, work, "named-import-case", consumer, ["source", "42"])

    duplicate_source = work / "SAMPLE.bas"
    if duplicate_source.exists():
        print("SKIP case-only import collisions on a case-insensitive filesystem")
        return

    duplicate_source.write_bytes(source.read_bytes())
    rejects(runtime, compilers, work, "named-import-source-collision",
            consumer, "More than one source file", diagnostic_position=(1, 1))
    reference_output = work / "reference-collision.blc"
    invoke(runtime, "compile", work / "named-import-source-collision.bas", reference_output, success=False)
    assert not reference_output.exists()

    compiled = work / "SaMpLe.BlC"
    source.write_text(sample.replace('"source"', '"compiled"'), encoding="utf-8")
    invoke(runtime, "compile", source, compiled)
    source.write_text(sample, encoding="utf-8")
    compare(runtime, compilers, work, "named-import-compiled-over-collision", consumer, ["compiled", "42"])

    (work / "SAMPLE.blc").write_bytes(compiled.read_bytes())
    rejects(runtime, compilers, work, "named-import-compiled-collision",
            consumer, "More than one compiled file", diagnostic_position=(1, 1))
    invoke(runtime, "compile", work / "named-import-compiled-collision.bas", reference_output, success=False)
    assert not reference_output.exists()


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
    parser.add_argument("--function-references", action="store_true", help="run just named functions, closures and module parity")
    parser.add_argument("--everyday-language", action="store_true",
                        help="run just ElseIf, loop exits, constants and shorthand assignment")
    parser.add_argument("--everyday-library", action="store_true",
                        help="run just arguments, random values, number formats, time zones and ValueOr")
    parser.add_argument("--patterns", action="store_true", help="run just regular expressions and glob matching")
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
        if args.function_references:
            function_references(runtime, compilers, directory)
            return
        if args.patterns:
            patterns(runtime, compilers, directory)
            return
        if args.everyday_language or args.everyday_library:
            if args.everyday_language:
                everyday_language(runtime, compilers, directory)
                text_with_values(runtime, compilers, directory)
            if args.everyday_library:
                everyday_library(runtime, compilers, directory)
                run_program(runtime, compilers, directory)
                watch_subdirectories(runtime, compilers, directory)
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
        # This also crosses a metadata buffer boundary with control characters,
        # JSON-sensitive punctuation, supplementary text and tagged Doubles.
        literal = 'café 🚂\t\\<>&\'+"quoted"'
        escaped = literal.replace('"', '""')
        compare(runtime, compilers, directory, "lexer-batch-boundary",
                batch + "Dim ſ = 2\nPrint café١ + ſ\n"
                f'Dim metadataText = "{escaped}"\nPrint Len(metadataText)\n'
                "Print 1e-310 > 0.0\nPrint -0.0 = 0.0\n",
                ['edge "🚂"', "86", str(len(literal.encode("utf-16-le")) // 2), "True", "True"])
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
        parallel_module_imports(runtime, compilers, directory)
        language_parity(runtime, compilers, directory)
        function_references(runtime, compilers, directory)
        everyday_language(runtime, compilers, directory)
        text_with_values(runtime, compilers, directory)
        everyday_library(runtime, compilers, directory)
        patterns(runtime, compilers, directory)
        run_program(runtime, compilers, directory)
        watch_subdirectories(runtime, compilers, directory)
        named_import_lookup(runtime, compilers, directory)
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
