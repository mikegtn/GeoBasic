using GeoBasic.Core;

if (args is ["--data-foundations", var fixtures])
{
    DataFoundationTests.Run(fixtures);
    Console.WriteLine("PASS Decimal artifacts and raw XLSX and CSV readers");
    return 0;
}

if (args is ["--tk-bridge-fixture", var mode])
{
    TkUiBackendTests.RunFixture(mode);
    return 0;
}

if (args is ["--child-program", .. var childArguments])
    return RunProgramTests.Child(childArguments);

if (args is ["--native-win32"])
{
    Win32UiBackendTests.NativeFixture();
    return 0;
}

if (args is ["--file-operations"])
{
    FileOperationTests.RunAll();
    Console.WriteLine("PASS file operations");
    return 0;
}

if (args is ["--ui-responsive"])
{
    UiResponsiveTests.PropertyAndMarkup();
    UiResponsiveTests.WindowsLayout();
    UiResponsiveTests.GridsAndNesting();
    UiResponsiveTests.TerminalLayout();
    UiResizeTests.Run();
    UiResponsiveTests.WrappedRows();
    Console.WriteLine("PASS responsive UI containers");
    return 0;
}

if (args is ["--database-conformance"])
{
    DatabaseConformanceTests.RunConfigured();
    return 0;
}

if (args is ["--api-conformance"])
{
    MathLibraryTests.Run();
    ApiTransportTests.Run();
    ApiLanguageTests.Run();
    InferenceTests.Run();
    InferenceToolTests.Run();
    InferenceStreamingTests.Run();
    InferenceConversationTests.Run();
    InferenceExtensionTests.Run();
    Console.WriteLine("PASS Math, API and Inference (source and bytecode)");
    return 0;
}

if (args is ["--ui-canvas-conformance"])
{
    UiCanvasTests.Run();
    UiCanvasSecretTests.Run();
    UiCanvasInputTests.Run();
    TkUiBackendTests.ProtocolFixture();
    Console.WriteLine("PASS toolkit-neutral canvas, input and secret dialogs (source and bytecode)");
    return 0;
}

if (args is ["--select-case-conformance"])
{
    SelectCaseTests.Run();
    Console.WriteLine("PASS Select Case in source and bytecode");
    return 0;
}

// Names one group, such as ElseIfClauses, to run it alone.
if (args is ["--everyday-language", .. var groups])
{
    var everyday = new Dictionary<string, Action>
    {
        [nameof(EverydayLanguageTests.ElseIfClauses)] = EverydayLanguageTests.ElseIfClauses,
        [nameof(EverydayLanguageTests.LoopExits)] = EverydayLanguageTests.LoopExits,
        [nameof(EverydayLanguageTests.LoopExitsThroughProtectedBlocks)] = EverydayLanguageTests.LoopExitsThroughProtectedBlocks,
        [nameof(EverydayLanguageTests.NativeLoopExits)] = EverydayLanguageTests.NativeLoopExits,
        [nameof(EverydayLanguageTests.Constants)] = EverydayLanguageTests.Constants,
        [nameof(EverydayLanguageTests.ModuleConstants)] = EverydayLanguageTests.ModuleConstants,
        [nameof(EverydayLanguageTests.SessionConstants)] = EverydayLanguageTests.SessionConstants,
        [nameof(EverydayLanguageTests.ShorthandAssignment)] = EverydayLanguageTests.ShorthandAssignment,
        [nameof(EverydayLanguageTests.TextWithValues)] = EverydayLanguageTests.TextWithValues,
        [nameof(EverydayLanguageTests.EarlierNames)] = EverydayLanguageTests.EarlierNames,
        [nameof(EverydayLanguageTests.FunctionReferences)] = EverydayLanguageTests.FunctionReferences
    };
    return RunGroups(everyday, groups);
}

if (args is ["--everyday-library", .. var libraryGroups])
{
    var library = new Dictionary<string, Action>
    {
        [nameof(EverydayLibraryTests.ReadingArguments)] = EverydayLibraryTests.ReadingArguments,
        [nameof(EverydayLibraryTests.ExitCodes)] = EverydayLibraryTests.ExitCodes,
        [nameof(EverydayLibraryTests.SessionArguments)] = EverydayLibraryTests.SessionArguments,
        [nameof(EverydayLibraryTests.RandomValues)] = EverydayLibraryTests.RandomValues,
        [nameof(EverydayLibraryTests.NumberFormatting)] = EverydayLibraryTests.NumberFormatting,
        [nameof(EverydayLibraryTests.TimeZones)] = EverydayLibraryTests.TimeZones,
        [nameof(EverydayLibraryTests.OptionalValues)] = EverydayLibraryTests.OptionalValues
    };
    foreach (var (name, run) in RunProgramTests.Groups)
        library[name] = run;
    return RunGroups(library, libraryGroups);
}

if (args is ["--patterns"])
{
    PatternTests.Run();
    Console.WriteLine("PASS regular expressions and glob matching");
    return 0;
}

if (args is ["--credentials-conformance"])
{
    CredentialTests.Run();
    Console.WriteLine("PASS Credentials module (source, bytecode and imported modules)");
    return 0;
}

// Writes to the credential store of the signed-in user, so it runs only when asked for.
if (args is ["--credential-store"])
{
    CredentialTests.RealStore();
    Console.WriteLine("PASS operating system credential store");
    return 0;
}

if (args is ["--url-conformance"])
{
    UrlTests.EncodingAndDecoding();
    UrlTests.LanguageCalls();
    UrlTests.ResponseAddress();
    Console.WriteLine("PASS URL encoding, response addresses and query values (source and bytecode)");
    return 0;
}

if (args is ["--map-conformance"])
{
    MapLanguageTests.Run();
    MapGeometryTests.Run();
    MapTilesTests.Run();
    MapLeafletTests.Run();
    Console.WriteLine("PASS portable Map module (source, bytecode, geometry, tiles and Leaflet)");
    return 0;
}

if (args is ["--m41-conformance"])
{
    UiCanvasTests.RunWeb();
    McpTests.BinaryMedia();
    Console.WriteLine("PASS web canvas and binary MCP media (source and bytecode)");
    return 0;
}

if (args is ["--m42-conformance"])
{
    LocalInferenceTests.Run();
    Console.WriteLine("PASS hardware-aware local inference (source and bytecode)");
    return 0;
}

if (args is ["--distribution-conformance"])
{
    ModuleStoreTests.Run();
    ModuleRepositoryTests.Run();
    Console.WriteLine("PASS installed module lifecycle, dependency validation, named imports and the module repository");
    return 0;
}

if (args is ["--environment"])
{
    EnvironmentTests.Run();
    Console.WriteLine("PASS environment variables (source and bytecode)");
    return 0;
}

if (args is ["--compiler-primitives"])
{
    CompilerPrimitiveTests.BinaryCapacity();
    CompilerPrimitiveTests.McpMediaCapacity();
    CompilerPrimitiveTests.BinaryEncodingAndHashing();
    CompilerPrimitiveTests.BinaryEqualityAndSlices();
    CompilerPrimitiveTests.BinaryPacking();
    CompilerPrimitiveTests.CharacterAndPathOperations();
    CompilerPrimitiveTests.PrimitiveFailures();
    StringNativeTests.CharacterPrimitiveParity();
    Console.WriteLine("PASS compiler primitives and binary capacity");
    return 0;
}

