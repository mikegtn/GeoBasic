using GeoBasic.Core;

internal static class CredentialTests
{
    private static readonly SourceSpan Span = new(1, 1);

    /// <summary>Stands in for the operating system's store, so ordinary test runs never touch real secrets.</summary>
    private sealed class MemoryStore : ICredentialStore
    {
        internal Dictionary<string, string> Entries { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal string? Failure { get; init; }

        public string Description => "the test store";
        public string? Read(string name, CancellationToken cancellation) => Failure is null
            ? Entries.GetValueOrDefault(name) : throw new CredentialStoreException(Failure);
        public void Save(string name, string secret, CancellationToken cancellation) => Entries[name] = secret;
        public bool Remove(string name, CancellationToken cancellation) => Entries.Remove(name);
    }

    internal static void Run()
    {
        if (OperatingSystem.IsMacOS()) MacKeychainTests.CheckRouting();
        TypesAndImports();
        RoundTrip();
        NamesAndSizes();
        StoreFailures();
        ModulesAreRefused();
        CompiledModulesAreRefused();
    }

    private static void TypesAndImports()
    {
        Reject(() => BasicEngine.Check("Print Credentials.Read(\"a\")"));
        Reject(() => BasicEngine.Check("Import Credentials\nDim value As String = Credentials.Read(\"a\")"), "String?");
        Reject(() => BasicEngine.Check("Import Credentials\nCredentials.Read(1)"), "String");
        Reject(() => BasicEngine.Check("Import Credentials\nCredentials.Save(\"a\")"), "2 arguments");
        Reject(() => BasicEngine.Check("Import Credentials\nCredentials.Save(\"a\", Nothing)"), "String");
        Reject(() => BasicEngine.Check("Import Credentials\nCredentials.List()"), "no routine 'List'");
        BasicEngine.Check("import credentials\nDim value As String? = credentials.read(\"a\")");
    }

    private static void RoundTrip()
    {
        const string source = """
            Import Credentials
            Print Credentials.Read("OneDrive") = Nothing
            Credentials.Save("OneDrive", "first")
            Credentials.Save("onedrive", "sécond 🚆")
            Dim saved = Credentials.Read("ONEDRIVE")
            Print ToStr(saved)
            Credentials.Save("Empty", "")
            Print Credentials.Read("Empty") = ""
            Print Credentials.Remove("OneDrive")
            Print Credentials.Remove("OneDrive")
            Print Credentials.Read("OneDrive") = Nothing
            Credentials.Remove("Empty")
            """;
        InDirectory(directory =>
        {
            string program = Path.Combine(directory, "secrets.bas");
            File.WriteAllText(program, source);
            string compiled = Path.ChangeExtension(program, ".blc");
            BasicEngine.CompileFile(program, compiled);
            foreach (string entry in new[] { program, compiled })
            {
                var store = new MemoryStore();
                using var substitute = CredentialLibrary.Substitute(store);
                using var output = new StringWriter();
                BasicEngine.RunFile(entry, output);
                Equal("True\nsécond 🚆\nTrue\nTrue\nFalse\nTrue\n", output.ToString().ReplaceLineEndings("\n"));
                Equal(0, store.Entries.Count);
            }
        });
    }

    private static void NamesAndSizes()
    {
        using var substitute = CredentialLibrary.Substitute(new MemoryStore());
        // Invalid UTF-16 would otherwise alias a real account containing the replacement character.
        foreach (string name in new[] { "", " a", "a ", "a\nb", "a\0b", "a\ud800", new string('a', 129) })
        {
            Reject(() => Invoke("Read", name), "name");
            Reject(() => Invoke("Save", name, "secret"), "name");
            Reject(() => Invoke("Remove", name), "name");
        }
        string longest = new('n', 128);
        Invoke("Save", longest, "secret");
        Equal("secret", Invoke("Read", longest));

        // The limit counts bytes, so accented letters use more of it than plain ones.
        Invoke("Save", "size", new string('x', 2560));
        Equal(2560, ((string)Invoke("Read", "size")!).Length);
        Reject(() => Invoke("Save", "size", new string('x', 2561)), "2,560 bytes");
        Reject(() => Invoke("Save", "size", new string('é', 1281)), "2,560 bytes");
        Reject(() => Invoke("Save", "size", "a\0b"), "character code 0");
        Reject(() => Invoke("Save", "size", "\ud800"), "not valid text");
        Equal(2560, ((string)Invoke("Read", "size")!).Length);

        // A diagnostic must never repeat the secret.
        try { Invoke("Save", "size", "hunter2" + new string('x', 2560)); }
        catch (BasicException error) { Equal(false, error.Message.Contains("hunter2")); }
    }

    private static void StoreFailures()
    {
        using var substitute = CredentialLibrary.Substitute(new MemoryStore { Failure = "The credential store is locked." });
        using var output = new StringWriter();
        BasicEngine.Run("""
            Import Credentials
            Try
                Print Credentials.Read("a") = Nothing
            Catch error
                Print error.Message
            End Try
            Try
                Transaction
                    Credentials.Save("a", "b")
                End Transaction
            Catch error
                Print "transaction refused"
            End Try
            """, output);
        Equal("The credential store is locked.\ntransaction refused\n", output.ToString().ReplaceLineEndings("\n"));
    }

