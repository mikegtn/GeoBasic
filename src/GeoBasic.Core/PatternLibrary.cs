using System.Diagnostics;
using System.Globalization;
using System.IO.Enumeration;
using System.Text;
using System.Text.RegularExpressions;

namespace GeoBasic.Core;

internal sealed class BasicRegexMatchResult(Match match)
{
    internal object ReadMember(string name) => name.ToUpperInvariant() switch
    {
        "VALUE" => match.Value,
        "INDEX" => (long)match.Index,
        "LENGTH" => (long)match.Length,
        "GROUPCOUNT" => (long)match.Groups.Count,
        _ => throw new InvalidOperationException($"Unresolved RegexMatchResult member '{name}'.")
    };

    internal string? GroupValue(object? key)
    {
        var group = key switch
        {
            string name => match.Groups[name],
            long number when number >= 0 && number <= int.MaxValue => match.Groups[(int)number],
            _ => null
        };
        return group?.Success == true ? group.Value : null;
    }
}

internal static class PatternLibrary
{
    internal const string MatchResultType = "RegexMatchResult";

    private const int MaxTextLength = 1_048_576;
    private const int MaxPatternLength = 4_096;
    private const int MaxReplacementLength = 16_384;
    private const int MaxOutputLength = 4_194_304;
    private const long MaxGlobWork = 32_000_000;
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan ReplaceBudget = TimeSpan.FromSeconds(1);

    internal static string? PropertyType(string name) => name.ToUpperInvariant() switch
    {
        "VALUE" => "String",
        "INDEX" or "LENGTH" or "GROUPCOUNT" => "Integer",
        _ => null
    };

    internal static bool IsGroupMethod(string name) => name.Equals("Group", StringComparison.OrdinalIgnoreCase);

    internal static BasicRegexMatchResult? Find(string text, string pattern, bool ignoreCase, SourceSpan span)
    {
        RequireLength(text, MaxTextLength, "Pattern input", span);
        RequireLength(pattern, MaxPatternLength, "Regex pattern", span);
        try
        {
            // The .NET static API caches a bounded set of recently used expressions.
            var match = Regex.Match(text, pattern, Options(ignoreCase), MatchTimeout);
            return match.Success ? new BasicRegexMatchResult(Match.Synchronized(match)) : null;
        }
        catch (RegexParseException error)
        {
            throw InvalidRegex(error, span);
        }
        catch (RegexMatchTimeoutException)
        {
            throw RegexTimeout(span);
        }
    }

    internal static string Replace(string text, string pattern, string replacement, bool ignoreCase,
        SourceSpan span, CancellationToken cancellation)
    {
        RequireLength(text, MaxTextLength, "Pattern input", span);
        RequireLength(replacement, MaxReplacementLength, "Regex replacement", span);
        var regex = CreateRegex(pattern, ignoreCase, span);
        var parts = ParseReplacement(regex, replacement, span);
        var elapsed = Stopwatch.StartNew();
        try
        {
            var match = regex.Match(text);
            if (!match.Success) return text;

            var output = new StringBuilder(text.Length);
            int previousEnd = 0;
            for (; match.Success; match = match.NextMatch())
            {
                cancellation.ThrowIfCancellationRequested();
                if (elapsed.Elapsed > ReplaceBudget) throw RegexTimeout(span);
                Append(output, text.AsSpan(previousEnd, match.Index - previousEnd), span);
                foreach (var part in parts)
                {
                    var value = part.Group is int number ? match.Groups[number].ValueSpan : part.Literal.AsSpan();
                    Append(output, value, span);
                }
                previousEnd = match.Index + match.Length;
            }
            Append(output, text.AsSpan(previousEnd), span);
            return output.ToString();
        }
        catch (RegexMatchTimeoutException)
        {
            throw RegexTimeout(span);
        }
    }

