namespace GeoBasic.Core;

/// <summary>Names of native modules that are available through a named Import.</summary>
internal static class OptionalLibraryModules
{
    internal static IReadOnlyList<string> Names { get; } = Array.AsReadOnly(new[] { "Math", "Inference", "Map", CredentialLibrary.ModuleName });

    internal static bool IsModule(string name) => Names.Contains(name, StringComparer.OrdinalIgnoreCase);

    internal static bool IsMathRoutine(string name) => name.StartsWith("Math.", StringComparison.OrdinalIgnoreCase) && MathLibrary.IsBuiltIn(name);
    internal static bool IsInferenceRoutine(string name) => name.StartsWith("Inference.", StringComparison.OrdinalIgnoreCase) && InferenceLibrary.IsBuiltIn(name);
    internal static bool IsMapRoutine(string name) => MapLibrary.IsBuiltIn(name);
    internal static bool IsCredentialRoutine(string name) => CredentialLibrary.IsBuiltIn(name);
    internal static bool IsRoutine(string name) =>
        IsMathRoutine(name) || IsInferenceRoutine(name) || IsMapRoutine(name) || IsCredentialRoutine(name);

    /// <summary>Secrets belong to the program, which decides what to pass to the modules it imports.</summary>
    internal static void RequireProgram(string name, string? importingModule, SourceSpan span)
    {
        if (importingModule is not null && name.Equals(CredentialLibrary.ModuleName, StringComparison.OrdinalIgnoreCase))
            throw new BasicException(span, $"Only a program can import Credentials, but '{importingModule}' is a module. " +
                "Read the secret in the program and pass it to the module.");
    }
}
