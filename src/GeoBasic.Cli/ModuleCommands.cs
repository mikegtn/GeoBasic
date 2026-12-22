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
        command is "install-module" or "update-module" or "remove-module" or "query-modules";

    internal static int Execute(string[] arguments, TextWriter output)
    {
        switch (arguments)
        {
            case ["install-module", var path]:
                output.WriteLine($"Installed {ModuleStore.Install(path)}");
                return 0;
            case ["update-module", var path]:
                output.WriteLine($"Updated {ModuleStore.Update(path)}");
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
                    output.WriteLine($"{module.Name}\t{module.Kind}\t{module.Path ?? "(native runtime)"}");
                    if (module.Error is not null)
                        output.WriteLine($"  Error: {module.Error}");
                }
                return 0;
            default:
                throw new ArgumentException("Usage: install-module <module.blc>, update-module <module.blc>, remove-module <name>, or query-modules [--json|--paths].");
        }
    }
}
