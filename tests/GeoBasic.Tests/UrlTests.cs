using GeoBasic.Core;
using System.Collections;
using System.Reflection;

internal static class UrlTests
{
    // Expected values follow RFC 3986 and are written out rather than computed.
    private static readonly (string Text, string Encoded)[] Pairs =
    [
        ("", ""),
        ("Bath & Wells", "Bath%20%26%20Wells"),
        ("AZaz09-._~", "AZaz09-._~"),
        ("!*'();:@&=+$,/?#[]%", "%21%2A%27%28%29%3B%3A%40%26%3D%2B%24%2C%2F%3F%23%5B%5D%25"),
        ("\"<>\\^`{|}", "%22%3C%3E%5C%5E%60%7B%7C%7D"),
        ("café λ 😀", "caf%C3%A9%20%CE%BB%20%F0%9F%98%80"),
        ("\0\t\r\n\u007f", "%00%09%0D%0A%7F"),
        ("%20", "%2520")
    ];

    public static void EncodingAndDecoding()
    {
        var span = new SourceSpan(3, 5) { SourceName = "url.bas" };
        foreach (var (text, encoded) in Pairs)
        {
            Check("URLEncode", text, encoded);
            Check("URLDecode", encoded, text);
        }
        Check("URLDecode", "caf%c3%a9", "café");
        Check("URLDecode", "a+b", "a+b");
        Check("URLDecode", "%252F", "%2F");
        Check("URLDecode", "é%20é%C3%A9.", "é éé.");
        Check("URLDecode", "%EF%BB%BFx", "\ufeffx");

        CheckFault("URLEncode", "a\ud83d", "'URLEncode' cannot encode text which contains invalid Unicode.");
        CheckFault("URLEncode", "\ude00a", "'URLEncode' cannot encode text which contains invalid Unicode.");
        foreach (var (text, position) in new[] { ("%", 1), ("ab%4", 3), ("%zz", 1), ("%20%4g", 4), ("100% sure", 4), ("% 1", 1), ("%+1", 1), ("%٣٣", 1) })
            CheckFault("URLDecode", text, $"'URLDecode' expects two hexadecimal digits after the '%' at position {position}.");
        foreach (var (text, position) in new[] { ("%FF", 1), ("ab%C3", 3), ("%C3é", 1), ("%C0%AF", 1), ("%20x%ED%A0%80", 5) })
            CheckFault("URLDecode", text, $"'URLDecode' found bytes which are not valid UTF-8 in the escapes at position {position}.");

        void Check(string name, string text, string expected)
        {
            Require(StandardLibrary.Invoke(name, [text], span, TextReader.Null) is string actual && actual == expected,
                $"{name} returned an unexpected result for '{text}'.");
            Require(StandardLibrary.TryInvokeStringBuiltin(name, [VmValue.FromObject(text)], span, out var fast) &&
                fast.ToObject() is string direct && direct == expected, $"{name} has no equivalent VM fast path for '{text}'.");
        }

        void CheckFault(string name, string text, string message)
        {
            foreach (var action in new Action[]
            {
                () => StandardLibrary.Invoke(name, [text], span, TextReader.Null),
                () => StandardLibrary.TryInvokeStringBuiltin(name, [VmValue.FromObject(text)], span, out _)
            })
            {
                try { action(); }
                catch (BasicException error)
                {
                    Require(error.Message == message && error.Span == span, $"Unexpected {name} diagnostic: {error.Message}");
                    continue;
                }
                throw new InvalidOperationException($"Expected {name} to reject '{text}'.");
            }
        }
    }

