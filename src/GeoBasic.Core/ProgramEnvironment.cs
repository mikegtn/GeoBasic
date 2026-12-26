using System.Diagnostics;

namespace GeoBasic.Core;

/// <summary>Environment overrides shared by one execution and its background workers.</summary>
internal sealed class ProgramEnvironment
{
    private readonly object gate = new();
    private readonly Dictionary<string, string?> overrides = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    internal string? Read(string name, SourceSpan span)
    {
        CheckName(name, "Environment", span);
        lock (gate)
            return overrides.TryGetValue(name, out string? value) ? value : Environment.GetEnvironmentVariable(name);
    }

    internal object? Set(string name, string? value, SourceSpan span)
    {
        CheckName(name, "SetEnvironment", span);
        if (value?.Contains('\0') == true)
            throw new BasicException(span, "SetEnvironment requires a value without a null character.");
        lock (gate)
            overrides[name] = value;
        return null;
    }

    internal void ApplyTo(ProcessStartInfo start)
    {
        lock (gate)
        {
            if (overrides.Count == 0)
                return;
            var child = start.Environment;
            foreach (var (name, value) in overrides)
            {
                if (value is null)
                    child.Remove(name);
                else
                    child[name] = value;
            }
        }
    }

    private static void CheckName(string name, string routine, SourceSpan span)
    {
        if (name.Length == 0 || name.AsSpan().IndexOfAny('=', '\0') >= 0)
            throw new BasicException(span, $"{routine} requires a variable name that is not empty and contains no equals sign or null character.");
    }
}
