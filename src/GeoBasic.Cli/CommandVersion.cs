namespace GeoBasic.Cli;

/// <summary>The version of this command, from the project file.</summary>
internal static class CommandVersion
{
    internal static string Text { get; } = typeof(CommandVersion).Assembly.GetName().Version!.ToString(3);
}
