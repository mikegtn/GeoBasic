using System.IO.Enumeration;

namespace GeoBasic.Core;

/// <summary>
/// A module search. Text with * or ? must match the whole name. Other text matches any name that contains it.
/// </summary>
internal sealed class ModuleNamePattern
{
    internal const int MaxLength = 128;
    private readonly bool hasWildcard;

    private ModuleNamePattern(string text)
    {
        Text = text;
        hasWildcard = text.AsSpan().ContainsAny('*', '?');
    }

    internal string Text { get; }

    internal static ModuleNamePattern Parse(string text)
    {
        text = text.Trim();
        if (text.Length == 0)
            throw new ArgumentException("Enter a module name, or a pattern such as Rail*.");
        if (text.Length > MaxLength)
            throw new ArgumentException($"A module search can have at most {MaxLength} characters.");
        if (text.Any(c => !char.IsLetterOrDigit(c) && c is not ('_' or '*' or '?')))
            throw new ArgumentException("A module search can contain letters, digits, underscores and the wildcards * and ?.");
        return new ModuleNamePattern(text);
    }

    internal bool Matches(string name) => hasWildcard
        ? FileSystemName.MatchesSimpleExpression(Text, name, ignoreCase: true)
        : name.Contains(Text, StringComparison.OrdinalIgnoreCase);

    /// <summary>Selects matching items, with an exact name first, then names that start with the text.</summary>
    internal IEnumerable<T> Select<T>(IEnumerable<T> items, Func<T, string> name) => items
        .Where(item => Matches(name(item)))
        .OrderBy(item => Rank(name(item)))
        .ThenBy(name, StringComparer.OrdinalIgnoreCase);

    private int Rank(string name) =>
        hasWildcard ? 0
        : name.Equals(Text, StringComparison.OrdinalIgnoreCase) ? 0
        : name.StartsWith(Text, StringComparison.OrdinalIgnoreCase) ? 1 : 2;
}
