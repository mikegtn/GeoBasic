namespace GeoBasic.Core;

/// <summary>Names of native modules that are available through a named Import.</summary>
internal static class OptionalLibraryModules
{
    internal static bool IsModule(string name) =>
        name.Equals("Math", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Inference", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Map", StringComparison.OrdinalIgnoreCase);

    internal static bool IsMathRoutine(string name) => name.StartsWith("Math.", StringComparison.OrdinalIgnoreCase) && MathLibrary.IsBuiltIn(name);
    internal static bool IsInferenceRoutine(string name) => name.StartsWith("Inference.", StringComparison.OrdinalIgnoreCase) && InferenceLibrary.IsBuiltIn(name);
    internal static bool IsMapRoutine(string name) => MapLibrary.IsBuiltIn(name);
    internal static bool IsRoutine(string name) => IsMathRoutine(name) || IsInferenceRoutine(name) || IsMapRoutine(name);
}