    public static void LanguageCalls()
    {
        const string source = """
            Function Work(text As String) As String
                Dim parts = New String[2]
                parts[0] = text.URLEncode()
                parts[1] = URLDecode(parts[0])
                Return Join(parts, "|")
            End Function
            Print Work("Bath & Wells")
            Print Work("café/1+1=2")
            Try
                Print Work(CharFromCode(55296))
            Catch problem
                Print problem.Message
                Print problem.Line
            End Try
            """;
        const string expected = "Bath%20%26%20Wells|Bath & Wells\ncaf%C3%A9%2F1%2B1%3D2|café/1+1=2\n" +
            "'URLEncode' cannot encode text which contains invalid Unicode.\n3";
        Verify(source, expected);
        Verify("""
            Dim name = "Bath & Wells"
            Print name.urlencode().UrlDecode() = name
            Transaction
                Print URLEncode(name)
            End Transaction
            Try
                Print "50%".URLDecode()
            Catch problem
                Print problem.Message
                Print problem.Line
            End Try
            """, "True\nBath%20%26%20Wells\n'URLDecode' expects two hexadecimal digits after the '%' at position 3.\n7");
        // A program's own routine keeps its meaning.
        Verify("""
            Function URLEncode(text As String) As String
                Return "custom " & text
            End Function
            Function Work(text As String) As String
                Dim parts = New String[1]
                parts[0] = URLEncode(text)
                Return parts[0]
            End Function
            Print Work("a b")
            """, "custom a b");
        // An object routine keeps its native compilation when it encodes text.
        Verify("""
            Class Link
                Public Function Address(name As String) As String
                    Return "/" & URLEncode(name) & "?" & name.URLEncode().URLDecode()
                End Function
            End Class
            Function Work(item As Link) As String
                Dim result = ""
                For index As Integer = 1 To 2
                    result = result & item.Address("a b")
                Next index
                Return result
            End Function
            Print Work(New Link())
            """, "/a%20b?a b/a%20b?a b");

        ExpectCheckError("Print URLEncode()", "expects 1");
        ExpectCheckError("Print URLEncode(42)", "expects String");
        ExpectCheckError("Print URLDecode(\"a\", \"b\")", "expects 1");
        ExpectCheckError("Dim value As Integer = URLDecode(\"1\")", "Integer");

        if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported ||
            !System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeCompiled)
            return;
        var syntax = Parser.Parse(source);
        TypeChecker.Check(syntax);
        var block = NativeBlock.TryCompileRoutine(syntax.Routines.Single(), _ => null, StandardLibrary.IsBuiltIn) ??
            throw new InvalidOperationException("Expected native URL encoding operations.");
        var context = new NativeBlockContext([new Cell("String", "a b")], [], block.Locations);
        Require(block.TryInvoke(context, out var result) && context.Entered && result.ToObject() is "a%20b|a b",
            "Native URL routine returned an incorrect result.");

        using var output = new StringWriter();
        var execution = new Interpreter.Execution(syntax, output, TextReader.Null);
        execution.AddBytecode(BytecodeCompiler.Compile(syntax));
        execution.Run();
        var targets = (IDictionary)typeof(Interpreter.Execution).GetField("routineCallTargets",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(execution)!;
        var target = targets[syntax.Routines.Single()]!;
        Require(target.GetType().GetField("directClass", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target) is not null,
            "Expected direct CLR compilation of a routine which encodes URLs.");
    }

