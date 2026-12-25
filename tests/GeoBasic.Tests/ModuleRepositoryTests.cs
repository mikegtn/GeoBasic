using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GeoBasic.Core;

/// <summary>Runs repository operations against an HTTP server on this computer and a temporary module store.</summary>
internal static class ModuleRepositoryTests
{
    private const string StoreVariable = "GEOBASIC_MODULE_STORE";
    private const string RepositoryVariable = "GEOBASIC_MODULE_REPOSITORY";
    private const string KeyVariable = "GEOBASIC_MODULE_REPOSITORY_KEY";
    private static readonly string Language = typeof(ModuleRepository).Assembly.GetName().Version!.ToString(3);

    public static void Run()
    {
        NamePatterns();
        Addresses();
        WithRepository(Searching);
        WithRepository(Installation);
        WithRepository(Dependencies);
        WithRepository(FailedChecks);
        WithRepository(Signatures);
        WithRepository(CompileFailures);
        WithRepository(Updates);
        WithRepository(Dependents);
        WithRepository(FilesAndRemoval);
        WithRepository(InvalidCatalogues);
    }

    private static void NamePatterns()
    {
        string[] names = ["Fares", "RailFares", "Railway", "Rail"];
        Check(Matching("rail").SequenceEqual(["Rail", "RailFares", "Railway"]), "Text matches an exact name first.");
        Check(Matching("FARES").SequenceEqual(["Fares", "RailFares"]), "Text matches part of a name in either case.");
        Check(Matching("Rail*").SequenceEqual(["Rail", "RailFares", "Railway"]), "* matches zero or more characters.");
        Check(Matching("Rail???").SequenceEqual(["Railway"]), "? matches one character.");
        Check(Matching("*fares").SequenceEqual(["Fares", "RailFares"]), "A wildcard matches the whole name.");
        Check(Matching("*").Length == 4, "* lists every name.");
        foreach (var invalid in new[] { "", "  ", "a-b", "../x", new string('a', 129) })
            RejectArgument(() => ModuleNamePattern.Parse(invalid));

        string[] Matching(string pattern) => ModuleNamePattern.Parse(pattern).Select(names, name => name).ToArray();
    }

