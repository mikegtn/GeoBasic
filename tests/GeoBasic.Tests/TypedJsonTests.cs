using System.Text.Json;
using GeoBasic.Core;

internal static class TypedJsonTests
{
    public static void RoundTrip()
    {
        const string source = """"
            Type Point
                X As Integer
                Y As Double
            End Type
            Enum State
                Ready = 3
                Waiting = 4
            End Enum
            Class Item
                Public Property Name As String
                Public Property Enabled As Boolean
                Public Sub New()
                    Me.Enabled = True
                End Sub
            End Class
            Class BaseEnvelope
                Public Overridable Property Score As Integer
            End Class
            Class Envelope Inherits BaseEnvelope
                Private hidden As String
                Public Property Title As String
                Public Child As Item
                Public Items As List(Of Item)
                Public Points As Dictionary(Of String,Point[])
                Public Status As State
                Public OptionalCount As Integer?
                Public Timestamp As DateTime
                Public Interval As Duration
                Public Payload As JsonValue
                Public Overrides Property Score As Integer
                    Get
                        Return MyBase.Score + 10
                    End Get
                    Set
                        MyBase.Score = Value - 10
                    End Set
                End Property
                Public ReadOnly Property Summary As String
                    Get
                        Return Me.Title & " summary"
                    End Get
                End Property
                Public Sub New()
                    Me.Title = "default"
                    Me.hidden = "not a serialised member"
                End Sub
            End Class
            Dim json = "{""score"":27,""child"":{""name"":""Bath""},""items"":[null,{""name"":""Wells"",""enabled"":false}],""points"":{""A"":[{""x"":5,""y"":2.5}],""a"":[]},""status"":4,""optionalCount"":null,""timestamp"":""2026-12-21T12:34:56Z"",""interval"":""01:30:00"",""payload"":null,""summary"":""ignored"",""unrecognised"":123}"
            Dim item = JsonDeserialize(Of Envelope)(json)
            Print item.Score
            Print item.Title
            Print item.Child.Name
            Print item.Child.Enabled
            Print item.Items[0] = Nothing
            Print item.Items[1].Name
            Print item.Items[1].Enabled
            Print item.Points["A"][0].X
            Print item.Points["A"][0].Y
            Print item.Points["a"].Length
            Print item.Status
            Print item.OptionalCount = Nothing
            Print item.Timestamp.Year()
            Print TotalMinutes(item.Interval)
            Print item.Payload.JsonKind()
            Dim parent As BaseEnvelope = item
            Print JsonSerialize(parent)
            Dim copy = JsonDeserialize(Of Envelope)(ParseJson(JsonSerialize(parent)))
            Print copy.Score
            Print copy.Summary
            Print JsonDeserialize(Of State)("""rEaDy""")
            Print JsonSerialize(Nothing)
            Print JsonDeserialize(Of JsonValue)("null").JsonKind()
            Print JsonDeserialize(Of Envelope)("null") = Nothing
            Dim values = JsonDeserialize(Of List(Of Integer?))("[1,null,3]")
            Print JsonSerialize(values)
            Dim sharedItems = New Item[2]
            sharedItems[0] = item.Child
            sharedItems[1] = item.Child
            Print JsonSerialize(sharedItems)
            """";

        ForBoth(source, lines =>
        {
            string[] prelude = ["27", "default", "Bath", "True", "True", "Wells", "False", "5", "2.5", "0", "State.Waiting", "True", "2026", "90", "Null"];
            Require(lines.Length == 24 && lines.Take(prelude.Length).SequenceEqual(prelude), string.Join('\n', lines));

            using var json = JsonDocument.Parse(lines[15]);
            JsonElement result = json.RootElement;
            Require(result.GetProperty("Score").GetInt64() == 27 && result.GetProperty("Summary").GetString() == "default summary",
                "Overridden and read-only public properties were not evaluated.");
            Require(result.GetProperty("Child").GetProperty("Name").GetString() == "Bath" &&
                result.GetProperty("Items")[0].ValueKind == JsonValueKind.Null &&
                result.GetProperty("Points").GetProperty("A")[0].GetProperty("X").GetInt64() == 5 &&
                result.GetProperty("Points").GetProperty("a").GetArrayLength() == 0, "Nested typed JSON mapping is incorrect.");
            Require(result.GetProperty("Status").GetString() == "Waiting" && result.GetProperty("OptionalCount").ValueKind == JsonValueKind.Null &&
                result.GetProperty("Timestamp").GetString() == "2026-12-21T12:34:56.0000000+00:00" &&
                result.GetProperty("Interval").GetString() == "01:30:00" && result.GetProperty("Payload").ValueKind == JsonValueKind.Null,
                "Scalar typed JSON mapping is incorrect.");
            Require(!result.TryGetProperty("hidden", out _) && !result.TryGetProperty("unrecognised", out _),
                "Private and unknown members must not be serialised.");
            Require(lines.Skip(16).Take(7).SequenceEqual(new[] { "27", "default summary", "State.Ready", "null", "Null", "True", "[1,null,3]" }),
                "Typed JSON did not round trip correctly: " + string.Join('\n', lines));
            using var shared = JsonDocument.Parse(lines[23]);
            Require(shared.RootElement[0].GetProperty("Name").GetString() == "Bath" &&
                shared.RootElement[1].GetProperty("Name").GetString() == "Bath", "Shared acyclic references should be serialised twice.");
        });
    }

