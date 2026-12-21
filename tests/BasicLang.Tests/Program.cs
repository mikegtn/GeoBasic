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

Console.WriteLine($"{tests.Length - failures}/{tests.Length} passed");
return failures == 0 ? 0 : 1;