var tests = new (string Name, string Source, string? Output, string? Error)[]
{
    ("exception handling keywords are reserved", "Dim Finally = 0", null, "identifier"),
    ("try needs a handler or finally", "Try\nEnd Try", null, "Catch or Finally"),
    ("try rejects duplicate catch", "Try\nCatch\nCatch\nEnd Try", null, "one Catch"),
    ("try rejects catch after finally", "Try\nFinally\nCatch\nEnd Try", null, "before Finally"),
    ("catch accepts only the built-in exception type", "Try\nCatch error As Integer\nEnd Try", null, "Exception"),
    ("throw expression must be string or exception", "Throw 42", null, "String or Exception"),
    ("bare throw requires a catch", "Throw", null, "Catch"),
    ("catch variable is read-only", "Try\nCatch error\nerror = New Exception(\"bad\")\nEnd Try", null, "read-only"),
    ("exception properties are read-only", "Dim error = New Exception(\"bad\")\nerror.Message = \"new\"", null, "read-only"),
    ("catch variable has local scope", "Try\nCatch error\nEnd Try\nPrint error.Message", null, "Unknown variable"),
    ("try locals are hidden from catch", "Try\nDim local = 1\nCatch\nPrint local\nEnd Try", null, "Unknown variable"),
    ("finally locals are hidden after try", "Try\nFinally\nDim local = 1\nEnd Try\nPrint local", null, "Unknown variable"),
    ("return in finally is forbidden", "Function Value() As Integer\nTry\nReturn 1\nFinally\nIf True Then\nReturn 2\nEnd If\nEnd Try\nEnd Function", null, "Finally"),
    ("function with normal catch path needs return", "Function Value() As Integer\nTry\nReturn 1\nCatch\nPrint \"error\"\nEnd Try\nEnd Function", null, "return"),
    ("exception names are reserved against custom type declarations", "Class Exception\nEnd Class", null, "built-in"),
    ("exception constructor requires a message", "Dim error = New Exception()", null, "expects 1"),
    ("exception constructor message must be a string", "Dim error = New Exception(123)", null, "String"),
    ("exception member properties take precedence over routine calls", "Function Message(x As Exception) As Integer\nReturn 1\nEnd Function\nDim error = New Exception(\"test\")\nPrint error.Message()", null, "not a method"),
    ("receiver-style library calls and array aliases", """
        Dim text As String = " hello "
        Print text.Trim().UCase().Len()
        Print text.Trim().Replace("ell", "ipp")
        Dim values = New Integer[0]
        Dim appended = values.Append(7).ArrayAppend(8)
        Print appended.Len()
        Print appended.Sum()
        Print appended.Concat(appended).Reverse()[0]
        Print values.Length
        Dim date = MakeDate(2025, 1, 20)
        Print date.Year()
        Print "15".ToInt().ToStr()
        Print ParseJson("{""value"":42}").JsonGet("value").JsonInt()
        """, "5\nhippo\n2\n15\n8\n0\n2025\n15\n42", null),
    ("receiver-style user routines and actual class method precedence", """
        Function Twice(value As Integer) As Integer
            Return value * 2
        End Function
        Function Len(other As String) As Integer
            Return 99
        End Function
        Class Box
            Public Function Len() As Integer
                Return 5
            End Function
        End Class
        Dim number = 8
        Print number.Twice()
        Print "test".Len()
        Dim item = New Box()
        Print item.Len()
        """, "16\n99\n5", null),
    ("receiver-style argument type checked", """
        Dim number As Integer = 42
        Print number.Trim()
        """, null, "String"),
    ("receiver-style arguments counted", """
        Dim text = "test"
        Print text.Left()
        """, null, "expects 2 arguments"),
    ("receiver expression evaluated once before the remaining arguments", """
        Function Receiver() As String
            Print "receiver"
            Return "abcd"
        End Function
        Function Argument() As Integer
            Print "argument"
            Return 2
        End Function
        Print Receiver().Left(Argument())
        """, "receiver\nargument\nab", null),
    ("receiver-style cannot bypass private members", """
        Function Len(item As Box) As Integer
            Return 42
        End Function
        Class Box
            Private Function Len() As Integer
                Return 5
            End Function
        End Class
        Dim item = New Box()
        Print item.Len()
        """, null, "private"),
    ("typed expressions", """
        Dim Number As Integer = 3
        Dim factor = 2.5
        Print number * factor
        Print "BASIC" & "!"
        Print Number >= 3 And True
        """, "7.5\nBASIC!\nTrue", null),
    ("structured control flow", """
        Dim total As Integer = 0
        For i As Integer = 1 To 4
            total = total + i
        Next i
        While total > 0
            total = total - 2
        End While
        If total = 0 Then
            Print "done"
        Else
            Print "wrong"
        End If
        """, "done", null),
    ("recursive function", """
        Function Factorial(n As Integer) As Integer
            If n <= 1 Then
                Return 1
            End If
            Return n * Factorial(n - 1)
        End Function
        Print factorial(5)
        """, "120", null),
    ("class state, auto and computed properties, aliases", """
        Class Counter
            Private count As Integer
            Public Property Name As String
            Public Sub New(name As String)
                Me.Name = name
                Me.count = 0
            End Sub
            Public Sub Increment(amount As Integer)
                Me.count = Me.count + amount
            End Sub
            Public ReadOnly Property Value As Integer
                Get
                    Return Me.count
                End Get
            End Property
        End Class
        Dim visits As Counter = New Counter("Website visits")
        Dim second = New Counter("Second")
        Dim alias As Counter = visits
        alias.Increment(5)
        visits.Increment(10)
        visits.Name = "Visits"
        Print visits.Name
        Print alias.Value
        Print second.Value
        """, "Visits\n15\n0", null),
    ("custom property setter", """
        Class Box
            Private stored As Integer
            Public Property Value As Integer
                Get
                    Return Me.stored
                End Get
                Set
                    Me.stored = Value * 2
                End Set
            End Property
        End Class
        Dim box As Box = New Box()
        box.Value = 4
        Print box.Value
        """, "8", null),
    ("static assignment error before output", """
        Print "must not appear"
        Dim number As Integer = "wrong"
        """, null, "Integer"),
    ("static private access error", """
        Class Item
            Private secret As Integer
        End Class
        Dim item As Item = New Item()
        Print item.secret
        """, null, "private"),
    ("static read-only assignment error", """
        Class Item
            Public ReadOnly Property Value As Integer
                Get
                    Return 1
                End Get
            End Property
        End Class
        Dim x As Item = New Item()
        x.Value = 5
        """, null, "read-only"),
    ("static bad argument", """
        Sub Show(n As Integer)
            Print n
        End Sub
        Show("wrong")
        """, null, "Integer"),
    ("nothing dereference", """
        Class Item
            Public Property Value As Integer
        End Class
        Dim item As Item
        Print item.Value
        """, null, "Nothing"),
    ("numeric widening through parameters, returns and properties", """
        Class Probe
            Public Property Amount As Double
            Public Function Scaled(n As Double) As Double
                Return n / 2
            End Function
        End Class
        Dim probe = New Probe()
        probe.Amount = 5
        Dim result = probe.Scaled(probe.Amount)
        Print result
        result = 4
        Print result / 2
        """, "2.5\n2", null),
    ("class references, forward declarations and Nothing", """
        Dim journey = New Journey()
        Dim departure = New Station()
        journey.Origin = departure
        Print journey.Origin = departure
        Print journey.Origin = Nothing
        Print journey.Destination = Nothing
        Dim destination = journey.Destination
        destination = New Station()
        Print destination <> journey.Origin
        Class Journey
            Public Property Origin As Station
            Public Property Destination As Station
        End Class
        Class Station
            Public Property Name As String
        End Class
        """, "True\nFalse\nTrue\nTrue", null),
    ("descending loop and block-scoped declarations", """
        Dim total As Integer
        For n As Integer = 5 To 1 Step -2
            Dim addend = n
            total = total + addend
        Next
        Print total
        """, "9", null),
    ("small and larger lexical scopes preserve case-insensitive bindings and shadowing", """
        Function Total(a As Integer, b As Integer, c As Integer, d As Integer, e As Integer, f As Integer) As Integer
            Dim v1 = a + B
            Dim v2 = c + D
            Dim v3 = e + F
            Dim v4 = v1 + v2 + v3
            Dim v5 = 100
            Try
                If v4 > 0 Then
                    Dim v5 = v4 + 1
                    v4 = v5 + 1
                    Dim inner1 As Integer = 1
                    Dim inner2 As Integer = 2
                    Dim inner3 As Integer = 3
                    Dim inner4 As Integer = 4
                    Dim inner5 As Integer = 5
                    v4 = v4 + INNER1 + inner2 + Inner3 + inner4 + inner5
                End If
            Finally
                v4 = v4 + 1
            End Try
            Return V4 + v5
        End Function
        Print Total(1, 2, 3, 4, 5, 6)
        Print Total(10, 2, 3, 4, 5, 6)
        """, "139\n148", null),
    ("boolean short-circuit and integer arithmetic", """
        Print False And (1 / 0 > 2)
        Print True Or (1 / 0 > 2)
        Print -7 \ 3
        Print -7 Mod 3
        Print 9223372036854775807 > 9223372036854775806
        Print -9223372036854775808
        """, "False\nTrue\n-2\n-1\nTrue\n-9223372036854775808", null),
    ("case-insensitive duplicate variable", """
        Dim Count As Integer
        Dim count As Double
        """, null, "already declared"),
    ("function must return on every path", """
        Function GetNumber(choice As Boolean) As Integer
            If choice Then
                Return 1
            End If
        End Function
        """, null, "every path"),
    ("unknown member", """
        Class Probe
        End Class
        Dim p As Probe = New Probe()
        Print p.Value
        """, null, "no member"),
    ("private constructor", """
        Class Probe
            Private Sub New()
            End Sub
        End Class
        Dim p = New Probe()
        """, null, "private"),
    ("integer overflow", """
        Print 9223372036854775807 + 1
        """, null, "overflow"),
    ("zero loop step", """
        For i As Integer = 1 To 3 Step 0
            Print i
        Next
        """, null, "zero"),
    ("inclusive integer boundary loops", """
        Dim i As Integer
        For i = 9223372036854775807 To 9223372036854775807
            Print i
        Next
        Print i
        For j As Integer = -9223372036854775808 To -9223372036854775808 Step -1
            Print j
        Next
        """, "9223372036854775807\n9223372036854775807\n-9223372036854775808", null),
    ("minimum integer remainder", """
        Print -9223372036854775808 Mod -1
        """, "0", null),
    ("recursive nesting limit", """
        Function Recur() As Integer
            Return Recur()
        End Function
        Print Recur()
        """, null, "nesting limit"),
    ("typed arrays, length and reference semantics", """
        Dim values As Integer[] = New Integer[3]
        values[0] = 7
        Dim alias = values
        alias[1] = 9
        Print values[0] + values[1]
        Print values.Length
        Print Len(alias)
        """, "16\n3\n3", null),
    ("array element type error before output", """
        Print "must not appear"
        Dim values = New Integer[2]
        values[0] = "bad"
        """, null, "Integer"),
    ("array bounds error", """
        Dim numbers = New Integer[2]
        Print numbers[2]
        """, null, "bounds"),
    ("value records copy nested fields", """
        Type Point
            X As Integer
            Y As Integer
        End Type
        Type Segment
            Start As Point
            Finish As Point
        End Type
        Dim original As Segment
        original.Start.X = 5
        Dim copy = original
        copy.Start.X = 9
        Print original.Start.X
        Print copy.Start.X
        Print original = copy
        """, "5\n9\nFalse", null),
    ("record array element storage and value copies", """
        Type Point
            X As Integer
        End Type
        Dim points = New Point[2]
        points[0].X = 5
        Dim copy = points[0]
        copy.X = 9
        Print points[0].X
        Print points[1].X
        """, "5\n0", null),
    ("typed enumerations and defaults", """
        Enum Status
            Scheduled = 10
            Delayed
            Cancelled = 20
        End Enum
        Dim state As Status
        Print state = Status.Scheduled
        state = status.delayed
        Print ToInt(state)
        Print ToStr(state)
        """, "True\n11\nStatus.Delayed", null),
    ("enum rejects integer assignment", """
        Enum Status
            OnTime
            Late
        End Enum
        Dim current As Status = 1
        """, null, "Status"),
    ("recursive record layout rejected", """
        Type Recursive
            Child As Recursive
        End Type
        """, null, "cycle"),
    ("core standard library", """
        Print Len("BASIC")
        Print UCase(Trim("  hello  "))
        Print Left("railway", 4)
        Print Mid("railway", 5, 3)
        Print Right("railway", 3)
        Print ToInt("42") + 1
        Print ToDbl("2.5") * 2
        Print ToStr(True)
        Print Abs(-3)
        Print Sqrt(81)
        """, "5\nHELLO\nrail\nway\nway\n43\n5\nTrue\n3\n9", null),
    ("renamed conversion routines", """
        Print ToInt(True)
        Print ToDbl(False)
        Print ToBool("true")
        Print ToStr(42)
        Print toint(-2.9)
        """, "1\n0\nTrue\n42\n-2", null),
    ("old conversion spelling removed", """
        Print CInt(42)
        """, null, "Unknown routine 'CInt'"),
    ("library static type check", """
        Print Len(42)
        """, null, "expects String or array"),
    ("library conversion failure", """
        Print ToInt("not a number")
        """, null, "convert"),
    ("record field storage survives parent reassignment on RHS", """
        Type Point
            X As Integer
            Y As Integer
        End Type
        Function Overwrite(points As Point[]) As Integer
            Dim newValue As Point
            newValue.Y = 9
            points[0] = newValue
            Return 7
        End Function
        Dim points = New Point[1]
        points[0].X = Overwrite(points)
        Print points[0].X
        Print points[0].Y
        """, "7\n9", null),
    ("enum array defaults and duplicate values", """
        Enum Running
            Normal = -1
            Disrupted
        End Enum
        Dim states = New Running[2]
        states[1] = Running.Disrupted
        Print ToInt(states[0])
        Print ToInt(states[1])
        """, "-1\n0", null),
    ("enum duplicate numeric values", """
        Enum Running
            Normal = 1
            Disrupted = 1
        End Enum
        """, null, "already used"),
    ("array invariance", """
        Dim integers = New Integer[2]
        Dim doubles As Double[] = integers
        """, null, "Double[]"),
    ("temporary record cannot be mutated through property", """
        Type Point
            X As Integer
        End Type
        Class Holder
            Public Property Location As Point
        End Class
        Dim h = New Holder()
        h.Location.X = 5
        """, null, "writable storage"),
    ("sqrt rejects NaN", """
        Dim infinity = 1e308 * 1e308
        Print Sqrt(infinity - infinity)
        """, null, "non-negative"),
    ("inheritance constructor protected field and virtual dispatch", """
        Class Service
            Protected destination As String
            Protected Sub New(name As String)
                Me.destination = name
            End Sub
            Public Overridable Function Describe() As String
                Return Me.destination
            End Function
        End Class
        Class Express Inherits Service
            Public Sub New(name As String)
                MyBase.New(name)
            End Sub
            Public Overrides Function Describe() As String
                Return MyBase.Describe() & " express"
            End Function
        End Class
        Dim s As Service = New Express("Bath")
        Print s.Describe()
        """, "Bath express", null),
    ("interface method and property dispatch with arrays", """
        Interface IDisplay
            ReadOnly Property Label As String
            Function Describe() As String
        End Interface
        Interface IDelayed
            Function Delay() As Integer
        End Interface
        Class Service Implements IDisplay, IDelayed
            Public Property Label As String
            Public Overridable Function Describe() As String
                Return Me.Label
            End Function
            Public Function Delay() As Integer
                Return 5
            End Function
        End Class
        Class Express Inherits Service
            Public Overrides Function Describe() As String
                Return MyBase.Describe() & " express"
            End Function
        End Class
        Dim train = New Express()
        train.Label = "Bath"
        Dim display As IDisplay = train
        Dim delayed As IDelayed = train
        Dim fleet = New IDisplay[2]
        fleet[0] = display
        Print fleet[0].Describe()
        Print display.Label
        Print delayed.Delay()
        Print fleet[1] = Nothing
        """, "Bath express\nBath\n5\nTrue", null),
    ("overridden properties and explicit base access", """
        Class Vessel
            Public Overridable Property Value As Integer
        End Class
        Class Ferry Inherits Vessel
            Public Overrides Property Value As Integer
                Get
                    Return MyBase.Value + 10
                End Get
                Set
                    MyBase.Value = Value
                End Set
            End Property
        End Class
        Dim item As Vessel = New Ferry()
        item.Value = 7
        Print item.Value
        """, "17", null),
    ("implicit constructor chain and dynamic dispatch from base", """
        Class BaseUnit
            Public Property Value As Integer
            Public Sub New()
                Me.Value = 11
            End Sub
            Public Overridable Function Kind() As String
                Return "base"
            End Function
            Public Function Describe() As String
                Return Me.Kind() & ToStr(Me.Value)
            End Function
        End Class
        Class Middle Inherits BaseUnit
            Public Overrides Function Kind() As String
                Return "middle"
            End Function
        End Class
        Class FinalUnit Inherits Middle
            Public Overrides Function Kind() As String
                Return MyBase.Kind() & " final "
            End Function
        End Class
        Dim result As BaseUnit = New FinalUnit()
        Print result.Describe()
        """, "middle final 11", null),
    ("interface parameter and return polymorphism", """
        Interface IName
            Function Name() As String
        End Interface
        Class Place Implements IName
            Public Function Name() As String
                Return "Glastonbury"
            End Function
        End Class
        Function MakePlace() As IName
            Return New Place()
        End Function
        Sub Display(value As IName)
            Print value.Name()
        End Sub
        Display(MakePlace())
        """, "Glastonbury", null),
    ("interface incomplete implementation", """
        Interface IDevice
            Sub Start()
        End Interface
        Class Machine Implements IDevice
        End Class
        """, null, "Start"),
    ("invalid override on non-virtual member", """
        Class Parent
            Public Function Name() As String
                Return "parent"
            End Function
        End Class
        Class Child Inherits Parent
            Public Overrides Function Name() As String
                Return "child"
            End Function
        End Class
        """, null, "override"),
    ("override signature mismatch", """
        Class Parent
            Public Overridable Function GetValue(n As Integer) As Integer
                Return n
            End Function
        End Class
        Class Child Inherits Parent
            Public Overrides Function GetValue(n As Double) As Integer
                Return 1
            End Function
        End Class
        """, null, "signature"),
    ("inheritance cycle", """
        Class A Inherits B
        End Class
        Class B Inherits A
        End Class
        """, null, "cycle"),
    ("protected member inaccessible outside class", """
        Class Parent
            Protected count As Integer
        End Class
        Class Child Inherits Parent
        End Class
        Dim c = New Child()
        Print c.count
        """, null, "protected"),
    ("missing base constructor arguments", """
        Class Parent
            Public Sub New(n As Integer)
            End Sub
        End Class
        Class Child Inherits Parent
        End Class
        """, null, "constructor"),
    ("interface type hides implementation-only methods", """
        Interface IDevice
            Sub Start()
        End Interface
        Class Machine Implements IDevice
            Public Sub Start()
            End Sub
            Public Sub Reset()
            End Sub
        End Class
        Dim item As IDevice = New Machine()
        item.Reset()
        """, null, "Reset"),
    ("illegal downcast", """
        Class Parent
        End Class
        Class Child Inherits Parent
        End Class
        Dim p As Parent = New Child()
        Dim c As Child = p
        """, null, "Child"),
    ("auto-property overrides have separate base storage", """
        Class Parent
            Public Overridable Property Value As Integer
        End Class
        Class Child Inherits Parent
            Public Overrides Property Value As Integer
            Public Sub SetBase(n As Integer)
                MyBase.Value = n
            End Sub
            Public Function BaseValue() As Integer
                Return MyBase.Value
            End Function
        End Class
        Dim child = New Child()
        child.Value = 9
        child.SetBase(4)
        Dim parent As Parent = child
        Print parent.Value
        Print child.BaseValue()
        """, "9\n4", null),
    ("virtual call during base construction", """
        Class Parent
            Public Sub New()
                Print Me.Value()
            End Sub
            Public Overridable Function Value() As Integer
                Return -1
            End Function
        End Class
        Class Child Inherits Parent
            Private stored As Integer
            Public Sub New()
                Me.stored = 7
            End Sub
            Public Overrides Function Value() As Integer
                Return Me.stored
            End Function
        End Class
        Dim child = New Child()
        Print child.Value()
        """, "0\n7", null),
    ("writable property through interface", """
        Interface ICounter
            Property Count As Integer
        End Interface
        Class Parent Implements ICounter
            Public Overridable Property Count As Integer
        End Class
        Class Child Inherits Parent
            Public Overrides Property Count As Integer
                Get
                    Return MyBase.Count + 1
                End Get
                Set
                    MyBase.Count = Value
                End Set
            End Property
        End Class
        Dim counter As ICounter = New Child()
        counter.Count = 10
        Print counter.Count
        """, "11", null),
    ("readonly interface disallows assigning writable implementation", """
        Interface ICounter
            ReadOnly Property Count As Integer
        End Interface
        Class Counter Implements ICounter
            Public Property Count As Integer
        End Class
        Dim c As ICounter = New Counter()
        c.Count = 1
        """, null, "read-only"),
    ("inherited record field remains addressable", """
        Type Point
            X As Integer
        End Type
        Class Parent
            Protected Position As Point
            Public Function ReadX() As Integer
                Return Me.Position.X
            End Function
        End Class
        Class Child Inherits Parent
            Public Sub Change(n As Integer)
                MyBase.Position.X = n
            End Sub
        End Class
        Dim child = New Child()
        child.Change(12)
        Print child.ReadX()
        """, "12", null),
    ("interface matching remains nominal", """
        Interface IDevice
            Sub Start()
        End Interface
        Class Machine
            Public Sub Start()
            End Sub
        End Class
        Dim item As IDevice = New Machine()
        """, null, "IDevice"),
    ("base constructor must be first", """
        Class Parent
            Public Sub New()
            End Sub
        End Class
        Class Child Inherits Parent
            Public Sub New()
                Print 1
                MyBase.New()
            End Sub
        End Class
        """, null, "first statement"),
    ("derived constructor cannot call private base constructor", """
        Class Parent
            Private Sub New()
            End Sub
        End Class
        Class Child Inherits Parent
        End Class
        """, null, "private"),
    ("inherited members cannot be hidden", """
        Class Parent
            Private label As String
        End Class
        Class Child Inherits Parent
            Public Property label As String
        End Class
        """, null, "hide"),
    ("abstract class constructor and abstract methods and properties", """
        Abstract Class Vehicle
            Protected label As String
            Protected Sub New(name As String)
                Me.label = name
            End Sub
            Public Abstract ReadOnly Property Name As String
            Protected Abstract Function Capacity() As Integer
            Public Function Describe() As String
                Return Me.Name & ": " & ToStr(Me.Capacity())
            End Function
        End Class
        Class Train Inherits Vehicle
            Public Sub New(name As String)
                MyBase.New(name)
            End Sub
            Public Overrides ReadOnly Property Name As String
                Get
                    Return Me.label
                End Get
            End Property
            Protected Overrides Function Capacity() As Integer
                Return 72
            End Function
        End Class
        Dim vehicle As Vehicle = New Train("Unit")
        Print vehicle.Describe()
        """, "Unit: 72", null),
    ("abstract class defers interface contract", """
        Interface IStart
            Sub Start()
        End Interface
        Abstract Class Machine Implements IStart
        End Class
        Abstract Class Intermediate Inherits Machine
        End Class
        Class Engine Inherits Intermediate
            Public Sub Start()
                Print "started"
            End Sub
        End Class
        Dim device As IStart = New Engine()
        device.Start()
        """, "started", null),
    ("interface inheritance and compatible diamond", """
        Interface INamed
            ReadOnly Property Name As String
        End Interface
        Interface ILeft Inherits INamed
            Function LeftValue() As Integer
        End Interface
        Interface IRight Inherits INamed
            Function RightValue() As Integer
        End Interface
        Interface ICombined Inherits ILeft, IRight
            Function Total() As Integer
        End Interface
        Class Station Implements ICombined
            Public Property Name As String
            Public Function LeftValue() As Integer
                Return 3
            End Function
            Public Function RightValue() As Integer
                Return 4
            End Function
            Public Function Total() As Integer
                Return Me.LeftValue() + Me.RightValue()
            End Function
        End Class
        Dim s = New Station()
        s.Name = "Bath"
        Dim combined As ICombined = s
        Dim named As INamed = combined
        Dim leftView As ILeft = s
        Print named.Name
        Print combined.LeftValue() + combined.RightValue()
        Print leftView.Name
        Print combined = named
        """, "Bath\n7\nBath\nTrue", null),
    ("checked class downcast and identity", """
        Class Vehicle
        End Class
        Class Train Inherits Vehicle
            Public Property Seats As Integer
        End Class
        Dim vehicle As Vehicle = New Train()
        Dim train = Cast(vehicle, Train)
        train.Seats = 120
        Print Cast(vehicle, Train).Seats
        Print train = vehicle
        Dim missing = Cast(Nothing, Train)
        Print missing = Nothing
        """, "120\nTrue\nTrue", null),
    ("trycast mismatch and class-interface crosscast", """
        Interface ISeats
            Property Seats As Integer
        End Interface
        Interface IName
            Function Name() As String
        End Interface
        Class Vehicle
        End Class
        Class Train Inherits Vehicle Implements ISeats, IName
            Public Property Seats As Integer
            Public Function Name() As String
                Return "Rail"
            End Function
        End Class
        Class Bus Inherits Vehicle
        End Class
        Dim vehicle As Vehicle = New Train()
        Dim seats = TryCast(vehicle, ISeats)
        seats.Seats = 50
        Dim nameView = Cast(seats, IName)
        Print nameView.Name()
        Print Cast(seats, Train).Seats
        Print TryCast(vehicle, Bus) = Nothing
        Print TryCast(Nothing, IName) = Nothing
        """, "Rail\n50\nTrue\nTrue", null),
    ("checked cast failure", """
        Class Vehicle
        End Class
        Class Train Inherits Vehicle
        End Class
        Dim vehicle As Vehicle = New Vehicle()
        Print Cast(vehicle, Train)
        """, null, "cast"),
    ("unrelated class cast rejected statically", """
        Class Train
        End Class
        Class Bus
        End Class
        Print Cast(New Train(), Bus)
        """, null, "cast"),
    ("cast cannot replace scalar conversion", """
        Print Cast(12, Double)
        """, null, "cast"),
    ("abstract class cannot instantiate", """
        Abstract Class Vehicle
        End Class
        Dim vehicle = New Vehicle()
        """, null, "abstract"),
    ("abstract member requires abstract declaring class", """
        Class Vehicle
            Public Abstract Function Seats() As Integer
        End Class
        """, null, "abstract"),
    ("concrete class must implement inherited abstract member", """
        Abstract Class Vehicle
            Public Abstract Function Seats() As Integer
        End Class
        Class Train Inherits Vehicle
        End Class
        """, null, "Seats"),
    ("base abstract member cannot be explicitly invoked", """
        Abstract Class Vehicle
            Public Abstract Function Seats() As Integer
        End Class
        Class Train Inherits Vehicle
            Public Overrides Function Seats() As Integer
                Return MyBase.Seats()
            End Function
        End Class
        """, null, "abstract"),
    ("inherited interface obligation is enforced", """
        Interface IParent
            Sub Start()
        End Interface
        Interface IChild Inherits IParent
        End Interface
        Class Device Implements IChild
        End Class
        """, null, "Start"),
    ("deferred interface obligation enforced on concrete class", """
        Interface IDevice
            Sub Start()
        End Interface
        Abstract Class Machine Implements IDevice
        End Class
        Class Engine Inherits Machine
        End Class
        """, null, "Start"),
    ("interface inheritance cycle", """
        Interface IA Inherits IB
        End Interface
        Interface IB Inherits IA
        End Interface
        """, null, "cycle"),
    ("conflicting inherited interface signatures", """
        Interface IA
            Function Value() As Integer
        End Interface
        Interface IB
            Function Value() As String
        End Interface
        Interface IC Inherits IA, IB
        End Interface
        """, null, "conflict"),
    ("conflicting deferred interface obligations", """
        Interface IA
            Function Value() As Integer
        End Interface
        Interface IB
            Function Value() As String
        End Interface
        Abstract Class Impossible Implements IA, IB
        End Class
        """, null, "conflict"),
    ("compatible readonly and writable class interface obligations", """
        Interface IRead
            ReadOnly Property Value As Integer
        End Interface
        Interface IWrite
            Property Value As Integer
        End Interface
        Abstract Class Parent Implements IRead, IWrite
        End Class
        Class Child Inherits Parent
            Public Property Value As Integer
        End Class
        Dim instance = New Child()
        Dim writable As IWrite = instance
        Dim readable As IRead = instance
        writable.Value = 19
        Print readable.Value
        """, "19", null),
    ("abstract writable property backed by concrete auto-property", """
        Interface ICounter
            Property Count As Integer
        End Interface
        Abstract Class CounterBase Implements ICounter
            Public Abstract Property Count As Integer
            Public Sub Increment()
                Me.Count = Me.Count + 1
            End Sub
        End Class
        Class Counter Inherits CounterBase
            Public Overrides Property Count As Integer
        End Class
        Dim counter = New Counter()
        Dim view As ICounter = counter
        view.Count = 10
        counter.Increment()
        Print view.Count
        """, "11", null),
    ("parent-interface downcast and incompatible interface TryCast", """
        Interface IBase
            Function Name() As String
        End Interface
        Interface IDerived Inherits IBase
            Function Number() As Integer
        End Interface
        Interface IExtra
            Sub Extra()
        End Interface
        Class Device Implements IDerived
            Public Function Name() As String
                Return "Device"
            End Function
            Public Function Number() As Integer
                Return 42
            End Function
        End Class
        Dim item As IBase = New Device()
        Print Cast(item, IDerived).Number()
        Print TryCast(item, IExtra) = Nothing
        Print Cast(item, IDerived) = item
        """, "42\nTrue\nTrue", null),
    ("cast operand evaluated once", """
        Class Vehicle
        End Class
        Class Train Inherits Vehicle
        End Class
        Class Factory
            Public Property Count As Integer
            Public Function Make() As Vehicle
                Me.Count = Me.Count + 1
                Return New Train()
            End Function
        End Class
        Dim factory = New Factory()
        Dim train = Cast(factory.Make(), Train)
        Print factory.Count
        Dim other = TryCast(factory.Make(), Train)
        Print factory.Count
        """, "1\n2", null),
    ("trycast propagates errors from operand", """
        Class Vehicle
        End Class
        Function Fail() As Vehicle
            Dim bad = 1 / 0
            Return New Vehicle()
        End Function
        Print TryCast(Fail(), Vehicle)
        """, null, "Division by zero"),
    ("identically redeclared inherited interface signature", """
        Interface IParent
            Function Value(n As Integer) As Integer
        End Interface
        Interface IChild Inherits IParent
            Function Value(number As Integer) As Integer
        End Interface
        Class Device Implements IChild
            Public Function Value(n As Integer) As Integer
                Return n * 2
            End Function
        End Class
        Dim d As IParent = New Device()
        Print d.Value(6)
        """, "12", null),
    ("duplicate parent interface rejected", """
        Interface IParent
        End Interface
        Interface IChild Inherits IParent, iparent
        End Interface
        """, null, "more than once"),
    ("incompatible member cannot defer contract in abstract class", """
        Interface IDevice
            Sub Start()
        End Interface
        Abstract Class Machine Implements IDevice
            Protected Abstract Sub Start()
        End Class
        """, null, "Start"),
    ("named module declaration", """
        Module Arithmetic
            Function Twice(value As Integer) As Integer
                Return value * 2
            End Function
        End Module
        """, "", null),
    ("module rejects executable top-level statements", """
        Module Arithmetic
            Print "should not execute"
        End Module
        """, null, "module"),
    ("missing import is a language diagnostic", """
        Import "no-such-geobasic-module-9ce4e242.bas"
        Print 99
        """, null, "import"),
    ("collection utilities preserve typed arrays", """
        Dim items = New Integer[3]
        items[0] = 3
        items[1] = 1
        items[2] = 2
        Dim sorted As Integer[] = ArraySort(items)
        Dim grown = ArrayAppend(sorted, 9)
        Dim removed = ArrayRemoveAt(grown, 1)
        Print items[0]
        Print sorted[0]
        Print Sum(removed)
        Print ArrayIndexOf(grown, 9)
        Print ArrayContains(grown, 8)
        Print ArraySlice(grown, 1, 2).Length
        """, "3\n1\n13\n3\nFalse\n2", null),
    ("split join and array concatenation", """
        Dim words = Split("Bath,,Bristol", ",")
        Print words.Length
        Print Join(ArrayReverse(words), "|")
        Dim extra = Split("London", ",")
        Print Join(ArrayConcat(words, extra), "/")
        """, "3\nBristol||Bath\nBath//Bristol/London", null),
    ("array append checks element type", """
        Dim values = New Integer[1]
        Print ArrayAppend(values, "wrong").Length
        """, null, "Integer"),
    ("date and duration arithmetic", """
        Dim departure As DateTime = ParseDateTime("2026-12-21T14:15:00+01:00")
        Dim arrival = departure + Minutes(90)
        Dim elapsed As Duration = arrival - departure
        Print FormatDateTime(departure, "yyyy-MM-dd HH:mm")
        Print FormatDateTime(arrival, "HH:mm")
        Print TotalMinutes(elapsed)
        Print arrival > departure
        Print Year(arrival)
        """, "2026-12-21 13:15\n14:45\n90\nTrue\n2026", null),
    ("date month arithmetic and duration comparison", """
        Dim date = MakeDate(2024, 1, 31)
        Print FormatDateTime(AddMonths(date, 1), "yyyy-MM-dd")
        Print Days(1) = Hours(24)
        Print TotalSeconds(-Minutes(2))
        """, "2024-02-29\nTrue\n-120", null),
    ("invalid date conversion", """
        Print ParseDateTime("not a date")
        """, null, "date"),
    ("CSV parsing editing and typed rows", """
        Dim table As CsvTable = ParseCsv("Name,Seats")
        table = CsvAppendRow(table, Split("Bath,216", ","))
        Print CsvRows(table)
        Print CsvColumns(table)
        Print CsvCell(table, 1, 1)
        Print Join(CsvRow(table, 1), ":")
        """, "2\n2\n216\nBath:216", null),
    ("JSON structured values and construction", """
        Dim data As JsonValue = JsonObject()
        data = JsonSet(data, "name", JsonFromString("Bath"))
        data = JsonSet(data, "seats", JsonFromInt(216))
        Dim parsed = ParseJson(JsonText(data))
        Print JsonString(JsonGet(parsed, "name"))
        Print JsonInt(JsonGet(parsed, "seats"))
        Print JsonKind(parsed)
        """, "Bath\n216\nObject", null),
    ("structured JSON rejects wrong kind", """
        Print JsonInt(ParseJson("true"))
        """, null, "Integer"),
    ("array utility value copy and reference identity", """
        Type Point
            X As Integer
        End Type
        Class Marker
            Public Property X As Integer
        End Class
        Dim points = New Point[1]
        points[0].X = 5
        Dim copy = ArrayCopy(points)
        copy[0].X = 9
        Print points[0].X
        Print ArrayContains(points, points[0])
        Dim markers = New Marker[1]
        markers[0] = New Marker()
        Dim aliases = ArrayAppend(markers, markers[0])
        aliases[1].X = 8
        Print markers[0].X
        Print ArrayIndexOf(aliases, markers[0])
        """, "5\nTrue\n8\n0", null),
    ("collection insert and numeric widening", """
        Dim numbers = New Double[1]
        numbers[0] = 2.5
        Dim expanded As Double[] = ArrayInsert(numbers, 0, 1)
        Print Average(expanded)
        Print ArrayIndexOf(expanded, 1)
        Print ArraySlice(numbers, 1, 0).Length
        """, "1.75\n0\n0", null),
    ("array slice range error", """
        Dim values = New Integer[1]
        Print ArraySlice(values, 1, 1).Length
        """, null, "bounds"),
    ("average of empty array", """
        Print Average(New Double[0])
        """, null, "empty"),
    ("checked Integer sum overflow", """
        Dim values = New Integer[2]
        values[0] = 9223372036854775807
        values[1] = 1
        Print Sum(values)
        """, null, "overflow"),
    ("temporal values default and sort", """
        Dim dates = New DateTime[2]
        dates[0] = MakeDate(2024, 2, 1)
        dates[1] = MakeDate(2024, 1, 1)
        Dim sorted = ArraySort(dates)
        Print FormatDateTime(sorted[0], "yyyy-MM-dd")
        Print DayOfWeek(sorted[0])
        Dim interval As Duration
        Print TotalSeconds(interval)
        Print ParseDuration("01:30:00") = Minutes(90)
        Print ToStr(interval)
        """, "2024-01-01\n1\n0\nTrue\n00:00:00", null),
    ("date arithmetic range error", """
        Print MakeDate(1, 1, 1) - Days(1)
        """, null, "range"),
    ("invalid CSV quoted field", """
        Print CsvRows(ParseCsv("a,""unterminated"))
        """, null, "CSV"),
    ("JSON arrays and explicit null", """
        Dim list = JsonArray()
        list = JsonAppend(list, JsonFromBool(True))
        list = JsonAppend(list, JsonNull())
        Print JsonLength(list)
        Print JsonBool(JsonAt(list, 0))
        Print JsonKind(JsonAt(list, 1))
        Print JsonAt(list, 1) = Nothing
        """, "2\nTrue\nNull\nFalse", null),
    ("JSON object missing key diagnostic", """
        Print JsonGet(JsonObject(), "missing")
        """, null, "missing"),
    ("JSON duplicate keys rejected", """
        Print ParseJson("{""a"":1,""a"":2}")
        """, null, "duplicate"),
    ("JSON keys remain case sensitive", """
        Dim object = ParseJson("{""a"":1,""A"":2}")
        Print JsonLength(object)
        Print JsonInt(JsonGet(object, "a"))
        Print JsonInt(JsonGet(object, "A"))
        """, "2\n1\n2", null),
    ("fractional JSON number rejected as Integer", """
        Print JsonInt(ParseJson("1.5"))
        """, null, "Integer"),
    ("invalid ISO offset rejected", """
        Print ParseDateTime("2026-12-21T14:15:00+1:00")
        """, null, "date"),
    ("collection average finite despite overflowed sum", """
        Dim values = New Double[2]
        values[0] = 1.7e308
        values[1] = 1.7e308
        Print Average(values) = values[0]
        """, "True", null),
    ("malformed block", """
        If True Then
            Print 1
        """, null, "End If")
};