    public static void ResponseAddress()
    {
        BasicEngine.Check("""
            Dim response As HttpResponse
            Dim address As String = response.Url
            Dim values As Dictionary(Of String,String[]) = response.QueryValues()
            """);
        ExpectCheckError("Dim response As HttpResponse\nresponse.Url = \"\"", "read-only");
        ExpectCheckError("Dim response As HttpResponse\nPrint response.Url()", "not a method");
        ExpectCheckError("Dim response As HttpResponse\nPrint response.QueryValues", "must be called");
        ExpectCheckError("Dim response As HttpResponse\nPrint response.QueryValues(\"a\")", "expects 0");
        ExpectCheckError("Dim response As HttpResponse\nPrint response.QueryValue()", "no method");

        using var server = new HttpTests.LoopbackServer();
        // The server returns the path and query it received, so the comparison shows
        // that Url is the address that was requested rather than the text supplied.
        Verify($$"""
            Sub Show(values As Dictionary(Of String,String[]))
                For Each entry In values
                    Print "[" & entry.Key & "]=" & Join(entry.Value, "|")
                Next entry
            End Sub
            Dim name = "Bath & Wells, café+"
            Dim response = HttpRequest("GET", "{{server.Url}}/query?name=" & name.URLEncode() & "&line=a+b&line=c%3Dd=e&flag&=anon&&Name=é x#part")
            Print response.Url = "{{server.Url}}" & response.Body
            Print response.Url
            Show(response.QueryValues())
            Dim changed = response.QueryValues()
            changed["line"][0] = "changed"
            changed.Remove("name")
            Print response.QueryValues()["line"][0]
            Print response.QueryValues().Count
            Print HttpRequest("GET", "{{server.Url}}/query").QueryValues().Count
            Print HttpRequest("GET", "{{server.Url}}/query?").QueryValues().Count
            Dim redirect = HttpRequest("GET", "{{server.Url}}/redirect")
            Print redirect.Url
            Dim invalid = HttpRequest("GET", "{{server.Url}}/query?name=%FF")
            Print invalid.Url
            Try
                Print invalid.QueryValues().Count
            Catch problem
                Print problem.Message
                Print problem.Line
            End Try
            Dim missing As HttpResponse
            Try
                Print missing.QueryValues().Count
            Catch problem
                Print problem.Message
            End Try
            """, $"""
            True
            {server.Url}/query?name=Bath%20%26%20Wells%2C%20caf%C3%A9%2B&line=a+b&line=c%3Dd=e&flag&=anon&&Name=%C3%A9%20x
            [name]=Bath & Wells, café+
            [line]=a b|c=d=e
            [flag]=
            []=anon
            [Name]=é x
            a b
            5
            0
            0
            {server.Url}/redirect
            {server.Url}/query?name=%FF
            'QueryValues' found a name or value which is not percent-encoded UTF-8.
            23
            Cannot access a member of Nothing.
            """.ReplaceLineEndings("\n"));

        // Credentials in an address are not sent, so they are not part of Url.
        string authority = server.Url["http://".Length..];
        Verify($"""Print HttpRequest("GET", "HTTP://user:pass@{authority}/query?a=1").Url""", $"{server.Url}/query?a=1");
        // An API client joins the path to its endpoint before the request is sent.
        Verify($"""
            Dim client = New API("{server.Url}/")
            Dim reply = client.Get("query?station=BRI")
            Print reply.Url
            Print reply.QueryValues()["station"][0]
            """, $"{server.Url}/query?station=BRI\nBRI");
        // A completion handler receives only the response.
        Verify($"""
            Sub Completed(response As HttpResponse)
                Print response.Url
                Print response.QueryValues()["code"][0]
            End Sub
            Async(HttpRequest("GET", "{server.Url}/query?code=A%2FB") As HttpResponse, Completed)
            """, $"{server.Url}/query?code=A%2FB\nA/B");
    }

    private static void Verify(string source, string expected)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-url-");
        try
        {
            string path = Path.Combine(directory.FullName, "main.bas");
            string compiled = Path.ChangeExtension(path, ".blc");
            File.WriteAllText(path, source);
            BasicEngine.CompileFile(path, compiled);
            foreach (string input in new[] { path, compiled })
            {
                using var output = new StringWriter();
                BasicEngine.RunFile(input, output);
                string actual = output.ToString().ReplaceLineEndings("\n").TrimEnd('\n');
                Require(actual == expected, $"{Path.GetExtension(input)} expected:\n{expected}\nactual:\n{actual}");
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void ExpectCheckError(string source, string expected)
    {
        try { BasicEngine.Check(source); }
        catch (BasicException error) when (error.Message.Contains(expected, StringComparison.OrdinalIgnoreCase)) { return; }
        throw new InvalidOperationException($"Expected a type error containing '{expected}' for: {source}");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
