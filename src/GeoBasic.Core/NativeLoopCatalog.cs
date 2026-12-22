using System.Runtime.CompilerServices;

namespace GeoBasic.Core;

/// <summary>A verified structured loop and its exact canonical bytecode interval.</summary>
internal sealed record NativeLoopRegion(int Start, int End, int ConditionExit, WhileStmt Syntax);

internal static class NativeLoopCatalog
{
    // The syntax and instruction interval are rebuilt by the canonical compiler.
    // They are deliberately excluded from the persisted .blc representation.
    private sealed record Entry(IReadOnlyList<NativeLoopRegion> Regions);
    private static readonly ConditionalWeakTable<BytecodeBody, Entry> entries = new();
    private sealed record VisibleTypes(IReadOnlyDictionary<string, string> Types);
    private static readonly ConditionalWeakTable<WhileStmt, VisibleTypes> visibleTypes = new();

    internal static void RememberTypes(WhileStmt loop, IReadOnlyDictionary<string, string> types) =>
        visibleTypes.AddOrUpdate(loop, new VisibleTypes(types));

    internal static IReadOnlyDictionary<string, string>? GetTypes(WhileStmt loop) =>
        visibleTypes.TryGetValue(loop, out var entry) ? entry.Types : null;

    internal static void Register(BytecodeBody body, IReadOnlyList<NativeLoopRegion> regions)
    {
        if (regions.Count > 0)
            entries.GetValue(body, _ => new Entry(regions));
    }

    internal static IReadOnlyList<NativeLoopRegion> Get(BytecodeBody body) =>
        entries.TryGetValue(body, out var entry) ? entry.Regions : [];

    internal static void CopyVerified(BytecodeBody expected, BytecodeBody supplied) =>
        Register(supplied, Get(expected));
}