int failures = 0;
var bytecodeDirectory = Directory.CreateTempSubdirectory("geobasic-conformance-");
try
{
    var sourcePath = Path.Combine(bytecodeDirectory.FullName, "case.bas");
    var compiledPath = Path.Combine(bytecodeDirectory.FullName, "case.blc");
    foreach (bool compiled in new[] { false, true })
    {
        foreach (var test in tests)
        {
            string name = compiled ? $"[bytecode] {test.Name}" : test.Name;
            using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            try
            {
                if (compiled)
                {
                    File.WriteAllText(sourcePath, test.Source);
                    BasicEngine.CompileFile(sourcePath, compiledPath);
                    BasicEngine.RunFile(compiledPath, output);
                }
                else
                {
                    BasicEngine.Run(test.Source, output);
                }

                if (test.Error is not null)
                    throw new InvalidOperationException($"Expected an error containing '{test.Error}'.");
                var actual = output.ToString().Replace("\r\n", "\n").TrimEnd('\n');
                if (actual != test.Output)
                    throw new InvalidOperationException($"Expected '{test.Output}', received '{actual}'.");
                Console.WriteLine($"PASS {name}");
            }
            catch (BasicException ex) when (test.Error is not null &&
                ex.Message.Contains(test.Error, StringComparison.OrdinalIgnoreCase) &&
                output.ToString().Length == 0 && ex.Span.Line >= 1 && ex.Span.Column >= 1)
            {
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception ex)
            {
                failures++;
                Console.Error.WriteLine($"FAIL {name}: {ex.Message}");
            }
        }
    }
}
finally
{
    bytecodeDirectory.Delete(recursive: true);
}

