using GeoBasic.Core;

internal static class ModuleStoreTests
{
    public static void Run()
    {
        string? previous = Environment.GetEnvironmentVariable("GEOBASIC_MODULE_STORE");
        var root = Directory.CreateTempSubdirectory("geobasic-module-store-");
        try
        {
            string store = Path.Combine(root.FullName, "installed");
            Environment.SetEnvironmentVariable("GEOBASIC_MODULE_STORE", store);
            string sources = Directory.CreateDirectory(Path.Combine(root.FullName, "sources")).FullName;
            string workspace = Directory.CreateDirectory(Path.Combine(root.FullName, "program")).FullName;
            Check(ModuleStore.DirectoryPath == store, "The store override is respected.");
            MatchFileNames(root.FullName);
            Check(ModuleStore.Query().Count(item => item.Kind == "bundled") == 3 && Directory.Exists(store),
                "Query creates the store and lists bundled modules.");

            string source = Compile(sources, "CentralValue", "Integer", "12");
            string release = Path.Combine(sources, "release.blc");
            File.Copy(source, release);
            string main = Write(workspace, "main.bas", "Import centralvalue\nPrint CentralValue.Value()");
            Reject(() => BasicEngine.CheckFile(main), "cannot import");
            string installed = ModuleStore.Install(release);
            Check(installed == Path.Combine(store, "CentralValue.blc"), "Uses the declared name.");
            Check(File.ReadAllBytes(installed).SequenceEqual(File.ReadAllBytes(release)), "Preserves exact compiled bytes.");
            Check(ModuleStore.Query().Single(item => item.Kind == "installed") is
                { Name: "CentralValue", Error: null, Size: > 0, ModifiedUtc: not null }, "Queries module metadata.");
            ExpectOutput(main, "12");
            Reject(() => ModuleStore.Install(source), "already installed");

            string local = Write(workspace, "CentralValue.bas", """
                Module CentralValue
                    Function Value() As Integer
                        Return 44
                    End Function
                End Module
                """);
            ExpectOutput(main, "44");
            string localBytecode = Path.ChangeExtension(local, ".blc");
            BasicEngine.CompileFile(local, localBytecode);
            File.WriteAllText(local, File.ReadAllText(local).Replace("44", "55"));
            ExpectOutput(main, "44");
            File.Delete(localBytecode);
            ExpectOutput(main, "55");
            File.Delete(local);
            ExpectOutput(main, "12");
            string quoted = Write(workspace, "quoted.bas", "Import \"CentralValue.blc\"\nPrint CentralValue.Value()");
            Reject(() => BasicEngine.CheckFile(quoted), "CentralValue.blc");

            string dependent = Write(sources, "CentralConsumer.bas", """
                Module CentralConsumer
                    Import CentralValue
                    Function Answer() As Integer
                        Return CentralValue.Value() + 1
                    End Function
                End Module
                """);
            string dependentCode = Path.ChangeExtension(dependent, ".blc");
            BasicEngine.CompileFile(dependent, dependentCode);
            string dependentEntry = Write(workspace, "consumer.bas", "Import CentralConsumer\nPrint CentralConsumer.Answer()");

            // A fully linked program must continue working without central dependencies.
            string linked = Path.Combine(workspace, "linked.blc");
            BasicEngine.CompileFile(main, linked);
            ModuleStore.Remove("CENTRALVALUE");
            ExpectOutput(linked, "12");
            Reject(() => ModuleStore.Install(dependentCode), "cannot import");
            Check(!File.Exists(Path.Combine(store, "CentralConsumer.blc")), "Failed install does not publish.");
            ModuleStore.Install(source);
            ModuleStore.Install(dependentCode);
            ExpectOutput(dependentEntry, "13");
            Reject(() => ModuleStore.Remove("CentralValue"), "would make module");
            ExpectOutput(dependentEntry, "13");

            // An update changing a dependency's signature must not replace a valid existing file.
            byte[] before = File.ReadAllBytes(installed);
            string incompatible = Compile(sources, "CentralValue", "String", "\"incompatible\"");
            Reject(() => ModuleStore.Update(incompatible), "would make module");
            Check(File.ReadAllBytes(installed).SequenceEqual(before), "Incompatible update retains the old bytes.");
            ExpectOutput(dependentEntry, "13");
            string changed = Compile(sources, "CentralValue", "Integer", "30");
            Check(ModuleStore.Update(changed) == installed, "Updates the existing path.");
            ExpectOutput(main, "30");
            ExpectOutput(dependentEntry, "31");

            // Quoted dependencies remain tied to the actual importer directory at installation.
            string chosen = Write(sources, "QuotedConsumer.bas", """
                Module QuotedConsumer
                    Import "LocalOnly.bas"
                    Function Answer() As Integer
                        Return LocalOnly.Value()
                    End Function
                End Module
                """);
            Write(sources, "LocalOnly.bas", """
                Module LocalOnly
                    Function Value() As Integer
                        Return 99
                    End Function
                End Module
                """);
            string chosenCode = Path.ChangeExtension(chosen, ".blc");
            BasicEngine.CompileFile(chosen, chosenCode);
            Reject(() => ModuleStore.Install(chosenCode), "cannot");

            // Invalid data and compiled programs cannot replace an installed module.
            byte[] after = File.ReadAllBytes(installed);
            byte[] corrupt = File.ReadAllBytes(changed);
            corrupt[^1] ^= 1;
            string corruptSource = Path.Combine(sources, "corrupt.blc");
            File.WriteAllBytes(corruptSource, corrupt);
            Reject(() => ModuleStore.Update(corruptSource), "checksum");
            Reject(() => ModuleStore.Install(linked), "named module");
            Check(File.ReadAllBytes(installed).SequenceEqual(after), "Corrupt update retains the previous file.");
            Reject(() => ModuleStore.Remove("../CentralValue"), "identifier");
            Reject(() => ModuleStore.Remove("Math"), "bundled");
            string builtin = Compile(sources, "Map", "Integer", "1");
            Reject(() => ModuleStore.Install(builtin), "bundled");

            // Query reports invalid entries, which can still be removed to repair the store.
            string damaged = Path.Combine(store, "Damaged.blc");
            File.WriteAllBytes(damaged, corrupt);
            Check(ModuleStore.Query().Single(item => item.Name == "Damaged").Error is not null,
                "Queries report corrupt modules.");
            ModuleStore.Remove("damaged");
            Check(!File.Exists(damaged), "A corrupt module can be removed.");
            ModuleStore.Remove("CENTRALCONSUMER");
            ModuleStore.Remove("centralvalue");
            Check(ModuleStore.Query().All(item => item.Kind != "installed"), "Removal clears both modules.");
            ExpectOutput(linked, "12");
            Reject(() => BasicEngine.CheckFile(main), "cannot import");
            Reject(() => ModuleStore.Update(changed), "not installed");

            // Two installers racing for one name cannot overwrite one another.
            int successes = 0;
            var installers = Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
            {
                try
                {
                    ModuleStore.Install(changed);
                    Interlocked.Increment(ref successes);
                }
                catch (BasicException error) when (error.Message.Contains("already installed", StringComparison.OrdinalIgnoreCase))
                {
                }
            })).ToArray();
            Task.WaitAll(installers);
            Check(successes == 1, "Only one concurrent install succeeds.");
            ExpectOutput(main, "30");

