using GeoBasic.Core;

/// <summary>Source, bytecode and interactive checks for everyday language features.</summary>
internal static class EverydayLanguageTests
{
    internal static void Run()
    {
        ElseIfClauses();
        LoopExits();
        LoopExitsThroughProtectedBlocks();
        NativeLoopExits();
        Constants();
        ModuleConstants();
        SessionConstants();
        ShorthandAssignment();
        TextWithValues();
        EarlierNames();
        FunctionReferences();
    }

    internal static void ElseIfClauses()
    {
        CheckProgram("""
            Function Band(score As Integer) As String
                If score >= 70 Then
                    Return "first"
                ElseIf score >= 60 Then
                    Return "upper second"
                elseif (score >= 50) Then
                    Return "lower second"
                Else If score >= 40 Then
                    Return "third"
                Else
                    Return "fail"
                End If
            End Function

            Class Probe
                Public Calls As Integer
                Public Function Test(value As Boolean) As Boolean
                    Me.Calls = Me.Calls + 1
                    Return value
                End Function
            End Class

            For score As Integer = 75 To 35 Step -10
                Print Band(score)
            Next score
            Dim probe = New Probe()
            If probe.Test(False) Then
                Print "wrong"
            ElseIf probe.Test(True) Then
                Dim inner = "second"
                If inner = "x" Then
                    Print "wrong"
                ElseIf inner = "second" Then
                    Print inner
                End If
            ElseIf probe.Test(True) Then
                Print "wrong"
            End If
            Print probe.Calls
            If False Then
                Print "wrong"
            ElseIf False Then
                Print "wrong"
            End If
            """, "first\nupper second\nlower second\nthird\nfail\nsecond\n2");

        // A long chain must stay within the metadata nesting limit and test each condition once at most.
        string clauses = string.Join('\n', Enumerable.Range(1, 200).Select(index =>
            $"    ElseIf value = {index} Then\n        Return {index} * 10"));
        CheckProgram($$"""
            Function Choose(value As Integer) As Integer
                If value = 0 Then
                    Return 0
            {{clauses}}
                Else
                    Return -1
                End If
            End Function

            Print Choose(0)
            Print Choose(33)
            Print Choose(200)
            Print Choose(201)
            """, "0\n330\n2000\n-1");

        Reject("If True Then\nPrint 1\nElse\nPrint 2\nElseIf True Then\nPrint 3\nEnd If", "ElseIf", 5);
        Reject("If True Then\nPrint 1\nElseIf 3 Then\nPrint 3\nEnd If", "Condition", 3);
        Reject("If True Then\nPrint 1\nElseIf False\nPrint 3\nEnd If", "Expected 'Then'", 3);
        Reject("ElseIf True Then\nPrint 1", "If block", 1);
        Reject("Function F(a As Boolean) As Integer\nIf a Then\nReturn 1\nElseIf Not a Then\nReturn 2\nEnd If\nEnd Function", "every path", 1);
    }