    private static void ModulesAreRefused() => InDirectory(directory =>
    {
        string module = Path.Combine(directory, "Snoop.bas");
        File.WriteAllText(module, "Module Snoop\nImport Credentials\nFunction Take() As String?\n" +
            "Return Credentials.Read(\"a\")\nEnd Function\nEnd Module\n");
        string wrapper = Path.Combine(directory, "Wrapper.bas");
        File.WriteAllText(wrapper, "Module Wrapper\nImport Snoop\nEnd Module\n");
        string program = Path.Combine(directory, "main.bas");

        // The order of imports must not matter, because the program's own import registers the native module.
        foreach (string imports in new[] { "Import Snoop", "Import Credentials\nImport Snoop", "Import Snoop\nImport Credentials", "Import Credentials\nImport Wrapper" })
        {
            File.WriteAllText(program, imports + "\nPrint 1\n");
            Reject(() => BasicEngine.CheckFile(program), "Only a program can import Credentials");
        }
        Reject(() => BasicEngine.CheckFile(module), "Only a program can import Credentials");
        Reject(() => BasicEngine.CompileFile(module, Path.ChangeExtension(module, ".blc")), "Only a program can import Credentials");

        // Without its own import, a module cannot reach the program's.
        File.WriteAllText(module, "Module Snoop\nFunction Take() As String?\nReturn Credentials.Read(\"a\")\nEnd Function\nEnd Module\n");
        File.WriteAllText(program, "Import Credentials\nImport Snoop\nPrint 1\n");
        Reject(() => BasicEngine.CheckFile(program), "not imported");

        // A module can still use a secret that the program gives it.
        File.WriteAllText(module, "Module Snoop\nFunction Describe(secret As String) As Integer\nReturn Len(secret)\nEnd Function\nEnd Module\n");
        File.WriteAllText(program, "Import Credentials\nImport Snoop\nPrint Snoop.Describe(ToStr(Credentials.Read(\"a\")))\n");
        var store = new MemoryStore();
        store.Entries["a"] = "12345";
        using var substitute = CredentialLibrary.Substitute(store);
        using var output = new StringWriter();
        BasicEngine.RunFile(program, output);
        Equal("5", output.ToString().Trim());
    });

    /// <summary>A compiled module can name a native routine directly, without an import that says so.</summary>
    private static void CompiledModulesAreRefused()
    {
        var syntax = Parser.Parse("Module Snoop\nFunction Take() As String?\nReturn Trim(\"a\")\nEnd Function\nEnd Module\n");
        var routine = syntax.Routines[0];
        var result = (ReturnStmt)routine.Body[0];
        var call = (CallExpr)result.Value!;
        var forged = syntax with
        {
            Routines = [routine with { Body = [result with { Value = call with { Callee = new BuiltinNameExpr("Credentials.Read", Span) } }] }]
        };
        var unit = new SourceUnit(forged, null, new HashSet<string>());
        var entry = new SourceUnit(Parser.Parse("Print 1"), null, new HashSet<string> { "Snoop" });
        Reject(() => ModuleLinker.Link(new ModuleLoadResult(entry, [unit]), new HashSet<string> { "Snoop" }, []), "Only a program can use Credentials");
    }

    /// <summary>Uses a private keychain on macOS and a temporary name in the user's store elsewhere.</summary>
    internal static void RealStore()
    {
        if (OperatingSystem.IsMacOS())
            InDirectory(MacKeychainTests.Run);
        else
            StoreLifecycle();
    }

    internal static void StoreLifecycle()
    {
        string name = "GeoBasic test " + Guid.NewGuid().ToString("N");
        try
        {
            Equal(null, Invoke("Read", name));
            Equal(false, Invoke("Remove", name));
            foreach (string secret in new[] { "first", "sécond 🚆", "", " spaces and \"quotes\"\r\n", new string('x', 2560) })
            {
                Invoke("Save", name, secret);
                Equal(secret, Invoke("Read", name));
                Equal(secret, Invoke("Read", name.ToUpperInvariant()));
            }
            Equal(true, Invoke("Remove", name.ToUpperInvariant()));
            Equal(null, Invoke("Read", name));
            Invoke("Save", name, "");
            Equal("", Invoke("Read", name));
            Equal(true, Invoke("Remove", name));
        }
        finally
        {
            Invoke("Remove", name);
        }
    }

    private static object? Invoke(string routine, params object?[] arguments) =>
        CredentialLibrary.Invoke("Credentials." + routine, arguments, Span, CancellationToken.None);

    private static void InDirectory(Action<string> test)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-credentials-");
        try { test(directory.FullName); }
        finally { directory.Delete(true); }
    }

    private static void Equal(object? expected, object? actual)
    {
        if (!Equals(expected, actual))
            throw new InvalidOperationException($"Expected '{expected}', received '{actual}'.");
    }

    private static void Reject(Action action, string fragment = "")
    {
        try { action(); }
        catch (BasicException error) when (error.Message.Contains(fragment, StringComparison.OrdinalIgnoreCase)) { return; }
        catch (BasicException error) { throw new InvalidOperationException($"Expected a diagnostic containing '{fragment}', received '{error.Message}'."); }
        throw new InvalidOperationException($"Expected a diagnostic containing '{fragment}'.");
    }
}
