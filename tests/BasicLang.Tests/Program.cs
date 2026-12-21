using BasicLang.Core;

var tests = new (string Name, string Source, string? Output, string? Error)[]
{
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
    ("malformed block", """
        If True Then
            Print 1
        """, null, "End If")
};

int failures = 0;
foreach (var test in tests)
{
    using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
    try
    {
        BasicEngine.Run(test.Source, output);
        if (test.Error is not null)
            throw new InvalidOperationException($"Expected an error containing '{test.Error}'.");
        var actual = output.ToString().Replace("\r\n", "\n").TrimEnd('\n');
        if (actual != test.Output)
            throw new InvalidOperationException($"Expected '{test.Output}', received '{actual}'.");
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (BasicException ex) when (test.Error is not null &&
        ex.Message.Contains(test.Error, StringComparison.OrdinalIgnoreCase) &&
        output.ToString().Length == 0 && ex.Span.Line >= 1 && ex.Span.Column >= 1)
    {
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.Error.WriteLine($"FAIL {test.Name}: {ex.Message}");
    }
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
        test.Run();
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.Error.WriteLine($"FAIL {test.Name}: {ex.Message}");
    }
}

int total = tests.Length + integrationTests.Length;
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
