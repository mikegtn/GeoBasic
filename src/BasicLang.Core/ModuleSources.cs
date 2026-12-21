namespace BasicLang.Core;

internal sealed record SourceUnit(
    ProgramSyntax Syntax,
    string? FilePath,
    IReadOnlySet<string> Imports)
{
    public BytecodeProgram? CompiledCode { get; init; }
}

internal sealed record ModuleLoadResult(
    SourceUnit Entry,
    IReadOnlyList<SourceUnit> NewModules);