    public static void Errors()
    {
        const string source = """
            Class Node
                Public Child As Node
                Public Name As String
            End Class
            Class Required
                Public Sub New(name As String)
                End Sub
            End Class
            Abstract Class AbstractNode
            End Class
            Interface INode
            End Interface
            Class Broken
                Public ReadOnly Property Name As String
                    Get
                        Throw "getter failed"
                    End Get
                End Property
            End Class
            Class Fussy
                Private stored As String
                Public Property Name As String
                    Get
                        Return Me.stored
                    End Get
                    Set
                        Throw "setter failed"
                    End Set
                End Property
            End Class
            Dim cyclic = New Node()
            cyclic.Child = cyclic
            Try
                Print JsonSerialize(cyclic)
            Catch error
                Print error.Message
            End Try
            Try
                Print JsonDeserialize(Of Node)("{""name"":true}")
            Catch error
                Print error.Message
            End Try
            Try
                Print JsonDeserialize(Of Node)("{""name"":""one"",""NAME"":""two""}")
            Catch error
                Print error.Message
            End Try
            Try
                Print JsonDeserialize(Of Integer)("null")
            Catch error
                Print error.Message
            End Try
            Try
                Print JsonDeserialize(Of Integer)("1.2")
            Catch error
                Print error.Message
            End Try
            Try
                Print JsonDeserialize(Of Required)("{}")
            Catch error
                Print error.Message
            End Try
            Try
                Print JsonDeserialize(Of AbstractNode)("{}")
            Catch error
                Print error.Message
            End Try
            Try
                Print JsonDeserialize(Of INode)("{}")
            Catch error
                Print error.Message
            End Try
            Try
                Print JsonDeserialize(Of Node)("{")
            Catch error
                Print error.Message
            End Try
            Try
                Print JsonSerialize(New Broken())
            Catch error
                Print error.Message
            End Try
            Try
                Print JsonDeserialize(Of Fussy)("{""Name"":""one""}")
            Catch error
                Print error.Message
            End Try
            """;

        ForBoth(source, lines =>
        {
            string[] fragments = ["$.Child: A cyclic reference", "$.name: JSON value cannot be assigned to 'String'",
                "multiple properties matching the same typed member", "JSON null cannot be assigned to 'Integer'",
                "JSON value cannot be assigned to 'Integer'", "public parameterless constructor", "abstract class",
                "concrete class", "Invalid JSON", "getter failed", "setter failed"];
            Require(lines.Length == fragments.Length && lines.Zip(fragments).All(pair => pair.First.Contains(pair.Second, StringComparison.Ordinal)),
                "Unexpected JSON errors: " + string.Join('\n', lines));
        });
    }

    private static void ForBoth(string source, Action<string[]> check)
    {
        using (var output = new StringWriter())
        {
            BasicEngine.Run(source, output);
            check(Lines(output));
        }

        var directory = Directory.CreateTempSubdirectory("geobasic-typed-json-");
        try
        {
            string sourcePath = Path.Combine(directory.FullName, "main.bas");
            string compiledPath = Path.ChangeExtension(sourcePath, ".blc");
            File.WriteAllText(sourcePath, source);
            BasicEngine.CompileFile(sourcePath, compiledPath);
            using var output = new StringWriter();
            BasicEngine.RunFile(compiledPath, output);
            check(Lines(output));
        }
        finally { directory.Delete(recursive: true); }
    }

    private static string[] Lines(StringWriter output) =>
        output.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