var integrationTests = new (string Name, Action Run)[]
{
    ("console input", () =>
    {
        using var input = new StringReader("Glastonbury\n");
        using var output = new StringWriter();
        BasicEngine.Run("Print UCase(ReadLine())", output, input);
        if (output.ToString().TrimEnd() != "GLASTONBURY")
            throw new InvalidOperationException("Input/output mismatch.");
    }),
    ("UTF-8 text file library", () =>
    {
        string path = Path.GetTempFileName();
        try
        {
            string escaped = path.Replace("\"", "\"\"");
            string script = $"""
                WriteText("{escaped}", "Glastonbury café")
                Print FileExists("{escaped}")
                Print ReadText("{escaped}")
                """;
            using var output = new StringWriter();
            BasicEngine.Run(script, output);
            if (output.ToString().Replace("\r\n", "\n").TrimEnd('\n') != "True\nGlastonbury café")
                throw new InvalidOperationException("File library output mismatch.");
            if (File.ReadAllText(path) != "Glastonbury café")
                throw new InvalidOperationException("Written text did not match.");
        }
        finally
        {
            File.Delete(path);
        }
    }),
    ("encoding failure preserves existing file", () =>
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "keep");
            string escaped = path.Replace("\"", "\"\"");
            try
            {
                BasicEngine.Run($"""
                    WriteText("{escaped}", Left("😀", 1))
                    """, TextWriter.Null);
                throw new InvalidOperationException("Expected an encoding diagnostic.");
            }
            catch (BasicException ex) when (ex.Message.Contains("WriteText", StringComparison.OrdinalIgnoreCase))
            {
                if (File.ReadAllText(path) != "keep")
                    throw new InvalidOperationException("Encoding failure changed the file.");
            }
        }
        finally
        {
            File.Delete(path);
        }
    }),
    ("interactive state and no statement replay", () =>
    {
        using var output = new StringWriter();
        var session = new BasicSession(output);
        session.Submit("Dim x As Integer = 2\nPrint x");
        session.Submit("x = x + 5\nPrint x");
        ExpectBasicError(() => session.Submit("Print 999\nDim invalid As Integer = \"bad\""), "Integer");
        session.Submit("Print x");
        CheckOutput(output, "2\n7\n7");
    }),
    ("interactive declarations and objects persist", () =>
    {
        using var output = new StringWriter();
        var session = new BasicSession(output);
        session.Submit("""
            Class Counter
                Public Property Value As Integer
                Public Sub Increment()
                    Me.Value = Me.Value + 1
                End Sub
            End Class
            """);
        session.Submit("Dim counter = New Counter()");
        session.Submit("counter.Increment()");
        session.Submit("counter.Increment()\nPrint counter.Value");
        CheckOutput(output, "2");
    }),
    ("interactive runtime errors retain completed declarations", () =>
    {
        using var output = new StringWriter();
        var session = new BasicSession(output);
        ExpectBasicError(() => session.Submit("""
            Dim lives As Integer = 1
            Print lives
            Dim bad = 1 / 0
            Dim later As Integer = 5
            """), "Division by zero");
        session.Submit("Dim bad As Integer = 4\nDim later As Integer = 5\nPrint lives + bad + later");
        CheckOutput(output, "1\n10");
    }),
    ("interactive static failure leaves definitions unregistered", () =>
    {
        using var output = new StringWriter();
        var session = new BasicSession(output);
        ExpectBasicError(() => session.Submit("""
            Class Transient
            End Class
            Print 999
            Dim bad As Integer = "wrong"
            """), "Integer");
        session.Submit("Class Transient\nEnd Class");
        session.Submit("Dim item = New Transient()\nPrint item");
        CheckOutput(output, "Transient");
    }),
    ("interactive built-in binding and reset", () =>
    {
        using var output = new StringWriter();
        var session = new BasicSession(output);
        session.Submit("Dim x = Len(\"abc\")");
        ExpectBasicError(() => session.Submit("""
            Function Len(value As String) As Integer
                Return 99
            End Function
            """), "Len");
        session.Submit("Print x\nPrint Len(\"a\")");
        session.Reset();
        ExpectBasicError(() => session.Submit("Print x"), "Unknown variable");
        session.Submit("""
            Function Len(value As String) As Integer
                Return 99
            End Function
            Print Len("a")
            """);
        CheckOutput(output, "3\n1\n99");
    }),
    ("interactive type collision points to new declaration", () =>
    {
        using var output = new StringWriter();
        var session = new BasicSession(output);
        session.Submit("Type Station\nName As String\nEnd Type", "<first>");
        var error = ExpectBasicError(() => session.Submit("Class station\nEnd Class", "<second>"), "already declared");
        if (error.Span.SourceName != "<second>" || error.Span.Line != 1)
            throw new InvalidOperationException("Duplicate type diagnostic points to the previous submission.");
        session.Submit("Dim place As Station\nplace.Name = \"Glastonbury\"\nPrint place.Name");
        CheckOutput(output, "Glastonbury");
    }),
    ("interactive runtime diagnostic retains original source", () =>
    {
        using var output = new StringWriter();
        var session = new BasicSession(output);
        session.Submit("""
            Function Fail() As Double
                Return 1 / 0
            End Function
            """, "<definition>");
        var error = ExpectBasicError(() => session.Submit("Print Fail()", "<call>"), "Division by zero");
        if (error.Span.SourceName != "<definition>" || error.Span.Line != 2)
            throw new InvalidOperationException("Runtime diagnostic lost the definition source.");
    }),
    ("interactive incomplete blocks are recoverable", () =>
    {
        using var output = new StringWriter();
        var session = new BasicSession(output);
        var incomplete = ExpectBasicError(() => session.Submit("If True Then\nPrint 1", "<repl>"), "End If");
        if (!incomplete.IsIncomplete)
            throw new InvalidOperationException("Expected incomplete block status.");
        session.Submit("If True Then\nPrint 1\nEnd If");
        CheckOutput(output, "1");
    }),
    ("interactive interface and inheritance declarations persist", () =>
    {
        using var output = new StringWriter();
        var session = new BasicSession(output);
        var incomplete = ExpectBasicError(() => session.Submit("Interface ILabel\nFunction Label() As String", "<partial>"), "End Interface");
        if (!incomplete.IsIncomplete)
            throw new InvalidOperationException("Expected an incomplete interface declaration.");
        session.Submit("Interface ILabel\nFunction Label() As String\nEnd Interface", "<contract>");
        session.Submit("""
            Class Vehicle Implements ILabel
                Public Overridable Function Label() As String
                    Return "vehicle"
                End Function
            End Class
            """, "<base>");
        session.Submit("""
            Class Express Inherits Vehicle
                Public Overrides Function Label() As String
                    Return MyBase.Label() & " express"
                End Function
            End Class
            """, "<derived>");
        session.Submit("Dim item As ILabel = New Express()\nPrint item.Label()");
        var error = ExpectBasicError(() => session.Submit("Class ilabel\nEnd Class", "<collision>"), "already declared");
        if (error.Span.SourceName != "<collision>")
            throw new InvalidOperationException("Interface type collision diagnostic lost its source.");
        session.Reset();
        session.Submit("Class ILabel\nEnd Class\nDim item = New ILabel()\nPrint item");
        CheckOutput(output, "vehicle express\nILabel");
    }),
    ("runtime cast error occurs after successful static check", () =>
    {
        const string source = """
            Class Vehicle
            End Class
            Class Train Inherits Vehicle
            End Class
            Dim v As Vehicle = New Vehicle()
            Print Cast(v, Train)
            """;
        BasicEngine.Check(source);
        using var output = new StringWriter();
        var error = ExpectBasicError(() => BasicEngine.Run(source, output), "Cannot cast 'Vehicle' to 'Train'");
        if (error.Span.Line != 6 || output.ToString().Length != 0)
            throw new InvalidOperationException("Expected a source-located runtime cast failure.");
    }),
    ("interactive abstract and inherited-interface definitions persist", () =>
    {
        using var output = new StringWriter();
        var session = new BasicSession(output);
        var incomplete = ExpectBasicError(() => session.Submit("Abstract Class Vehicle\nPublic Abstract Function Seats() As Integer", "<partial>"), "End Class");
        if (!incomplete.IsIncomplete)
            throw new InvalidOperationException("Expected an incomplete abstract class.");
        session.Submit("Interface IBase\nFunction Seats() As Integer\nEnd Interface");
        session.Submit("Interface IChild Inherits IBase\nEnd Interface");
        session.Submit("Abstract Class Vehicle Implements IChild\nPublic Abstract Function Seats() As Integer\nEnd Class");
        session.Submit("""
            Class Train Inherits Vehicle
                Public Overrides Function Seats() As Integer
                    Return 216
                End Function
            End Class
            """);
        session.Submit("Dim item As IBase = New Train()\nDim exact = Cast(item, Train)\nPrint exact.Seats()");
        session.Submit("Print TryCast(item, IChild) = item");
        session.Reset();
        session.Submit("Class Vehicle\nEnd Class\nPrint New Vehicle()");
        CheckOutput(output, "216\nTrue\nVehicle");
    }),
    ("multiple source files with qualified interfaces and classes", ModuleTests.MultiFileTypes),
    ("module namespaces, local shadowing and isolated built-ins", ModuleTests.NamespacesAndBuiltins),
    ("diamond and repeated imports", ModuleTests.DiamondImports),
    ("direct imports and module isolation", ModuleTests.DirectImportsAndIsolation),
    ("missing duplicate and cyclic imports", ModuleTests.MissingDuplicateAndCyclicImports),
    ("imported static and runtime source diagnostics", ModuleTests.SourceDiagnostics),
    ("interactive file imports and session reset", ModuleTests.SessionImports),
    ("interactive failed import rolls back visibility", ModuleTests.SessionImportRollback),
    ("module enum and type namespace isolation", ModuleTests.ModuleEnumAndTypeIsolation),
    ("interactive inline modules and imports", ModuleTests.SessionInlineModules),
    ("interactive incomplete dependency recovery", ModuleTests.SessionIncompleteDependencyRecovery),
    ("interactive module cache persists until reset", ModuleTests.SessionModuleCache),
    ("structured line and directory operations", ExtendedLibraryTests.TextFiles),
    ("directory listing and wildcard searching", FileOperationTests.ListingAndSearching),
    ("moving, renaming and copying files and directories", FileOperationTests.MovingAndCopying),
    ("replacing a file in one step", FileOperationTests.ReplacingFiles),
    ("file and directory deletion", FileOperationTests.Deleting),
    ("protected files cannot be deleted or replaced", FileOperationTests.ProtectedFiles),
    ("temporary files and directories", FileOperationTests.TemporaryFiles),
    ("path parts and standard directories", FileOperationTests.PathsAndLocations),
    ("file dates and access rights", FileOperationTests.DatesAndAccessRights),
    ("file modes and symbolic links", FileOperationTests.UnixModesAndLinks),
    ("file operation failures leave files unchanged", FileOperationTests.Failures),
    ("file operations are rejected in transactions", FileOperationTests.Transactions),
    ("watching files and directories", FileOperationTests.Watching),
    ("Watch handlers and user declarations", FileOperationTests.WatchBinding),
    ("binary encoding, concatenation and hashing", CompilerPrimitiveTests.BinaryEncodingAndHashing),
    ("256 MiB binary payloads and file boundaries", CompilerPrimitiveTests.BinaryCapacity),
    ("unchanged MCP binary media capacity", CompilerPrimitiveTests.McpMediaCapacity),
    ("binary equality and immutable slices", CompilerPrimitiveTests.BinaryEqualityAndSlices),
    ("batch binary packing and file-size boundary", CompilerPrimitiveTests.BinaryPacking),
    ("character classification and absolute path resolution", CompilerPrimitiveTests.CharacterAndPathOperations),
    ("binary and character primitive failures", CompilerPrimitiveTests.PrimitiveFailures),
    ("environment variables, absence and defaults", EnvironmentTests.ReadingVariables),
    ("environment values stay out of compiled programs", EnvironmentTests.SecretsStayOutOfCompiledPrograms),
    ("environment name case follows the operating system", EnvironmentTests.NamesFollowTheOperatingSystem),
    ("a declared Environment routine takes priority", EnvironmentTests.DeclaredRoutineTakesPriority),
    ("environment name and argument failures", EnvironmentTests.Failures),
    ("compiler routines check and compile files without executing them", ExtendedLibraryTests.CompilerRoutines),
    ("compiler routines preserve diagnostics and reject transactional effects", ExtendedLibraryTests.CompilerFailuresAndTransactions),
    ("CSV file roundtrip with multiline quoted fields", ExtendedLibraryTests.CsvRoundTrip),
    ("immutable JSON file roundtrip", ExtendedLibraryTests.JsonRoundTrip),
    ("native temporal types in imported module", ExtendedLibraryTests.ModuleTemporalTypes),
    ("CSV encoding failure preserves existing file", ExtendedLibraryTests.CsvEncodingFailure),
    ("compiled program standalone after source dependencies removed", BytecodeTests.SelfContainedProgram),
    ("compiled and source modules with isolated names and builtins", BytecodeTests.MixedModules),
    ("compiled module dependency and interface dispatch", BytecodeTests.CompiledModuleDependencyAndInterface),
    ("compiled module runtime source diagnostics", BytecodeTests.CompiledModuleSourceDiagnostics),
    ("compiled modules in interactive sessions", BytecodeTests.CompiledModuleInteractive),
    ("bytecode artifacts reject corruption and preserve previous output", BytecodeTests.ArtifactDiagnosticsAndPreservation),
    ("bytecode receiver error evaluation order", BytecodeTests.EvaluationOrder),
    ("named compiled module preference and quoted exact imports", BytecodeTests.ImportPreference),
    ("bytecode instruction listing and mismatch validation", BytecodeTests.InstructionValidation),
    ("bytecode tagged literals retain their values and compatible shapes", BytecodeTests.TaggedLiteralMetadata),
    ("bytecode short instruction strings preserve exact decoding", BytecodeTests.ShortInstructionStrings),
    ("bytecode repeated Unicode source names and malformed UTF-8", BytecodeTests.InstructionSourceNames),
    ("bytecode exception region validation", BytecodeTests.ExceptionRegionValidation),
    ("bytecode Async instruction validation", BytecodeTests.AsyncInstructionValidation),
    ("optimized execution and fallback semantic parity", OptimizedExecutionTests.ExecutionParity),
    ("native block execution and fallback semantic parity", NativeBlockExecutionTests.ExecutionParity),
    ("compact primitive arrays and inline leaf semantic parity", CompactArrayAndInlineTests.ExecutionParity),
    ("VM string operations preserve ordinal semantics", VmStringOperations),
    ("native string operations and fallback parity", StringNativeTests.ExecutionParity),
    ("native typed collection engagement", OptimizedCollectionsTests.NativeEngagement),
    ("compact collection addresses and ordering", OptimizedCollectionsTests.AddressAndOrdering),
    ("object layout, virtual dispatch and fault parity", ObjectOptimizationTests.ExecutionParity),
    ("compact object array address and reference identity", CompactObjectArrayTests.StorageIdentity),
    ("complex native object routines and loops", ComplexObjectNativeTests.ExecutionParity),
    ("reentrant native object call argument isolation", NativeObjectReentryTests.ExecutionParity),
    ("direct CLR classes and inlining", ClrClassCompilationTests.ExecutionParity),
    ("direct CLR arrays, lists and dictionaries", ClrCollectionCompilationTests.ExecutionParity),
    ("direct CLR collection helper safeguards", ClrCollectionRuntimeTests.ExecutionParity),
    ("compiled module symbols without source", CompiledSymbolTests.ModuleDeclarations),
    ("compiled module symbols reject invalid artifacts", CompiledSymbolTests.InvalidArtifact),
    ("source and bytecode debugger statements, scopes and property frames", DebuggingTests.StatementParity),
    ("source and bytecode debugger cancellation in empty loops", DebuggingTests.EmptyLoopCancellation),
    ("receiver-style call bindings persist in interactive sessions", ReceiverCallTests.InteractiveBindings),
    ("receiver-style call bindings survive compiled module linking", ReceiverCallTests.Modules),
    ("structured exceptions, return and loop unwinding in source and bytecode", ExceptionTests.ExecutionParity),
    ("transaction state, nested savepoints and buffered output", TransactionTests.ExecutionParity),
    ("transaction effects are rejected before external delivery", TransactionTests.EffectRestrictions),
    ("transaction isolation from asynchronous workers", TransactionTests.AsyncIsolation),
    ("transaction session rollback and post-commit output failure", TransactionTests.SessionAndDeliveryFailure),
    ("transaction isolation while an abandoned Wait sender is active", TransactionTests.AbandonedWaitIsolation),
    ("nullable String values across execution modes", NullableStringTests.Run),
    ("SQLite database driver primitive operations", SqliteDriverTests.Run),
    ("shared database conformance on SQLite", DatabaseConformanceTests.RunSqlite),
    ("portable database joins on SQLite", DatabaseJoinTests.RunSqlite),
    ("advanced database queries on SQLite", DatabaseAdvancedQueryTests.RunSqlite),
    ("analytic database queries on SQLite", DatabaseAnalyticQueryTests.RunSqlite),
    ("analytic database query model validation", DatabaseAnalyticModelTests.Run),
    ("database backed UI query binding", UiDatabaseBindingTests.RunSqlite),
    ("editable database UI query binding", UiEditableDatabaseTests.RunSqlite),
    ("database UI record forms and master-detail relationships", UiDatabaseRecordTests.RunSqlite),
    ("XLSX and ODS spreadsheet query driver", SpreadsheetDatabaseTests.Run),
    ("spreadsheet formula evaluation and dependencies", SpreadsheetFormulaTests.Run),
    ("spreadsheet conditional aggregates and lookups in XLSX and ODS", SpreadsheetConditionalLookupTests.Run),
    ("XLSX and ODS workbook package persistence", SpreadsheetWorkbookWriterTests.Run),
    ("spreadsheet write validation and statement rollback", SpreadsheetConnectionEdgeTests.Run),
    ("XLSX and ODS transactional workbook editing and UI binding", SpreadsheetWritableTests.Run),
    ("spreadsheet creation, range styles and array formulas in source and bytecode", SpreadsheetAdvancedLanguageTests.Run),
    ("spreadsheet workbook structure, array protection and bulk insertion", SpreadsheetM33ConnectionTests.Run),
    ("editable database model and provider type mapping", DatabaseUiEditModelTests.RunSqlite),
    ("database expression model and validation", DatabaseExpressionModelTests.Run),
    ("database expression language and compiled modules", DatabaseExpressionLanguageTests.Run),
    ("portable schema, migrations and relationships on SQLite", DatabaseSchemaTests.RunSqlite),
    ("portable schema dialect definitions and defaults", DatabaseSchemaDialectTests.Run),
    ("database schema language and compiled modules", DatabaseSchemaLanguageTests.Run),
    ("server database registration and raw SQL boundaries", DatabaseConformanceTests.RegistrationAndRawSql),
    ("SQL Server dialect and parameter binding", SqlServerDatabaseTests.Dialect),
    ("database CRUD and typed object mapping", DatabaseTests.CrudAndMapping),
    ("database and language transaction parity", DatabaseTests.TransactionParity),
    ("database commit failures and automatic rollback", DatabaseTests.CommitAndAutomaticRollback),
    ("durable database keys, binary data and bulk writes", DatabaseTests.DurableKeysAndBulk),
    ("portable database driver capabilities and uncertain outcomes", DatabaseProviderTests.Run),
    ("transaction snapshot preserves storage identities", TransactionSnapshotTests.Run),
    ("transaction compiler, modules, native fallback and region validation", TransactionCompilerTests.Run),
    ("exception handling across source and compiled modules and interactive sessions", ExceptionTests.ModulesAndInteractive),
    ("typed collection and nullable array-length static checking", CollectionTypeTests.StaticChecking),
    ("typed collection execution parity", CollectionRuntimeTests.ExecutionParity),
    ("typed collection debugger inspection", CollectionRuntimeTests.DebuggerCollections),
    ("generic source and compiled module specialization", GenericTests.CompilationAndModules),
    ("generic interactive sessions and validation", GenericTests.InteractiveAndValidation),
    ("For Each typed iteration and immutable entries", ForEachTypeTests.StaticChecking),
    ("For Each source and bytecode execution parity", ForEachRuntimeTests.ExecutionParity),
    ("For Each debugger iteration and scopes", ForEachRuntimeTests.DebuggerIterations),
    ("generic methods and inference in source and bytecode modules", GenericMethodTests.CompilationAndModules),
    ("generic method inference in interactive sessions and validation", GenericMethodTests.InteractiveAndValidation),
    ("generic interface and constraint declaration syntax", ConstraintSyntaxTests.ParseDeclarations),
    ("generic type constraints and checked specialization", GenericConstraintTests.ConstraintChecks),
    ("generic interface and virtual/abstract method dispatch in source and bytecode", GenericPolymorphismTests.DispatchAndModules),
    ("generic interface and override contract validation", GenericPolymorphismTests.ContractValidation),
    ("asynchronous sender and handler static checks", AsyncTypeTests.StaticChecking),
    ("asynchronous sender results and exceptions", AsyncRuntimeTests.ResultsAndFailures),
    ("nested asynchronous routines and interactive session", AsyncRuntimeTests.NestedAndSession),
    ("asynchronous compiled module sender and bound completion handler", AsyncIntegrationTests.CompiledModulesAndReceiver),
    ("parameterised asynchronous routines and instance senders", AsyncSenderTests.ParameterizedAndBound),
    ("asynchronous sender validation and compiled modules", AsyncSenderTests.ValidationAndModules),
    ("shared asynchronous collection references", AsyncSenderTests.SharedCollections),
    ("native HTTP request and error handling", HttpTests.Requests),
    ("HTTP POST, DELETE, custom headers and authentication", HttpTests.ExtendedRequests),
    ("HTTP response metadata and asynchronous responses", HttpTests.ResponseMetadata),
    ("optional Math library numerical accuracy, imports and bytecode", MathLibraryTests.Run),
    ("Credentials module, its limits and its refusal to imported modules", CredentialTests.Run),
    ("native API transport and authentication", ApiTransportTests.Run),
    ("native API inheritance, override and bytecode", ApiLanguageTests.Run),
    ("optional Inference library providers in source and bytecode", InferenceTests.Run),
    ("bounded Inference MCP tool calling across providers", InferenceToolTests.Run),
    ("Inference live streaming across provider protocols", InferenceStreamingTests.Run),
    ("Inference persistent conversation and stream history", InferenceConversationTests.Run),
    ("Inference structured output and model discovery", InferenceExtensionTests.Run),
    ("hardware-aware local inference and model lifecycle", LocalInferenceTests.Run),
    ("HTTP request signature and header validation", HttpTests.ExtendedValidation),
    ("typed HTTP response semantics", HttpResponseTests.TypeSemantics),
    ("URL encoding and decoding", UrlTests.EncodingAndDecoding),
    ("URL encoding calls in source, bytecode and native execution", UrlTests.LanguageCalls),
    ("HTTP response address and query values", UrlTests.ResponseAddress),
    ("binary HTTP request and response bodies", HttpTests.BinaryRequests),
    ("asynchronous HTTP request handling", HttpTests.AsyncRequests),
    ("typed JSON deserialisation and serialisation of HTTP data", HttpTests.TypedJsonRequests),
    ("typed JSON binding, source-less modules and bytecode", TypedJsonBindingTests.BindAndLink),
    ("typed JSON call validation", TypedJsonBindingTests.Validation),
    ("typed JSON object and collection roundtrip", TypedJsonTests.RoundTrip),
    ("typed JSON mapping errors and cycles", TypedJsonTests.Errors),
    ("Wait sender, handler ordering and failures", WaitRuntimeTests.WaitOrderingAndFailures),
    ("Wait timeouts and asynchronous isolation", WaitRuntimeTests.TimeoutAndIsolation),
    ("Prepared program reuse and abandoned Wait senders", WaitRuntimeTests.PreparedProgramLifetime),
    ("MCP discovery, named tool calls and resources", McpTests.DiscoveryAndCalls),
    ("MCP asynchronous waiting and connection lifetime", McpTests.WaitingAndLifetime),
    ("MCP native type and argument validation", McpTests.Validation),
    ("MCP binary tool and resource media", McpTests.BinaryMedia),
    ("UI model, events and data binding", UiTests.ModelAndBinding),
    ("Rich UI menus, layouts, collection binding, selection and dialogs", UiTests.RichControls),
    ("toolkit-neutral canvas raster, transforms, image loading and saving", UiCanvasTests.Run),
    ("toolkit-neutral web canvas presentation", UiCanvasTests.RunWeb),
    ("canvas controls, coordinates, secret dialogs and input masks", UiCanvasSecretTests.Run),
    ("canvas pointer, button and keyboard input", UiCanvasInputTests.Run),
    ("Select Case exact matching, scope and selector evaluation", SelectCaseTests.Run),
    ("ElseIf, loop exits, constants, shorthand assignment and function references", EverydayLanguageTests.Run),
    ("command line, random values, number formats, time zones and optional values", EverydayLibraryTests.Run),
    ("regular expressions and glob matching", PatternTests.Run),
    ("running other programs", RunProgramTests.Run),
    ("Map module source, compiled programs and compiled imports", MapLanguageTests.Run),
    ("Map geometry, projections and rendering", MapGeometryTests.Run),
    ("Map tiled basemaps and caching", MapTilesTests.Run),
    ("Map portable Leaflet export", MapLeafletTests.Run),
    ("central compiled module installation, updates and named imports", ModuleStoreTests.Run),
    ("module repository search, installation, updates and failures", ModuleRepositoryTests.Run),
    ("Responsive container property, markup and inheritance", UiResponsiveTests.PropertyAndMarkup),
    ("Responsive Windows layout growth, shrinkage and compatibility", UiResponsiveTests.WindowsLayout),
    ("Responsive grids, nesting and fixed sections", UiResponsiveTests.GridsAndNesting),
    ("Responsive Terminal layout", UiResponsiveTests.TerminalLayout),
    ("Window resize events and wrapping properties", UiResizeTests.Run),
    ("Horizontal wrapping and width-dependent height", UiResponsiveTests.WrappedRows),
    ("UI diagnostics and compiled modules", UiTests.DiagnosticsAndModules),
    ("Python toolkit backend process protocol", TkUiBackendTests.ProtocolFixture),
    ("date strings", () =>
    {
        using var output = new StringWriter();
        BasicEngine.Run("Print Today()\nPrint Now()", output);
        var lines = output.ToString().TrimEnd().Split('\n');
        if (lines.Length != 2 ||
            !DateOnly.TryParseExact(lines[0].TrimEnd('\r'), "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _) ||
            !DateTime.TryParseExact(lines[1].TrimEnd('\r'), "O",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out _))
            throw new InvalidOperationException("Expected ISO-formatted date and time values.");
    })
};