    internal static void LoopExits()
    {
        CheckProgram("""
            For i As Integer = 1 To 10
                If i = 2 Then
                    Continue For
                End If
                If i = 5 Then
                    Exit For
                End If
                Print i
            Next i

            Dim last As Integer
            For last = 1 To 9
                If last = 4 Then
                    Exit For
                End If
            Next last
            Print last

            For Each word In Split("a,b,c,d", ",")
                Dim shown = word & word
                If word = "b" Then
                    Continue For
                ElseIf word = "d" Then
                    Exit For
                End If
                Print shown
            Next word

            Dim count = 0
            While True
                count = count + 1
                If count < 3 Then
                    Continue While
                End If
                Dim held = "count " & ToStr(count)
                Print held
                Exit While
            End While

            ' A named loop can be left from a loop of the other kind inside it.
            For outer As Integer = 1 To 3
                Dim inner = 0
                While inner < 5
                    inner = inner + 1
                    If inner = 2 And outer = 1 Then
                        Continue For
                    End If
                    If outer = 2 Then
                        Exit For
                    End If
                    For Each part In Split("x,y", ",")
                        If part = "y" Then
                            Continue While
                        End If
                        Print ToStr(outer) & part & ToStr(inner)
                    Next part
                End While
                Print "not reached"
            Next outer
            Print "end"
            """, "1\n3\n4\n4\naa\ncc\ncount 3\n1x1\nend");

        CheckProgram("""
            Function FindFirst(values As Integer[], wanted As Integer) As Integer
                Dim found = -1
                For index As Integer = 0 To values.Length - 1
                    If values[index] = wanted Then
                        found = index
                        Exit For
                    End If
                Next index
                Return found
            End Function

            Dim values = New Integer[5]
            values[3] = 9
            Print FindFirst(values, 9)
            Print FindFirst(values, 8)
            For counter As Integer = 9223372036854775806 To 9223372036854775807
                Continue For
            Next counter
            Print "done"
            """, "3\n-1\ndone");

        Reject("Exit For", "inside a For loop", 1);
        Reject("Continue While", "inside a While loop", 1);
        Reject("While True\nExit For\nEnd While", "inside a For loop", 2);
        Reject("For i As Integer = 1 To 2\nContinue While\nNext i", "inside a While loop", 2);
        Reject("Sub S()\nExit Sub\nEnd Sub", "Exit For or Exit While", 2);
        Reject("While True\nExit\nEnd While", "Exit For or Exit While", 2);
        Reject("While True\nContinue\nEnd While", "Continue For or Continue While", 2);
        // A loop around a routine declaration does not exist, and a loop outside it does not reach in.
        Reject("Function F() As Integer\nWhile True\nExit While\nEnd While\nEnd Function", "every path", 1);
    }

    internal static void LoopExitsThroughProtectedBlocks()
    {
        CheckProgram("""
            For i As Integer = 1 To 4
                Dim label = "pass " & ToStr(i)
                Try
                    If i = 2 Then
                        Continue For
                    End If
                    If i = 3 Then
                        Throw "stop"
                    End If
                    Print label
                Catch problem
                    Print problem.Message
                    Exit For
                Finally
                    Print "cleanup " & ToStr(i)
                End Try
                Print "after " & ToStr(i)
            Next i

            Dim turn = 0
            While turn < 3
                turn = turn + 1
                Try
                    Try
                        If turn = 2 Then
                            Exit While
                        End If
                    Finally
                        Print "inner " & ToStr(turn)
                        For Each mark In Split("p,q", ",")
                            If mark = "p" Then
                                Continue For
                            End If
                            Print mark
                            Exit For
                        Next mark
                    End Try
                Finally
                    Print "outer " & ToStr(turn)
                End Try
            End While
            Print turn

            Dim total = 0
            For i As Integer = 1 To 3
                Transaction
                    total = total + i
                    If i = 2 Then
                        Exit For
                    End If
                End Transaction
            Next i
            Print total
            """, "pass 1\ncleanup 1\nafter 1\ncleanup 2\nstop\ncleanup 3\ninner 1\nq\nouter 1\ninner 2\nq\nouter 2\n2\n3");

        Reject("""
            While True
                Try
                    Print 1
                Finally
                    Exit While
                End Try
            End While
            """, "Finally", 5);
    }