    private static void Addresses()
    {
        string? previous = Environment.GetEnvironmentVariable(RepositoryVariable);
        try
        {
            Environment.SetEnvironmentVariable(RepositoryVariable, null);
            Check(ModuleRepository.Address.AbsoluteUri == "https://modules.geoshade.uk/", "The default repository uses HTTPS.");
            Environment.SetEnvironmentVariable(RepositoryVariable, "https://example.org/modules");
            Check(ModuleRepository.Address.AbsoluteUri == "https://example.org/modules/", "An address can include a folder.");
            foreach (var invalid in new[] { "http://example.org/", "modules", "file:///tmp", "https://user@example.org/", "https://example.org/?a" })
            {
                Environment.SetEnvironmentVariable(RepositoryVariable, invalid);
                Reject(() => _ = ModuleRepository.Address, "must be an HTTPS address");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(RepositoryVariable, previous);
        }
    }

    private static void Searching(Repository repository)
    {
        repository.Publish("Railway", "1.0.0", Value("Railway", "1"), description: "First\u001b[2J line\nsecond");
        repository.Publish("Canals", "2.10.0", Value("Canals", "1"));
        Check(ModuleRepository.Search("*").Select(module => module.Name).SequenceEqual(["Canals", "Railway"]), "Lists modules by name.");
        var railway = ModuleRepository.Search("rail").Single();
        Check(railway is { Version: "1.0.0", Description: "First [2J line second" }, "Removes terminal control characters.");
        Check(ModuleRepository.Search("Boats").Count == 0, "A search can have no results.");
        int requests = repository.Requests.Count;
        RejectArgument(() => ModuleRepository.Search("a/b"));
        Check(repository.Requests.Count == requests, "An invalid search is not sent.");
    }

    private static void Installation(Repository repository)
    {
        repository.Publish("Railway", "1.0.0", Value("Railway", "12"));
        var installed = Install("RAILWAY");
        Check(installed is { Name: "Railway", Version: "1.0.0", Changed: true } &&
            installed.Path == Path.Combine(repository.Store, "Railway.blc"), "Installs under the published name.");
        ExpectValue(repository, "Railway", "12");
        Check(ModuleStore.Query().Single(module => module.Name == "Railway") is { Error: null, Version: "1.0.0" },
            "Queries report the installed version.");
        Check(File.Exists(Path.Combine(repository.Store, "sources", "railway", "1.0.0", "Railway.bas")), "Retains the source.");
        Reject(() => Install("railway"), "1.0.0 is already installed", "geobasic update-module Railway");
        Reject(() => Install("Missing"), "no module named 'Missing'", "geobasic search-module");
        Reject(() => Install("Math"), "part of GeoBasic");
        Reject(() => Install("Rail*"), "not a module name");
    }

    private static void Dependencies(Repository repository)
    {
        repository.Publish("Base", "1.0.0", Value("Base", "1"));
        repository.Publish("Middle", "1.0.0", Value("Middle", "Base.Value() + 1", "Base"), dependencies: [("Base", "1.0.0")]);
        repository.Publish("Top", "1.0.0", Value("Top", "Middle.Value() + Base.Value()", "Middle", "Base"),
            dependencies: [("Middle", "1.0.0"), ("Base", "1.0.0")]);
        Reject(() => Install("Top"), "needs modules that are not installed: Base, Middle.",
            "  geobasic install-module Base\n  geobasic install-module Middle\n  geobasic install-module Top");
        Check(!repository.Requests.Any(path => path.EndsWith("Top.bas")), "Dependencies are checked before the download.");
        Install("Base");
        Reject(() => Install("Top"), "needs a module that is not installed: Middle.");
        Install("Middle");
        Install("Top");
        ExpectValue(repository, "Top", "3");
    }

    private static void FailedChecks(Repository repository)
    {
        repository.Publish("Railway", "1.0.0", Value("Railway", "1"));
        repository.Replace("Railway", "1.0.0", Value("Railway", "2"));
        Reject(() => Install("Railway"), "does not match its SHA-256 checksum");
        CheckAbsent(repository, "Railway");

        repository.Publish("Railway", "1.0.0", Value("Canals", "1"));
        Reject(() => Install("Railway"), "Expected a module named 'Railway'");
        CheckAbsent(repository, "Railway");

        repository.Remove("Railway", "1.0.0");
        Reject(() => Install("Railway"), "HTTP 404", "try again");
        CheckAbsent(repository, "Railway");
    }

    private static void Signatures(Repository repository)
    {
        const string Failure = "does not have a valid signature from its publisher";
        repository.Publish("Railway", "1.0.0", Value("Railway", "1"));
        repository.Publish("Canals", "1.0.0", Value("Canals", "1"));
        string genuine = repository.Signature("Railway"), other = repository.Signature("Canals");

        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string[] invalid = ["", "not a signature", Convert.ToBase64String(new byte[64]), other, genuine[..^4], genuine + "AAAA",
            Sign(stranger, "Railway", "1.0.0", Value("Railway", "1"))];
        foreach (string signature in invalid)
        {
            repository.Publish("Railway", "1.0.0", Value("Railway", "1"), signature: signature);
            Reject(() => Install("Railway"), Failure, "Do not install");
        }
        // Someone who can change the whole website still cannot offer a different source or version.
        repository.Publish("Railway", "1.0.0", Value("Railway", "2"), signature: genuine);
        Reject(() => Install("Railway"), Failure);
        repository.Publish("Railway", "1.0.1", Value("Railway", "1"), signature: genuine);
        Reject(() => Install("Railway"), Failure);
        Check(!repository.Requests.Any(path => path.EndsWith("Railway.bas")), "The signature is checked before the download.");
        CheckAbsent(repository, "Railway");

        repository.Publish("Railway", "1.0.0", Value("Railway", "1"));
        Install("Railway");
        repository.Publish("Railway", "1.1.0", Value("Railway", "2"), signature: genuine);
        Reject(() => Update("Railway"), Failure);
        ExpectValue(repository, "Railway", "1");

        // Without another key, a mirror needs signatures from the official publisher.
        Environment.SetEnvironmentVariable(KeyVariable, null);
        Reject(() => Install("Canals"), ModuleSignature.OfficialKeys.Count == 0 ? "has no publisher's key" : Failure);
        foreach (string key in new[] { "text", Convert.ToBase64String(new byte[91]) })
        {
            Environment.SetEnvironmentVariable(KeyVariable, key);
            Reject(() => Install("Canals"), "must be a public key");
        }
        Check(ModuleSignature.OfficialKeys.All(ModuleSignature.IsKey), "Every built-in key can be read.");
    }

    private static string Sign(ECDsa key, string name, string version, string source) =>
        Convert.ToBase64String(key.SignData(
            Encoding.UTF8.GetBytes($"GeoBasic module 1\n{name}\n{version}\n{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source)))}\n"),
            HashAlgorithmName.SHA256));

    private static void CompileFailures(Repository repository)
    {
        repository.Publish("Future", "1.0.0", Value("Future", "NewRoutine()"), language: "99.1.0");
        Reject(() => Install("Future"), $"Future 1.0.0 does not compile with GeoBasic {Language}", "Future.bas:3:", "NewRoutine",
            "checked with GeoBasic 99.1.0", "releases", "geobasic install-module Future");
        CheckAbsent(repository, "Future");

        repository.Publish("Broken", "1.0.0", Value("Broken", "NewRoutine()"));
        Reject(() => Install("Broken"), "the module itself needs a fix", "issues");

        repository.Publish("Base", "1.0.0", Value("Base", "1"));
        Install("Base");
        repository.Publish("Base", "1.1.0", ValueAndExtra("Base", "1"));
        repository.Publish("User", "1.0.0", Value("User", "Base.Extra()", "Base"), dependencies: [("Base", "1.1.0")]);
        Reject(() => Install("User"), "checked with Base 1.1.0, and you have 1.0.0",
            "  geobasic update-module Base\n  geobasic install-module User");
        Update("Base");
        Install("User");
        ExpectValue(repository, "User", "5");
        ModuleStore.Remove("User");
        ModuleStore.Remove("Base");

        ModuleStore.Install(repository.Compile("Base", Value("Base", "1")));
        Reject(() => Install("User"), "your Base was installed from a file",
            "  geobasic remove-module Base\n  geobasic install-module Base\n  geobasic install-module User");
    }

    private static void Updates(Repository repository)
    {
        repository.Publish("Railway", "1.9.0", Value("Railway", "1"));
        Reject(() => Update("Railway"), "is not installed", "geobasic install-module Railway");
        Check(ModuleRepository.FindUpdates() is { Checked: 0, Updates.Count: 0 } && repository.Requests.Count == 0,
            "An empty store needs no request.");
        Install("Railway");
        Check(ModuleRepository.FindUpdates() is { Checked: 1, Updates.Count: 0 }, "The latest version has no update.");
        Check(Update("Railway") is { Version: "1.9.0", Changed: false }, "The latest version is not replaced.");

        repository.Publish("Railway", "1.10.0", Value("Railway", "2"));
        Check(ModuleRepository.FindUpdates().Updates.Single() == new ModuleUpdate("Railway", "1.9.0", "1.10.0"), "Compares versions as numbers.");
        Check(Update("railway") is { Version: "1.10.0", Changed: true }, "Installs a newer version.");
        ExpectValue(repository, "Railway", "2");
        Check(!Directory.Exists(Path.Combine(repository.Store, "sources", "railway", "1.9.0")), "Removes the earlier source.");

        repository.Publish("Railway", "1.8.0", Value("Railway", "3"));
        Check(ModuleRepository.FindUpdates().Updates.Count == 0 && !Update("Railway").Changed, "Never installs an earlier version.");

        // A version that cannot be installed leaves the working one in place.
        repository.Publish("Railway", "2.0.0", Value("Railway", "NewRoutine()"), language: "99.0.0");
        Reject(() => Update("Railway"), "does not compile", "geobasic update-module Railway");
        ExpectValue(repository, "Railway", "2");
        repository.Publish("Railway", "2.0.0", Value("Railway", "5"));
        repository.Replace("Railway", "2.0.0", Value("Railway", "6"));
        Reject(() => Update("Railway"), "SHA-256");
        ExpectValue(repository, "Railway", "2");
        Check(ModuleStore.Query().Single(module => module.Name == "Railway").Version == "1.10.0", "Keeps the installed version's record.");

        repository.Withdraw("Railway");
        Check(ModuleRepository.FindUpdates().NotInRepository.SequenceEqual(["Railway"]), "Reports a withdrawn module.");
        Reject(() => Update("Railway"), "no longer in the repository", "1.10.0 stays installed");
    }

    private static void Dependents(Repository repository)
    {
        repository.Publish("Base", "1.0.0", ValueAndExtra("Base", "1"));
        repository.Publish("User", "1.0.0", Value("User", "Base.Extra()", "Base"), dependencies: [("Base", "1.0.0")]);
        Install("Base");
        Install("User");
        repository.Publish("Base", "2.0.0", Value("Base", "1"));
        repository.Publish("User", "2.0.0", Value("User", "Base.Value()", "Base"), dependencies: [("Base", "2.0.0")]);
        Reject(() => Update("Base"), "User would stop working",
            "  geobasic remove-module User\n  geobasic update-module Base\n  geobasic install-module User");
        ExpectValue(repository, "User", "5");
        ModuleStore.Remove("User");
        Update("Base");
        Install("User");
        ExpectValue(repository, "User", "1");
    }

    private static void FilesAndRemoval(Repository repository)
    {
        repository.Publish("Railway", "1.0.0", Value("Railway", "1"));
        string file = repository.Compile("Railway", Value("Railway", "7"));
        ModuleStore.Install(file);
        Check(ModuleRepository.FindUpdates() is { Checked: 0 } check && check.InstalledFromFile.SequenceEqual(["Railway"]),
            "Reports modules without a known version.");
        Reject(() => Install("Railway"), "installed from a file", "geobasic remove-module Railway");
        Reject(() => Update("Railway"), "installed from a file");
        ModuleStore.Remove("Railway");

        Install("Railway");
        ModuleStore.Update(file);
        Check(ModuleStore.Origin("Railway") is null, "A file replaces the repository version.");
        ModuleStore.Remove("Railway");

        Install("Railway");
        File.Copy(file, Path.Combine(repository.Store, "Railway.blc"), overwrite: true);
        Check(ModuleStore.Origin("Railway") is null, "Detects a file that was replaced without the module commands.");
        ModuleStore.Remove("railway");
        CheckAbsent(repository, "Railway");
    }

    private static void InvalidCatalogues(Repository repository)
    {
        repository.Catalogue = "{\"format\":2,\"modules\":\"different\"}";
        Reject(() => ModuleRepository.Search("*"), "needs a newer version of GeoBasic", "releases");
        const string Entry = """{"name":"Railway","version":"1.0.0","description":"","geoBasic":"0.46.0","source":"Railway.bas","size":1,"sha256":"DIGEST","signature":"","dependencies":[]}""";
        string valid = Entry.Replace("DIGEST", new string('0', 64));
        repository.Catalogue = Wrap(valid);
        Check(ModuleRepository.Search("*").Count == 1, "The unmodified entry is valid.");
        foreach (var invalid in new[]
        {
            "not JSON", "[]", "{}", Wrap("null"), Wrap(Entry), Wrap(valid + "," + valid.Replace("Railway\"", "RAILWAY\"")),
            Wrap(valid.Replace("\"Railway\"", "\"../Railway\"")), Wrap(valid.Replace("\"Railway\"", "\"Math\"")),
            Wrap(valid.Replace("1.0.0", "1.0")), Wrap(valid.Replace("1.0.0", "../..")), Wrap(valid.Replace("0.46.0", "new")),
            Wrap(valid.Replace("Railway.bas", "https://example.org/Railway.bas")), Wrap(valid.Replace("Railway.bas", "//example.org/a")),
            Wrap(valid.Replace("\"size\":1", "\"size\":99999999")), Wrap(valid.Replace("\"description\":\"\",", "")),
            Wrap(valid.Replace("\"signature\":\"\",", "")),
            Wrap(valid.Replace("[]", "[null]")), Wrap(valid.Replace("[]", "[{\"name\":\"a b\",\"version\":\"1.0.0\"}]"))
        })
        {
            repository.Catalogue = invalid;
            Reject(() => ModuleRepository.Search("*"), "catalogue that GeoBasic cannot read");
        }

        repository.Dispose();
        Reject(() => ModuleRepository.Search("*"), "Cannot read " + repository.Address, "Check your internet connection");

        static string Wrap(string entries) => $$"""{"format":1,"modules":[{{entries}}]}""";
    }

    private static ModuleInstallation Install(string name) => ModuleRepository.Install(name, BasicEngine.CompileFile);
    private static ModuleInstallation Update(string name) => ModuleRepository.Update(name, BasicEngine.CompileFile);

    private static string Value(string module, string value, params string[] imports) => Source(module, value, null, imports);
    private static string ValueAndExtra(string module, string value) => Source(module, value, "Extra", []);

    private static string Source(string module, string value, string? extra, string[] imports) =>
        $"Module {module}\nFunction Value() As Integer\nReturn {value}\nEnd Function\n".Replace("\nFunction",
            string.Concat(imports.Select(name => $"\nImport {name}")) + "\nFunction") +
        (extra is null ? "" : $"Function {extra}() As Integer\nReturn 5\nEnd Function\n") + "End Module\n";

    private static void ExpectValue(Repository repository, string module, string expected)
    {
        string program = Path.Combine(repository.Workspace, "program.bas");
        File.WriteAllText(program, $"Import {module}\nPrint {module}.Value()");
        using var output = new StringWriter();
        BasicEngine.RunFile(program, output);
        Check(output.ToString().TrimEnd() == expected, $"Expected {module} to return {expected}, received '{output}'.");
    }

    private static void CheckAbsent(Repository repository, string name) =>
        Check(!File.Exists(Path.Combine(repository.Store, name + ".blc")) &&
            !Directory.Exists(Path.Combine(repository.Store, "sources", name.ToLowerInvariant())) &&
            !Directory.EnumerateFiles(repository.Store, ".geobasic-*.tmp").Any(), $"{name} leaves no files in the store.");

    private static void Reject(Action operation, params string[] fragments)
    {
        try
        {
            operation();
        }
        catch (ModuleRepositoryException error)
        {
            foreach (var fragment in fragments)
                Check(error.Message.Contains(fragment, StringComparison.OrdinalIgnoreCase),
                    $"Expected error containing '{fragment}', received '{error.Message}'.");
            return;
        }
        throw new InvalidOperationException($"Expected error containing '{fragments[0]}'.");
    }

    private static void RejectArgument(Action operation)
    {
        try
        {
            operation();
        }
        catch (ArgumentException)
        {
            return;
        }
        throw new InvalidOperationException("Expected an invalid search to be rejected.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static void WithRepository(Action<Repository> test)
    {
        string? store = Environment.GetEnvironmentVariable(StoreVariable);
        string? address = Environment.GetEnvironmentVariable(RepositoryVariable);
        string? key = Environment.GetEnvironmentVariable(KeyVariable);
        using var repository = new Repository();
        try
        {
            Environment.SetEnvironmentVariable(StoreVariable, repository.Store);
            Environment.SetEnvironmentVariable(RepositoryVariable, repository.Address);
            Environment.SetEnvironmentVariable(KeyVariable, repository.PublicKey);
            test(repository);
        }
        finally
        {
            Environment.SetEnvironmentVariable(StoreVariable, store);
            Environment.SetEnvironmentVariable(RepositoryVariable, address);
            Environment.SetEnvironmentVariable(KeyVariable, key);
            Directory.Delete(repository.Root, recursive: true);
        }
    }

    private sealed class Repository : IDisposable
    {
        private readonly HttpListener listener = new();
        private readonly ConcurrentDictionary<string, byte[]> files = new();
        private readonly SortedDictionary<string, object> entries = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> signatures = [];
        private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        public Repository()
        {
            Root = Directory.CreateTempSubdirectory("geobasic-repository-").FullName;
            Store = Directory.CreateDirectory(Path.Combine(Root, "store")).FullName;
            Workspace = Directory.CreateDirectory(Path.Combine(Root, "workspace")).FullName;
            using (var probe = new TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                // Windows lets an ordinary user listen on localhost, but not on a numeric address.
                Address = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}/";
            }
            listener.Prefixes.Add(Address);
            listener.Start();
            Task.Run(Serve);
        }

        public string Root { get; }
        public string Store { get; }
        public string Workspace { get; }
        public string Address { get; }
        public string PublicKey => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        public ConcurrentQueue<string> Requests { get; } = new();
        public string Catalogue { set => files["/modules.json"] = Encoding.UTF8.GetBytes(value); }

        public void Publish(string name, string version, string source, string description = "A test module.",
            string? language = null, string? signature = null, params (string Name, string Version)[] dependencies)
        {
            byte[] content = Encoding.UTF8.GetBytes(source);
            string path = $"{name}/{version}/{name}.bas";
            files["/" + path] = content;
            signatures[name] = signature ?? Sign(key, name, version, source);
            entries[name] = new
            {
                name, version, description, geoBasic = language ?? Language, source = path, size = content.Length,
                sha256 = Convert.ToHexStringLower(SHA256.HashData(content)), signature = signatures[name],
                dependencies = dependencies.Select(item => new { name = item.Name, version = item.Version })
            };
            WriteCatalogue();
        }

        public string Signature(string name) => signatures[name];

        public void Replace(string name, string version, string source) =>
            files[$"/{name}/{version}/{name}.bas"] = Encoding.UTF8.GetBytes(source);

        public void Remove(string name, string version) => files.TryRemove($"/{name}/{version}/{name}.bas", out _);

        public void Withdraw(string name)
        {
            entries.Remove(name);
            WriteCatalogue();
        }

        public string Compile(string name, string source)
        {
            string path = Path.Combine(Workspace, name + ".bas");
            File.WriteAllText(path, source);
            string compiled = Path.Combine(Directory.CreateDirectory(Path.Combine(Root, "compiled")).FullName, name + ".blc");
            BasicEngine.CompileFile(path, compiled);
            File.Delete(path);
            return compiled;
        }

        public void Dispose()
        {
            listener.Close();
            key.Dispose();
        }

        private void WriteCatalogue() => Catalogue = JsonSerializer.Serialize(new { format = 1, modules = entries.Values });

        private async Task Serve()
        {
            while (true)
            {
                HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync();
                }
                catch (Exception error) when (error is HttpListenerException or ObjectDisposedException)
                {
                    return;
                }
                string path = context.Request.Url!.AbsolutePath;
                Requests.Enqueue(path);
                if (files.TryGetValue(path, out var content))
                    context.Response.OutputStream.Write(content);
                else
                    context.Response.StatusCode = 404;
                context.Response.Close();
            }
        }
    }
}
