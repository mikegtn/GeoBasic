namespace BasicLang.Core;

internal sealed record SourceUnit(
    ProgramSyntax Syntax,
    string? FilePath,
    IReadOnlySet<string> Imports);

internal sealed record ModuleLoadResult(
    SourceUnit Entry,
    IReadOnlyList<SourceUnit> NewModules);