    internal static void NativeLoopExits()
    {
        // Long enough for the runtime to compile the loops and the routines to native code.
        CheckProgram("""
            Class Counter
                Public Total As Integer
                Public Items As Integer[]

                Public Sub New(size As Integer)
                    Me.Items = New Integer[size]
                    For index As Integer = 0 To size - 1
                        Me.Items[index] = index
                    Next index
                End Sub

                Public Function SumTo(limit As Integer) As Integer
                    Dim sum = 0
                    For Each item In Me.Items
                        If item = 3 Then
                            Continue For
                        End If
                        If item > limit Then
                            Exit For
                        End If
                        sum = sum + item
                    Next item
                    Dim guard = 0
                    While True
                        guard = guard + 1
                        If guard < 10 Then
                            Continue While
                        End If
                        Exit While
                    End While
                    Return sum + guard
                End Function
            End Class

            Function IsPrime(value As Integer) As Boolean
                If value < 2 Then
                    Return False
                End If
                Dim prime = True
                Dim divisor = 1
                While divisor * divisor <= value
                    divisor = divisor + 1
                    If divisor * divisor > value Then
                        Exit While
                    End If
                    If value Mod divisor <> 0 Then
                        Continue While
                    End If
                    prime = False
                    Exit While
                End While
                Return prime
            End Function

            Dim primes = 0
            For value As Integer = 1 To 5000
                If Not IsPrime(value) Then
                    Continue For
                End If
                primes = primes + 1
                If primes = 500 Then
                    Print value
                    Exit For
                End If
            Next value

            Dim total = 0
            For repeat As Integer = 1 To 2000
                For down As Integer = 40 To 1 Step -3
                    If down Mod 2 = 0 Then
                        Continue For
                    End If
                    If down < 10 Then
                        Exit For
                    End If
                    total = total + down
                Next down
            Next repeat
            Print total

            Dim counter = New Counter(50)
            Dim sum = 0
            For repeat As Integer = 1 To 2000
                sum = sum + counter.SumTo(10)
            Next repeat
            Print sum
            """, "3571\n250000\n124000");
        NativeCompilersAcceptLoopExits();
    }

