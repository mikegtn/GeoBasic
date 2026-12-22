namespace GeoBasic.Core;

/// <summary>Names of native modules that are available through a named Import.</summary>
internal static class OptionalLibraryModules
{
    internal static IReadOnlyList<string> Names { get; } = Array.AsReadOnly(new[] { "Math", "Inference", "Map" });

    internal static bool IsModule(string name) => Names.Contains(name, StringComparer.OrdinalIgnoreCase);

    internal static bool IsMathRoutine(string name) => name.StartsWith("Math.", StringComparison.OrdinalIgnoreCase) && MathLibrary.IsBuiltIn(name);
    internal static bool IsInferenceRoutine(string name) => name.StartsWith("Inference.", StringComparison.OrdinalIgnoreCase) && InferenceLibrary.IsBuiltIn(name);
    internal static bool IsMapRoutine(string name) => MapLibrary.IsBuiltIn(name);
    internal static bool IsRoutine(string name) => IsMathRoutine(name) || IsInferenceRoutine(name) || IsMapRoutine(name);
}
