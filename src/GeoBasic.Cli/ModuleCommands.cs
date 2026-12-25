using System.Text.Json;
using GeoBasic.Core;

namespace GeoBasic.Cli;

internal static class ModuleCommands
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    internal static bool IsCommand(string command) =>
        command is "install-module" or "update-module" or "remove-module" or "query-modules" or
            "search-module" or "search-updates";

    internal static int Execute(string[] arguments, TextWriter output)
    {
        switch (arguments)
        {
            case ["install-module", var path] when IsFile(path):
                output.WriteLine($"Installed {ModuleStore.Install(path)}");
                return 0;
            case ["install-module", var name]:
                var installed = ModuleRepository.Install(name, SelfHostedCompiler.Compile);
                output.WriteLine($"Installed {installed.Name} {installed.Version} at {installed.Path}");
                return 0;
            case ["update-module", var path] when IsFile(path):
                output.WriteLine($"Updated {ModuleStore.Update(path)}");
                return 0;
            case ["update-module", var name]:
                var updated = ModuleRepository.Update(name, SelfHostedCompiler.Compile);
                output.WriteLine(updated.Changed
                    ? $"Updated {updated.Name} to {updated.Version} at {updated.Path}"
                    : $"{updated.Name} {updated.Version} is the latest version.");
                return 0;
            case ["remove-module", var name]:
                output.WriteLine($"Removed {ModuleStore.Remove(name)}");
                return 0;
            case ["query-modules", "--paths"]:
                output.WriteLine(JsonSerializer.Serialize(new
                {
                    StorePath = ModuleStore.DirectoryPath,
                    ModuleStore.SearchDirectories
                }, JsonOptions));
                return 0;
            case ["query-modules", "--json"]:
                output.WriteLine(JsonSerializer.Serialize(new
                {
                    StorePath = ModuleStore.DirectoryPath,
                    ModuleStore.SearchDirectories,
                    Modules = ModuleStore.Query()
                }, JsonOptions));
                return 0;
            case ["query-modules"]:
                output.WriteLine($"Module store: {ModuleStore.DirectoryPath}");
                output.WriteLine();
                foreach (var module in ModuleStore.Query())
                {
                    output.WriteLine($"{module.Name}\t{module.Kind}\t{module.Path ?? "(native runtime)"}" +
                        (module.Version is null ? "" : $"\t{module.Version}"));
                    if (module.Error is not null)
                        output.WriteLine($"  Error: {module.Error}");
                }
                return 0;
            case ["search-module", var pattern, "--json"]:
                output.WriteLine(JsonSerializer.Serialize(new
                {
                    Repository = ModuleRepository.Address,
                    Modules = ModuleRepository.Search(pattern)
                }, JsonOptions));
                return 0;
            case ["search-module", var pattern] when pattern != "--json":
                Search(pattern, output);
                return 0;
            case ["search-updates", "--json"]:
                output.WriteLine(JsonSerializer.Serialize(ModuleRepository.FindUpdates(), JsonOptions));
                return 0;
            case ["search-updates"]:
                SearchUpdates(output);
                return 0;
            default:
                throw new ArgumentException("Usage: search-module <name or wildcard> [--json], search-updates [--json], " +
                    "install-module <name|module.blc>, update-module <name|module.blc>, remove-module <name>, or " +
                    "query-modules [--json|--paths]. Put quotation marks around a wildcard, such as \"Rail*\".");
        }
    }

    // A module name cannot contain these characters, so names and files are never confused.
    private static bool IsFile(string argument) => argument.AsSpan().ContainsAny("./\\:");

    private static void Search(string pattern, TextWriter output)
    {
        var modules = ModuleRepository.Search(pattern);
        if (modules.Count == 0)
        {
            output.WriteLine($"No modules match '{pattern}' at {ModuleRepository.Address}");
            return;
        }
        WriteTable(output, ["Module", "Version", "Description"],
            modules.Select(module => new[] { module.Name, module.Version, module.Description }));
        output.WriteLine();
        output.WriteLine($"{Count(modules.Count, "module")}. To install one, run: geobasic install-module <name>");
    }

    private static void SearchUpdates(TextWriter output)
    {
        var check = ModuleRepository.FindUpdates();
        if (check.Updates.Count != 0)
        {
            WriteTable(output, ["Module", "Installed", "Available"],
                check.Updates.Select(update => new[] { update.Name, update.Installed, update.Available }));
            output.WriteLine();
            output.WriteLine($"{Count(check.Updates.Count, "update")}. To install one, run: geobasic update-module <name>");
        }
        else
            output.WriteLine(check.Checked == 0 ? "No modules from the repository are installed." : "No updates are available.");
        if (check.NotInRepository.Count != 0)
            output.WriteLine($"No longer in the repository: {string.Join(", ", check.NotInRepository)}");
        if (check.InstalledFromFile.Count != 0)
            output.WriteLine($"Installed from a file, so not checked: {string.Join(", ", check.InstalledFromFile)}");
    }

    private static string Count(int count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";

    private static void WriteTable(TextWriter output, string[] headings, IEnumerable<string[]> rows)
    {
        var lines = rows.Prepend(headings).ToArray();
        var widths = headings.Select((_, column) => lines.Max(line => line[column].Length)).ToArray();
        foreach (var line in lines)
            output.WriteLine(string.Join("  ", line.Select((cell, column) => cell.PadRight(widths[column]))).TrimEnd());
    }
}
