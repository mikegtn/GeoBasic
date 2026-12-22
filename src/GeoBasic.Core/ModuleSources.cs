namespace GeoBasic.Core;

internal sealed record SourceUnit(
    ProgramSyntax Syntax,
    string? FilePath,
    IReadOnlySet<string> Imports)
{
    public BytecodeProgram? CompiledCode { get; init; }
    public bool IsBundled { get; init; }
}

internal sealed record ModuleLoadResult(
    SourceUnit Entry,
    IReadOnlyList<SourceUnit> NewModules)
{
    public IReadOnlySet<string> BundledModules { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
}