            // Readers may observe either complete version during a replacement, but must never
            // fail verification or observe a partially published module.
            string next = Compile(sources, "CentralValue", "Integer", "40");
            string previousCode = Path.Combine(sources, "previous.blc");
            File.Copy(installed, previousCode);
            using var start = new Barrier(2);
            var writer = Task.Run(() =>
            {
                start.SignalAndWait();
                for (int index = 0; index < 16; index++)
                    ModuleStore.Update(index % 2 == 0 ? next : previousCode);
            });
            var reader = Task.Run(() =>
            {
                start.SignalAndWait();
                for (int index = 0; index < 32; index++)
                {
                    using var output = new StringWriter();
                    BasicEngine.RunFile(main, output);
                    Check(output.ToString().TrimEnd() is "30" or "40", "Read a complete installed version.");
                }
            });
            Task.WaitAll(writer, reader);
            Check(!Directory.EnumerateFiles(store, ".geobasic-*.tmp").Any(), "No staged files remain.");
            PackagedPrecedence(sources, workspace);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GEOBASIC_MODULE_STORE", previous);
            root.Delete(recursive: true);
        }
    }

    private static void MatchFileNames(string root)
    {
        string directory = Directory.CreateDirectory(Path.Combine(root, "lookup")).FullName;
        string matching = Path.Combine(directory, "mixedCase.BLC");
        File.WriteAllText(matching, "fixture");
        File.WriteAllText(Path.Combine(directory, "mixedCase.bas"), "fixture");
        File.WriteAllText(Path.Combine(directory, "mixedCase.blc.backup"), "fixture");
        Directory.CreateDirectory(Path.Combine(directory, "directoryOnly.blc"));
        Check(ModuleStore.FindMatches(directory, "MIXEDCASE.blc", null).SequenceEqual([matching]),
            "Module lookup matches the complete file name with ordinal case-insensitive comparison.");
        Check(ModuleStore.FindMatches(directory, "directoryOnly.blc", null).Length == 0,
            "Module lookup excludes directories.");
        Check(ModuleStore.FindMatches(Path.Combine(directory, "missing"), "MIXEDCASE.blc", null).Length == 0,
            "A missing search directory yields no matches.");

        string second = Path.Combine(directory, "MIXEDCASE.blc");
        if (!File.Exists(second))
        {
            File.WriteAllText(second, "fixture");
            Check(ModuleStore.FindMatches(directory, "mixedcase.blc", null).Length == 2,
                "A case-sensitive filesystem still reports ambiguous module names.");
        }
    }

    private static void PackagedPrecedence(string sources, string workspace)
    {
        string name = "PackageFixture_" + Guid.NewGuid().ToString("N");
        string packageDirectory = Path.Combine(AppContext.BaseDirectory, "modules");
        bool createdDirectory = !Directory.Exists(packageDirectory);
        Directory.CreateDirectory(packageDirectory);
        string packaged = Path.Combine(packageDirectory, name + ".blc");
        try
        {
            File.Copy(Compile(sources, name, "Integer", "7"), packaged);
            string main = Write(workspace, "packaged.bas", $"Import {name}\nPrint {name}.Value()");
            ExpectOutput(main, "7");
            Check(ModuleStore.Query().Single(item => item.Name == name).Kind == "packaged",
                "Queries packaged modules.");
            string consumer = Write(sources, "PackageConsumer.bas", $"""
                Module PackageConsumer
                    Import {name}
                    Function Answer() As Integer
                        Return {name}.Value() + 1
                    End Function
                End Module
                """);
            string consumerCode = Path.ChangeExtension(consumer, ".blc");
            BasicEngine.CompileFile(consumer, consumerCode);
            ModuleStore.Install(consumerCode);
            string overrideCode = Compile(sources, name, "String", "\"incompatible\"");
            Reject(() => ModuleStore.Install(overrideCode), "would make module");
            ExpectOutput(main, "7");
            overrideCode = Compile(sources, name, "Integer", "14");
            ModuleStore.Install(overrideCode);
            ExpectOutput(main, "14");
            Check(ModuleStore.Query().Count(item => item.Name == name && item.Error is null) == 2,
                "Queries list installed and packaged versions.");
            ModuleStore.Remove(name);
            ExpectOutput(main, "7");
            ModuleStore.Remove("PackageConsumer");
        }
        finally
        {
            File.Delete(packaged);
            if (createdDirectory && !Directory.EnumerateFileSystemEntries(packageDirectory).Any())
                Directory.Delete(packageDirectory);
        }
    }

    private static string Compile(string directory, string name, string resultType, string value)
    {
        string source = Write(directory, name + ".bas", $"""
            Module {name}
                Function Value() As {resultType}
                    Return {value}
                End Function
            End Module
            """);
        string code = Path.ChangeExtension(source, ".blc");
        BasicEngine.CompileFile(source, code);
        return code;
    }

    private static string Write(string directory, string name, string contents)
    {
        string path = Path.Combine(directory, name);
        File.WriteAllText(path, contents);
        return path;
    }

    private static void ExpectOutput(string path, string expected)
    {
        using var output = new StringWriter();
        BasicEngine.RunFile(path, output);
        Check(output.ToString().TrimEnd() == expected, $"Expected '{expected}', received '{output}'.");
    }

    private static void Reject(Action operation, string expectedMessage)
    {
        try
        {
            operation();
        }
        catch (BasicException error)
        {
            Check(error.Message.Contains(expectedMessage, StringComparison.OrdinalIgnoreCase),
                $"Expected error containing '{expectedMessage}', received '{error.Message}'.");
            return;
        }
        throw new InvalidOperationException($"Expected error containing '{expectedMessage}'.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