foreach (var test in integrationTests)
{
    try
    {
        WithRoomToNest(test.Run);
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.Error.WriteLine($"FAIL {test.Name}: {ex.Message}");
    }
}

int total = 2 * tests.Length + integrationTests.Length;
Console.WriteLine($"{total - failures}/{total} passed");
return failures == 0 ? 0 : 1;

static BasicException ExpectBasicError(Action execute, string fragment)
{
    try
    {
        execute();
    }
    catch (BasicException ex) when (ex.Message.Contains(fragment, StringComparison.OrdinalIgnoreCase))
    {
        return ex;
    }
    throw new InvalidOperationException($"Expected a BASIC error containing '{fragment}'.");
}

static void CheckOutput(StringWriter output, string expected)
{
    string actual = output.ToString().Replace("\r\n", "\n").TrimEnd('\n');
    if (actual != expected)
        throw new InvalidOperationException($"Expected '{expected}', received '{actual}'.");
}

static void VmStringOperations()
{
    var left = VmValue.FromObject("alpha\u00e9");
    var right = VmValue.FromObject("alpha\u0301");
    if (!VmValue.TryBinary(VmBinaryOperator.Equal, left, right, out var equal) || equal.BooleanValue ||
        !VmValue.TryBinary(VmBinaryOperator.NotEqual, left, right, out var unequal) || !unequal.BooleanValue ||
        !VmValue.TryBinary(VmBinaryOperator.LessThan, left, right, out var less) || !less.BooleanValue ||
        !VmValue.TryBinary(VmBinaryOperator.Concatenate, left, right, out var combined) ||
        !Equals(combined.ToObject(), "alpha\u00e9alpha\u0301"))
        throw new InvalidOperationException("String VM operations must preserve ordinal comparison and concatenation.");
}

// A Debug build uses several times as much stack for each nested routine as a Release build, so the deepest tests do not
// fit on the main thread in Windows. A Release build has the limits of a real program, so it keeps that thread.
static void WithRoomToNest(Action test)
{
#if DEBUG
    System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
    var thread = new Thread(() =>
    {
        try
        {
            test();
        }
        catch (Exception error)
        {
            failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error);
        }
    }, maxStackSize: 16 * 1024 * 1024);
    thread.Start();
    thread.Join();
    failure?.Throw();
#else
    test();
#endif
}

// Runs the named groups, or all of them. Each one is run even if another fails, so one report shows every failure.
static int RunGroups(Dictionary<string, Action> groups, string[] names)
{
    int failed = 0;
    foreach (string name in names.Length == 0 ? groups.Keys.ToArray() : names)
    {
        try
        {
            groups[name]();
            Console.WriteLine($"PASS {name}");
        }
        catch (Exception error)
        {
            failed++;
            Console.Error.WriteLine($"FAIL {name}: {error.Message}");
        }
    }
    return failed == 0 ? 0 : 1;
}