    internal static bool Glob(string text, string pattern, bool ignoreCase, SourceSpan span)
    {
        RequireLength(text, MaxTextLength, "Pattern input", span);
        RequireLength(pattern, MaxPatternLength, "Glob pattern", span);
        // The platform glob matcher may visit one state per text character and pattern character.
        if ((text.Length + 1L) * (pattern.Length + 1L) > MaxGlobWork)
            throw new BasicException(span, "Glob input and pattern exceed the combined evaluation limit.");

        if (text.Length == 0)
            return pattern.AsSpan().IndexOfAnyExcept('*') < 0;

        // The platform matcher fast-paths a leading star followed by a literal suffix,
        // but that path compares backslashes literally. An extra star preserves the
        // meaning and keeps escaped patterns on the general, escape-aware path.
        if (pattern.StartsWith('*') && pattern.Contains('\\'))
            pattern = "*" + pattern;
        return FileSystemName.MatchesSimpleExpression(pattern, text, ignoreCase);
    }

    private static Regex CreateRegex(string pattern, bool ignoreCase, SourceSpan span)
    {
        RequireLength(pattern, MaxPatternLength, "Regex pattern", span);
        try { return new Regex(pattern, Options(ignoreCase), MatchTimeout); }
        catch (RegexParseException error)
        {
            throw InvalidRegex(error, span);
        }
    }

    private static RegexOptions Options(bool ignoreCase) =>
        RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);

    private static BasicException InvalidRegex(RegexParseException error, SourceSpan span) =>
        new(span, FormattableString.Invariant($"Invalid regular expression at offset {error.Offset}."));

    private readonly record struct ReplacementPart(string? Literal, int? Group = null);

    private static List<ReplacementPart> ParseReplacement(Regex regex, string replacement, SourceSpan span)
    {
        var parts = new List<ReplacementPart>();
        int start = 0;
        for (int i = 0; i + 1 < replacement.Length; i++)
        {
            if (replacement[i] != '$') continue;
            char next = replacement[i + 1];
            if (next is not ('$' or '&' or '{') && !char.IsAsciiDigit(next)) continue;

            if (i > start) parts.Add(new ReplacementPart(replacement[start..i]));
            i++;
            if (next == '$')
                parts.Add(new ReplacementPart("$"));
            else if (next == '&')
                parts.Add(new ReplacementPart(null, 0));
            else
            {
                int begin = i;
                string group;
                if (next == '{')
                {
                    int end = replacement.IndexOf('}', i + 1);
                    if (end < 0)
                        throw new BasicException(span, "Regex replacement group is missing a closing brace.");
                    group = replacement[(i + 1)..end];
                    i = end;
                }
                else
                {
                    while (i + 1 < replacement.Length && char.IsAsciiDigit(replacement[i + 1])) i++;
                    group = replacement[begin..(i + 1)];
                }

                int number = regex.GroupNumberFromName(group);
                if (number < 0 && int.TryParse(group, NumberStyles.None, CultureInfo.InvariantCulture, out int index)
                    && regex.GroupNameFromNumber(index).Length != 0)
                    number = index;
                if (number < 0)
                    throw new BasicException(span, "Regex replacement refers to a group that is not in the pattern.");
                parts.Add(new ReplacementPart(null, number));
            }
            start = i + 1;
        }
        if (start < replacement.Length) parts.Add(new ReplacementPart(replacement[start..]));
        return parts;
    }

    private static void Append(StringBuilder output, ReadOnlySpan<char> value, SourceSpan span)
    {
        if (value.Length > MaxOutputLength - output.Length)
            throw new BasicException(span, "Regex replacement exceeds the 4194304-character output limit.");
        output.Append(value);
    }

    private static void RequireLength(string value, int limit, string name, SourceSpan span)
    {
        if (value.Length > limit)
            throw new BasicException(span, FormattableString.Invariant($"{name} exceeds the {limit}-character limit."));
    }

    private static BasicException RegexTimeout(SourceSpan span) =>
        new(span, "Regular expression exceeded its evaluation time limit.");
}