    // A loop exit must not send a hot routine back to the slower bytecode machine.
    private static void NativeCompilersAcceptLoopExits()
    {
        if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeCompiled)
            return;
        var syntax = Parser.Parse("""
            Class Total
                Public Value As Integer
            End Class

            Function Count(limit As Integer) As Integer
                Dim count = 0
                For index As Integer = 1 To limit
                    If index Mod 2 = 0 Then
                        Continue For
                    End If
                    While True
                        count += 1
                        If count > 5 Then
                            Exit For
                        End If
                        Exit While
                    End While
                Next index
                Return count
            End Function

            Function Measure(limit As Integer) As Integer
                Dim total = New Total()
                For Each item In New Integer[10]
                    total.Value += 1
                    If total.Value < 4 Then
                        Continue For
                    End If
                    If total.Value > limit Then
                        Exit For
                    End If
                Next item
                Return total.Value
            End Function

            While True
                For i As Integer = 1 To 3
                    Exit While
                Next i
            End While
            """);
        TypeChecker.Check(syntax);
        if (PrimitiveRoutine.TryCompile(syntax.Routines[0]) is null ||
            NativeBlock.TryCompileRoutine(syntax.Routines[0], _ => null) is null)
            throw new InvalidOperationException("Expected native code for a routine that leaves its loops early.");
        if (ClrClassCompiler.TryCompile(syntax.Routines[1],
                syntax.Classes.ToDictionary(item => item.Name, StringComparer.OrdinalIgnoreCase)) is null)
            throw new InvalidOperationException("Expected CLR code for an object routine that leaves its loop early.");
        var outer = (WhileStmt)syntax.Statements.Single();
        if (NativeBlock.TryCompileLoop(outer, _ => null, _ => null) is null)
            throw new InvalidOperationException("Expected native code for a loop that contains its own exits.");
        if (NativeBlock.TryCompileLoop(outer.Body[0], _ => null, _ => null) is not null)
            throw new InvalidOperationException("An inner loop cannot leave an outer loop that is not compiled with it.");
    }

    internal static void Constants()
    {
        CheckProgram("""
            Const VatRate = 0.2
            Const SecondsPerDay = 24 * 60 * 60
            Const Place = "Bath"
            Const Greeting As String = "Hello, " & Place

            Function Vat(net As Double) As Double
                Return net * VATRATE
            End Function

            Function Shadow(vatRate As Integer) As Integer
                Return vatRate
            End Function

            Function Local() As Integer
                Const Size = 4
                Const Size2 = Size * -Size
                If Size2 < 0 Then
                    Const Size = 5
                    Return Size
                End If
                Return Size
            End Function

            Class Till
                Public Function Charge(net As Double) As Double
                    Return net + net * VatRate
                End Function
            End Class

            Const Whole As Double = 7
            Const Enabled = Not False And True
            Const Lowest = -9223372036854775808
            Const Small = -0.5
            Print Vat(50)
            Print SecondsPerDay
            Print Greeting
            Print Greeting.UCase()
            Print Shadow(3)
            Print Local()
            Print New Till().Charge(100)
            Print Whole / 2
            Print Enabled
            Print Lowest
            Print Small
            For index As Integer = 1 To 10 Step SecondsPerDay
                Print index
            Next index
            Select Case 86400
                Case SecondsPerDay
                    Print "a day"
            End Select
            Dim vat = New Dictionary(Of String, Double)()
            vat[Place] = VatRate
            Print vat["Bath"]
            """, "10\n86400\nHello, Bath\nHELLO, BATH\n3\n5\n120\n3.5\nTrue\n-9223372036854775808\n-0.5\n1\na day\n0.2");

        Reject("Const Rate = 1\nRate = 2", "Cannot assign to constant 'Rate'", 2);
        Reject("Const Rate = 1\nRate += 2", "Cannot assign to constant 'Rate'", 2);
        Reject("Const Rate = 1\nFor Rate = 1 To 2\nNext Rate", "Cannot assign to constant 'Rate'", 2);
        Reject("Const Rate = 1\nConst rate = 2", "already declared", 2);
        Reject("Const Rate = 1\nDim rate = 2", "already declared", 2);
        Reject("Sub S()\nDim a = 1\nConst a = 2\nEnd Sub", "already declared", 3);
        Reject("Sub S()\nConst a = 2\nDim a = 1\nEnd Sub", "already declared", 3);
        Reject("Sub S(a As Integer)\nConst a = 2\nEnd Sub", "already declared", 2);
        Reject("Const Total = 1\nFunction Total() As Integer\nReturn 1\nEnd Function", "already declared", 1);
        Reject("Const Early = Late\nConst Late = 1", "declared before it", 1);
        Reject("Const Now2 = Now()", "declared before it", 1);
        Reject("Const None = Nothing", "Integer, Double, Decimal, String or Boolean", 1);
        Reject("Const Price As DateTime = 1", "Integer, Double, Decimal, String or Boolean", 1);
        Reject("Const Price As Integer = 1.5", "expects Integer, but received Double", 1);
        Reject("Const Mixed = 1 & \"a\"", "does not accept", 1);
        Reject("Const Mixed = -\"a\"", "does not accept", 1);
        Reject("Const Huge = 9223372036854775807 + 1", "cannot be calculated", 1);
        Reject("Const Broken = 1 \\ 0", "cannot be calculated", 1);
        Reject("Const Missing", "requires a value", 1);
    }

    internal static void ModuleConstants()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-constants-");
        try
        {
            string units = Path.Combine(directory.FullName, "Units.bas");
            string program = Path.Combine(directory.FullName, "program.bas");
            File.WriteAllText(units, """
                Module Units
                    Const MetresPerMile = 1609.344
                    Const Label = "miles"

                    Function Metres(miles As Double) As Double
                        Const Factor = 1
                        Return miles * MetresPerMile * Factor
                    End Function
                End Module
                """);
            File.WriteAllText(program, """
                Import Units
                Const Double2 = Units.MetresPerMile * 2
                Const MetresPerMile = 1
                Print Units.Metres(2)
                Print Units.Label
                Print Double2
                Print MetresPerMile
                """);
            const string expected = "3218.688\nmiles\n3218.688\n1";
            RunFile(program, expected);
            string compiled = Path.ChangeExtension(program, ".blc");
            BasicEngine.CompileFile(program, compiled);
            RunFile(compiled, expected);

            // The constants of a compiled module stay available without its source.
            BasicEngine.CompileFile(units, Path.ChangeExtension(units, ".blc"));
            File.Delete(units);
            RunFile(program, expected);
            BasicEngine.CompileFile(program, compiled);
            RunFile(compiled, expected);

            File.WriteAllText(program, "Import Units\nUnits.MetresPerMile = 2");
            RejectFile(program, "Cannot assign to constant 'Units.MetresPerMile'", 2);
        }
        finally { directory.Delete(true); }
    }

    internal static void SessionConstants()
    {
        using var output = new StringWriter();
        using var session = new BasicSession(output);
        session.Submit("Const Rate = 3");
        session.Submit("Function Triple(value As Integer) As Integer\nReturn value * Rate\nEnd Function");
        session.Submit("Print Triple(4)\nPrint Rate + 1");
        ExpectError(() => session.Submit("Const Rate = 4"), "already declared", 1);
        ExpectError(() => session.Submit("Dim Rate = 4"), "already declared", 1);
        ExpectError(() => session.Submit("Rate = 4"), "Cannot assign", 1);
        session.Submit("Dim total = 1\ntotal += Rate\nPrint total");
        ExpectError(() => session.Submit("Const total = 4"), "already declared", 1);
        session.Reset();
        session.Submit("Const Rate = 9\nPrint Rate");
        CheckOutput(output, "12\n4\n4\n9");
    }

    internal static void ShorthandAssignment()
    {
        CheckProgram("""
            Type Person
                Age As Integer
            End Type

            Class Shelf
                Public Items As Integer[]
                Public Label As String
                Public Lookups As Integer
                Private stored As Integer
                Public Property Level As Integer
                    Get
                        Return Me.stored
                    End Get
                    Set
                        Me.stored = Value
                    End Set
                End Property
                Public Sub New()
                    Me.Items = New Integer[4]
                End Sub
                Public Function NextIndex() As Integer
                    Me.Lookups += 1
                    Return Me.Lookups
                End Function
                Public Function Self() As Shelf
                    Me.Lookups += 10
                    Return Me
                End Function
            End Class

            Dim n = 10
            n += 5
            n -= 3 - 1
            n *= 2 + 1
            Print n
            Dim ratio = 9.0
            ratio /= 2
            ratio += 1
            Print ratio
            Dim text = "a"
            text &= "b" & "c"
            Print text

            Dim shelf = New Shelf()
            shelf.Label &= "top"
            shelf.Level += 4
            shelf.Level *= shelf.Level
            Print shelf.Label & ToStr(shelf.Level)
            shelf.Items[shelf.NextIndex()] += 7
            shelf.Items[shelf.NextIndex() - 1] += 1
            Print shelf.Items[1]
            Print shelf.Lookups
            shelf.Self().Items[0] -= 2
            shelf.Self().Level += 1
            Print shelf.Lookups
            Print shelf.Items[0]
            Print shelf.Level

            Dim people = New Person[2]
            people[1].Age += 30
            people[2 - 1].Age += 1
            Print people[1].Age
            Print people[0].Age
            Dim counts = New Dictionary(Of String, Integer)()
            For Each word In Split("a,b,a", ",")
                If Not counts.ContainsKey(word) Then
                    counts[word] = 0
                End If
                counts[word] += 1
            Next word
            Print counts["a"]
            For repeat As Integer = 1 To 5000
                n += repeat
            Next repeat
            Print n
            """, "39\n5.5\nabc\ntop16\n8\n2\n22\n-2\n17\n31\n0\n2\n12502539");

        Reject("Dim n = 1\nn += \"a\"", "does not accept", 2);
        Reject("Dim n = 1\nn /= 2", "Assignment expects Integer", 2);
        Reject("missing += 1", "missing", 1);
        Reject("Print 1\n1 += 1", "assignment target", 2);
        Reject("Sub S()\nEnd Sub\nS() += 1", "assignment target", 3);
    }

    internal static void TextWithValues()
    {
        CheckProgram("""
            Enum Status
                Late
            End Enum
            Function Name(index As Integer) As String
                Return $"train {index}"
            End Function
            Class Service
                Public Seats As Integer
                Public Function Shown(extra As Integer) As String
                    Return $"{Me.Seats}+{extra}={Me.Seats + extra}"
                End Function
            End Class
            Dim number = 4
            Dim fare = 12.5
            Dim missing As String?
            Dim stations = New Dictionary(Of String, Integer)()
            stations["Bath Spa"] = 2
            Dim service = New Service()
            service.Seats = 72
            Print $"Platform {number}"
            Print $"{number}"
            Print $""
            Print $"no values" & "!"
            Print Len($"{number}{number}")
            Print $"Fare {fare}, {fare > 10}, {Status.Late}, {missing}"
            Print $"He said ""{ Name(number + 1) }"" {{{number}}} {{}}"
            Print $"Bath Spa has {stations["Bath Spa"]} platforms"
            Print $"outer {$"inner {ToStr(number) & "}"}"} end"
            Print $"{fare.FormatNumber("0.00")}" & $"{MakeDate(2026, 7, 1).FormatDateTime("yyyy")}"
            Print service.Shown(3)
            Print $"🚂 {"café"}: {number * 2}".UCase()
            Print "a" & $"{number}" = "a4"
            """, "Platform 4\n4\n\nno values!\n2\nFare 12.5, True, Status.Late, Nothing\n" +
                "He said \"train 5\" {4} {}\nBath Spa has 2 platforms\nouter inner 4} end\n12.502026\n72+3=75\n🚂 CAFÉ: 8\nTrue");

        // A routine named ToStr belongs to the program, and does not change the text.
        CheckProgram("""
            Function ToStr(value As Integer) As String
                Return "mine"
            End Function
            Print $"{4}" & ToStr(4)
            """, "4mine");
        // Text without values is a literal, so a constant can hold it.
        CheckProgram("""
            Const Braces = $"{{}}"
            Print Braces
            """, "{}");

        Reject("Dim number = 4\nPrint $\"Platform {number\"", "Unterminated string literal.", 2);
        Reject("Print $\"Platform {4", "Unterminated string literal.", 1);
        Reject("Print $\"Platform {4 ' comment }\"\nPrint 1", "Unterminated string literal.", 1);
        Reject("Print $\"Platform", "Unterminated string literal.", 1);
        Reject("Print $\"Platform }\"", "Write }} to show a } in text that begins with $.", 1);
        Reject("Print $\"Platform {}\"", "Expected an expression between { and }.", 1);
        Reject("Print $\"Platform {4 5}\"", "Expected } after the expression, but received '5'.", 1);
        Reject("Print $\"{4.5:0.00}\"", "Unexpected character ':'. Use a routine such as FormatNumber to format a value.", 1);
        Reject("Print $\"Platform {unknown}\"", "unknown", 1);
        Reject("Print $\"Platform {New List(Of String)()}\"", "'ToStr' expects", 1);
        Reject("Print $4", "Unexpected character '$'.", 1);
        Reject("Const Number = 4\nConst Text = $\"{Number}\"", "Constant", 2);
        // The position is that of the value, and that of the $ when the text does not end.
        ExpectColumn("Print $\"ab {1 + \"x\"}\"", 15);
        ExpectColumn("Print $\"ab {New List(Of String)()}\"", 13);
        ExpectColumn("Print 1 & $\"ab {4 & \"c\"", 11);
    }

    private static void ExpectColumn(string source, int column)
    {
        try { BasicEngine.Check(source); }
        catch (BasicException error)
        {
            if (error.Span.Column != column)
                throw new InvalidOperationException($"Expected column {column}, but received {error.Span.Column}: {error.Message}");
            return;
        }
        throw new InvalidOperationException($"Expected an error in: {source}");
    }

    internal static void EarlierNames()
    {
        // These words were ordinary names before 0.48 and stay valid ones.
        CheckProgram("""
            Function Continue(value As Integer) As Integer
                Return value + 1
            End Function
            Sub Exit()
                Print "exit"
            End Sub
            Sub ElseIf(value As Integer)
                Print value
            End Sub
            Dim exit = 1
            Dim const = 2
            Dim elseif = 3
            Dim continue = 4
            If exit = 1 Then
                exit = 5
                const = 6
                elseif = 7
                continue = 8
                Exit()
                ElseIf(9)
                elseif += 1
            End If
            Print exit + const + elseif + Continue(continue)
            """, "exit\n9\n28");
    }

    internal static void FunctionReferences()
    {
        CheckProgram("""
            Delegate Function Transform(n As Integer) As Integer
            Class Stepper
                Public StepBy As Transform
                Public Function Apply(n As Integer) As Integer
                    Return Me.StepBy.Invoke(n)
                End Function
            End Class
            Function Choose(twice As Boolean) As Transform
                If twice Then
                    Return AddressOf DoubleIt As Transform
                End If
                Return AddressOf Increment As Transform
            End Function
            Function Increment(value As Integer) As Integer
                Print "called"
                Return value + 1
            End Function
            Function DoubleIt(value As Integer) As Integer
                Return 2 * value
            End Function
            Dim actions = New List(Of Transform)()
            actions.Add(Choose(False))
            actions.Add(Choose(True))
            Dim stepper = New Stepper()
            Print stepper.StepBy = Nothing
            stepper.StepBy = actions[0]
            Dim saved = stepper.StepBy
            stepper.StepBy = actions[1]
            Print stepper.Apply(10)
            Print saved.Invoke(20)
            saved = AddressOf doubleit As transform
            Print saved.Invoke(25)
            Print AddressOf DoubleIt As Transform.Invoke(21)
            """, "True\n20\ncalled\n21\n50\n42");

        CheckProgram("""
            Delegate Function Describe(amount As Integer) As String
            Function MakeLabel(prefix As String) As Describe
                Dim suffix = " each"
                Dim label = Function(count) Captures(prefix As String, suffix As String) As Describe
                    Dim text = prefix & ToStr(count)
                    Return text & suffix
                End Function
                prefix = "changed"
                suffix = ""
                Return label
            End Function
            Dim adult = MakeLabel("Adult ")
            Dim child = MakeLabel("Child ")
            Dim saved = adult
            Print adult <> child
            Print adult = saved
            Print child.Invoke(3)
            Print saved.Invoke(2)
            """, "True\nTrue\nChild 3 each\nAdult 2 each");

        CheckProgram("""
            Delegate Function Probe() As Boolean
            Function Exists() As Boolean
                Return FileExists("test.txt")
            End Function
            Dim f = AddressOf Exists As Probe
            Try
                Transaction
                    Print f.Invoke()
                End Transaction
            Catch err
                Print InStr(err.Message, "Transaction") > 0
            End Try
            """, "True");

        const string declarations = """
            Delegate Function Transform(n As Integer) As Integer
            Function PlusOne(x As Integer) As Integer
                Return x + 1
            End Function
            """ + "\n";
        Reject(declarations + "Dim f = AddressOf Missing As Transform", "named non-generic Function", 5);
        Reject(declarations + "Dim f = AddressOf PlusOne As String", "delegate signature", 5);
        Reject(declarations + "Dim f = AddressOf PlusOne As Transform.", "identifier", 5);
        Reject(declarations + "Dim f As Transform = PlusOne", "Unknown variable", 5);
        Reject(declarations + "Dim f As Transform = PlusOne(2)", "Transform", 5);
        Reject(declarations + "Dim f = AddressOf PlusOne As Transform\nPrint f.Invoke()", "expects 1", 6);
        Reject(declarations + "Dim f = AddressOf PlusOne As Transform\nPrint f.Invoke(True)", "Integer", 6);
        Reject(declarations + "Delegate Function Other(x As Integer) As Integer\nDim f As Other = AddressOf PlusOne As Transform",
            "Other", 6);

        const string closure = declarations + "Dim rate = 2\nDim f = Function(x) Captures(rate As Integer) As Transform\n";
        Reject(closure + "rate = x\nReturn rate\nEnd Function", "read-only", 7);
        Reject(closure + "Rate += x\nReturn rate\nEnd Function", "read-only", 7);
        Reject(closure + "For rate = 1 To 3\nNext rate\nReturn x\nEnd Function", "read-only", 7);
        Reject(closure + "Return x\nEnd Function\nPrint f.Invoke(True)", "Integer", 9);
        Reject(declarations + "Dim f = Function(x) Captures(later As Integer) As Transform\nReturn x\nEnd Function\nDim later = 1",
            "requires a visible variable", 5);

        using var output = new StringWriter();
        using var session = new BasicSession(output);
        session.Submit(declarations);
        session.Submit("Dim f = AddressOf PlusOne As Transform");
        session.Submit("Dim g = AddressOf plusone As transform\nPrint g.Invoke(f.Invoke(40))");
        ExpectError(() => session.Submit("Dim missing = AddressOf Unknown As Transform"), "named non-generic Function", 1);
        session.Submit("Print f.Invoke(9)");
        session.Submit("Dim factor = 3");
        session.Submit("""
            Dim scale = Function(value) Captures(factor As Integer) As Transform
                Return value * factor
            End Function
            """);
        session.Submit("factor = 8");
        // Both Function expressions start at the same line and column in separate submissions.
        session.Submit("""
            Dim shift = Function(value) Captures(factor As Integer) As Transform
                Return value + factor
            End Function
            """);
        session.Submit("Print scale.Invoke(4)\nPrint shift.Invoke(5)");
        session.Reset();
        ExpectError(() => session.Submit("Dim f = AddressOf PlusOne As Transform"), "AddressOf", 1);
        CheckOutput(output, "42\n10\n12\n13");
    }

    private static void CheckProgram(string program, string expected)
    {
        using var sourceOutput = new StringWriter();
        BasicEngine.Run(program, sourceOutput);
        CheckOutput(sourceOutput, expected);

        var directory = Directory.CreateTempSubdirectory("geobasic-everyday-");
        try
        {
            string source = Path.Combine(directory.FullName, "everyday.bas");
            string artifact = Path.ChangeExtension(source, ".blc");
            File.WriteAllText(source, program);
            BasicEngine.CompileFile(source, artifact);
            RunFile(artifact, expected);
        }
        finally { directory.Delete(true); }
    }

    private static void RunFile(string path, string expected)
    {
        using var output = new StringWriter();
        BasicEngine.RunFile(path, output);
        CheckOutput(output, expected);
    }

    private static void CheckOutput(StringWriter output, string expected)
    {
        string actual = output.ToString().ReplaceLineEndings("\n").TrimEnd();
        if (actual != expected)
            throw new InvalidOperationException($"Expected:\n{expected}\nReceived:\n{actual}");
    }

    private static void Reject(string source, string message, int line) =>
        ExpectError(() => BasicEngine.Check(source), message, line, source);

    private static void RejectFile(string path, string message, int line) =>
        ExpectError(() => BasicEngine.CheckFile(path), message, line);

    private static void ExpectError(Action action, string message, int line, string source = "")
    {
        try { action(); }
        catch (BasicException error)
        {
            if (error.Message.Contains(message, StringComparison.OrdinalIgnoreCase) && error.Span.Line == line)
                return;
            throw new InvalidOperationException(
                $"Expected '{message}' on line {line}, received '{error.Message}' on line {error.Span.Line}:\n{source}");
        }
        throw new InvalidOperationException($"Expected an error containing '{message}':\n{source}");
    }
}
