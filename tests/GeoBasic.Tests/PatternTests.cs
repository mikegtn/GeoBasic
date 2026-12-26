using GeoBasic.Core;

internal static class PatternTests
{
    internal static void Run()
    {
        CheckProgram("""
            Dim found As RegexMatchResult = RegexMatch("at PAD:12, PAD:44", "[A-Z]+:(?<platform>[0-9]+)")
            Print found.Value
            Print found.Index
            Print found.Length
            Print ValueOr(found.Group(0), "missing")
            Print ValueOr(found.Group("platform"), "missing")
            Print RegexMatch("none", "[0-9]+") = Nothing
            Print RegexReplace("AB:7 CD:8", "([A-Z]+):(?<platform>[0-9]+)", "${platform}-$1")
            Print GlobMatch("report.TXT", "*.txt", True)
            Print GlobMatch("report.txt.bak", "*.txt")
            """, "PAD:12\n3\n6\nPAD:12\n12\nTrue\n7-AB 8-CD\nTrue\nFalse");
        GroupsAndLimits();
        GlobEscapes();
    }

    private static void GroupsAndLimits()
    {
        CheckProgram("""
            Dim found = RegexMatch("🚆x", "(?<optional>q)?(?<empty>())(?<7>x)")
            Print found.Index
            Print found.Length
            Print found.GroupCount
            Print found.Group("optional") = Nothing
            Print found.Group("empty") = ""
            Print found.Group(9223372036854775807) = Nothing
            Print found.Group("missing") = Nothing
            Print found.Group(7).ValueOr("missing")
            Print RegexMatch("abc", "").Length
            Print RegexMatch("abc", "A") = Nothing
            Print "abc".RegexMatch("A", True).Value
            Print RegexReplace("q", "", "-")
            Print RegexReplace("abc", "X", "x")
            Print RegexReplace("a b", "(a)?b", "[$1/$$/$&/$0]")
            Print GlobMatch("", "")
            Print GlobMatch("", "*")
            Print GlobMatch("a*", "a\*")
            Print GlobMatch("z", "[a-z]")
            Print GlobMatch("ab", "a?")
            Print GlobMatch("a" & CharFromCode(10) & "b", "a*b")
            """, """
            2
            1
            5
            True
            True
            True
            True
            x
            0
            True
            a
            -q-
            abc
            a [/$/b/b]
            True
            True
            True
            False
            True
            True
            """);

        CheckProgram("""
            Sub Report(pattern As String, text As String, replacement As String)
                Try
                    Print RegexReplace(text, pattern, replacement)
                Catch err
                    Print err.Message
                End Try
            End Sub

            Report("(", "", "")
            Report("(x)", "x", "${missing}")
            Report("(x)", "x", "${1")
            Dim text = "a"
            For index As Integer = 1 To 15
                text &= text
            Next index
            Dim replacement = "$1"
            For index As Integer = 1 To 8
                replacement &= replacement
            Next index
            Report("(.{1024})", text, replacement)
            Report("^(a+)+$", text & "!", "")
            Report(text, "a", "")
            For index As Integer = 1 To 6
                text &= text
            Next index
            Report("a", text, "")
            """, """
            Invalid regular expression at offset 1.
            Regex replacement refers to a group that is not in the pattern.
            Regex replacement group is missing a closing brace.
            Regex replacement exceeds the 4194304-character output limit.
            Regular expression exceeded its evaluation time limit.
            Regex pattern exceeds the 4096-character limit.
            Pattern input exceeds the 1048576-character limit.
            """);
    }

    private static void GlobEscapes()
    {
        CheckProgram("""
            Print GlobMatch("prefixc", "*\c")
            Print GlobMatch("prefixC", "*\c")
            Print GlobMatch("prefixC", "*\c", True)
            Print GlobMatch("C:\dir\leaf", "*\\leaf")
            Print GlobMatch("C:/dir/leaf", "*\\leaf")
            Print GlobMatch("a?*b", "*\?\*b")
            Print GlobMatch("\", "\\")
            Print GlobMatch("", "\\")
            Print GlobMatch("🚆", "?")
            Print GlobMatch("🚆", "??")
            Dim text = "x"
            For index As Integer = 1 To 15
                text &= text
            Next index
            Dim pattern = "*\x"
            For index As Integer = 1 To 9
                pattern &= pattern
            Next index
            Try
                Print GlobMatch(text, pattern)
            Catch failure
                Print failure.Message
            End Try
            """, """
            True
            False
            True
            True
            False
            True
            True
            False
            False
            True
            Glob input and pattern exceed the combined evaluation limit.
            """);
    }

    private static void CheckProgram(string program, string expected)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-patterns-");
        try
        {
            string source = Path.Combine(directory.FullName, "patterns.bas");
            string artifact = Path.ChangeExtension(source, ".blc");
            File.WriteAllText(source, program);
            BasicEngine.CompileFile(source, artifact);
            foreach (string path in new[] { source, artifact })
            {
                using var output = new StringWriter();
                BasicEngine.RunFile(path, output);
                string actual = output.ToString().ReplaceLineEndings("\n");
                if (actual != expected.ReplaceLineEndings("\n") + "\n")
                    throw new InvalidOperationException($"Expected:\n{expected}\nReceived:\n{actual}");
            }
        }
        finally { directory.Delete(recursive: true); }
    }
}
