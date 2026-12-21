namespace GeoBasic.Core;

/// <summary>Canonical text representation of closed generic type names.</summary>
internal static class GenericTypeNames
{
    public static string Format(string definition, IEnumerable<string> arguments) =>
        definition + "(Of " + string.Join(",", arguments) + ")";

    public static bool TryParse(string name, out string definition, out IReadOnlyList<string> arguments)
    {
        definition = name;
        arguments = [];
        int open = name.IndexOf("(Of ", StringComparison.OrdinalIgnoreCase);
        if (open <= 0 || !name.EndsWith(')'))
            return false;

        var result = new List<string>();
        int start = open + 4, depth = 0;
        for (int i = start; i < name.Length - 1; i++)
        {
            switch (name[i])
            {
                case '(':
                    depth++;
                    break;
                case ')':
                    if (--depth < 0)
                        return false;
                    break;
                case ',' when depth == 0:
                    if (i == start)
                        return false;
                    result.Add(name[start..i].Trim());
                    start = i + 1;
                    break;
            }
        }
        if (depth != 0 || start >= name.Length - 1)
            return false;
        result.Add(name[start..^1].Trim());
        if (result.Any(string.IsNullOrEmpty))
            return false;
        definition = name[..open];
        arguments = result;
        return true;
    }
}
