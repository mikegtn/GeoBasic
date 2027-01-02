using System.Text;

namespace GeoBasic.Core;

internal sealed partial class DataSnapshot
{
    internal static DataSnapshot FromSource(string[] headings, IEnumerable<DataCell[]> records, bool workbook = false) =>
        new(headings, records.Select(SourceRow).ToArray(),
            workbook ? null : Enumerable.Repeat("String", headings.Length).ToArray());

    // CsvTable is immutable. Row zero supplies the headings. The in-memory
    // table has row positions but no physical path or worksheet coordinates.
    internal static DataSnapshot FromCsv(CsvTable table, SourceSpan span)
    {
        if (table.Rows == 0) throw new BasicException(span, "A CSV table must include a header.");
        var names = Enumerable.Range(0, table.Columns).Select(i => table.Cell(0, i, span)).ToArray();
        ValidateHeadings(names, span);
        var values = new Field[table.Rows - 1][];
        for (int r = 1; r < table.Rows; r++)
        {
            var row = new Field[names.Length];
            for (int c = 0; c < names.Length; c++)
            {
                var text = table.Cell(r, c, span);
                row[c] = new(new DataCell("", "", r, r + 1, r + 1, "", names[c], DataCellKind.Text, text, false), text);
            }
            values[r - 1] = row;
        }
        return new(names, values, Enumerable.Repeat("String", names.Length).ToArray());
    }

    private static void ValidateHeadings(string[] names, SourceSpan span)
    {
        try { DataCell.CheckHeaders(names); }
        catch (InvalidDataException error) { throw new BasicException(span, error.Message); }
    }

    internal DataSnapshot SelectColumns(string[] names, SourceSpan span)
    {
        ValidateHeadings(names, span);
        int[] selected = Array.ConvertAll(names, n => Column(n, span));
        return new(names, Array.ConvertAll(rows, row => Array.ConvertAll(selected, i => row[i])),
            Array.ConvertAll(selected, i => types[i]));
    }

    internal DataSnapshot Rename(string name, string replacement, SourceSpan span)
    {
        var names = (string[])headings.Clone();
        names[Column(name, span)] = replacement;
        ValidateHeadings(names, span);
        return new(names, rows, types);
    }

    internal DataSnapshot Filter(BasicArray? mask, SourceSpan span)
    {
        if (mask is null || mask.Length != rows.Length)
            throw new BasicException(span, "Expected one Boolean per row.");
        var result = new List<Field[]>();
        int i = 0;
        foreach (var keep in mask.Values)
        {
            if (keep is true) result.Add(rows[i]);
            i++;
        }
        return new(headings, result.ToArray(), types);
    }

    // Text is ready for ordinal comparison. Workbook numeric tokens, dates,
    // errors and formulae have no implicit comparable representation.
    private string? ComparableType(int column, SourceSpan span)
    {
        if (types[column] is string type) return type;
        bool any = false;
        foreach (var row in rows)
        {
            if (row[column].Missing) continue;
            if (row[column].Value is not string)
                throw new BasicException(span, $"Convert '{headings[column]}' to a single type before comparing it.");
            any = true;
        }
        return any ? "String" : null;
    }

    private static int Compare(Field a, Field b)
    {
        if (a.Missing || b.Missing) return a.Missing.CompareTo(b.Missing);
        return a.Value is string text
            ? StringComparer.Ordinal.Compare(text, (string)b.Value!)
            : ((IComparable)a.Value!).CompareTo(b.Value);
    }

    internal DataSnapshot SortBy(string name, bool descending, SourceSpan span)
    {
        int column = Column(name, span);
        ComparableType(column, span);
        var comparer = Comparer<Field>.Create((a, b) =>
            descending && !a.Missing && !b.Missing ? Compare(b, a) : Compare(a, b));
        // OrderBy is stable. Reversing the finished array would also reverse ties.
        return new(headings, rows.OrderBy(row => row[column], comparer).ToArray(), types);
    }

    internal DataSnapshot Lookup(DataSnapshot right, string leftKey, string rightKey, SourceSpan span)
    {
        int left = Column(leftKey, span), key = right.Column(rightKey, span);
        string? lt = ComparableType(left, span), rt = right.ComparableType(key, span);
        if (lt is not null && rt is not null && lt != rt)
            throw new BasicException(span, "Lookup requires keys of the same type.");
        int[] extra = Enumerable.Range(0, right.headings.Length).Where(i => i != key).ToArray();
        string[] names = [.. headings, .. extra.Select(i => right.headings[i]), "Matched"];
        ValidateHeadings(names, span);
        if ((long)names.Length * Math.Max(1, rows.Length) > BasicArray.MaxLength)
            throw new BasicException(span, "Lookup exceeds the field limit.");

        var matches = new Dictionary<object, Field[]>();
        foreach (var row in right.rows)
        {
            if (row[key].Missing)
                throw new BasicException(span, "Lookup right key is missing.");
            if (!matches.TryAdd(row[key].Value!, row))
                throw new BasicException(span, "Lookup right key is duplicated.");
        }

        var output = new Field[rows.Length][];
        for (int r = 0; r < rows.Length; r++)
        {
            var original = rows[r];
            var row = new Field[names.Length];
            original.CopyTo(row, 0);
            Field[]? match = null;
            if (!original[left].Missing) matches.TryGetValue(original[left].Value!, out match);
            for (int j = 0; j < extra.Length; j++)
            {
                int i = extra[j];
                // An unmatched value has no right-hand source address. Keep
                // the left record as the location for a later missing diagnostic.
                var origin = original[left].Origin;
                row[headings.Length + j] = match is not null ? match[i] :
                    new(new DataCell(origin?.Source ?? "", origin?.Sheet ?? "", origin?.Record ?? r + 1,
                        origin?.FirstLine ?? r + 1, origin?.LastLine ?? r + 1, "", right.headings[i],
                        DataCellKind.Missing, "", origin?.Date1904 ?? false), null);
            }
            row[^1] = new(null, match is not null);
            output[r] = row;
        }
        return new(names, output, [.. types, .. extra.Select(i => right.types[i]), "Boolean"]);
    }

    // Cache one index per snapshot. Members(i) can share the immutable rows
    // with the parent and repeated drill-down does not scan the source again.
    private sealed record GroupIndex(int Column, Field[][][] Buckets);
    private volatile GroupIndex? lastIndex;

    private Field[][][] Buckets(int column)
    {
        var cached = lastIndex;
        if (cached?.Column == column) return cached.Buckets;
        static object Identity(Field f) => f.Missing ? DataCellKind.Missing :
            f.Value ?? (f.Origin!.Kind, f.Origin.Raw);
        var buckets = rows.GroupBy(row => Identity(row[column])).Select(group => group.ToArray()).ToArray();
        lastIndex = new(column, buckets);
        return buckets;
    }

    internal long GroupCount(string key, SourceSpan span) => Buckets(Column(key, span)).Length;

    internal DataSnapshot Members(string key, long group, SourceSpan span)
    {
        var buckets = Buckets(Column(key, span));
        if (group < 0 || group >= buckets.Length)
            throw new BasicException(span, "Group index is out of range.");
        return new(headings, buckets[group], types);
    }

    internal DataSnapshot CountBy(string key, SourceSpan span)
    {
        int k = Column(key, span);
        if (key == "Count") throw new BasicException(span, "Count collides with the group key.");
        var counts = Buckets(k).Select(group => new Field[] { group[0][k], new(null, group.LongLength) }).ToArray();
        return new([key, "Count"], counts, [types[k], "Integer"]);
    }

    internal object? WriteCsv(string path, bool displaySafe, SourceSpan span)
    {
        // Stream fields without constructing a complete display projection.
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false, true));
        void WriteField(string text, bool isText)
        {
            bool quote = text.Length == 0 || text.AsSpan().IndexOfAny(",\"\r\n") >= 0;
            if (quote) writer.Write('"');
            if (displaySafe && isText)
            {
                int i = 0;
                while (i < text.Length && char.IsWhiteSpace(text[i]) && text[i] is not ('\t' or '\r' or '\n')) i++;
                if (i < text.Length && text[i] is '\t' or '\r' or '\n' or '=' or '+' or '-' or '@')
                    writer.Write('\'');
            }
            writer.Write(quote ? text.Replace("\"", "\"\"") : text);
            if (quote) writer.Write('"');
        }
        for (int c = 0; c < headings.Length; c++)
        {
            if (c > 0) writer.Write(',');
            WriteField(headings[c], true);
        }
        writer.Write("\r\n");
        foreach (var row in rows)
        {
            for (int c = 0; c < row.Length; c++)
            {
                if (c > 0) writer.Write(',');
                var field = row[c];
                if (!field.Missing) WriteField(field.Display, field.Value is null or string);
            }
            writer.Write("\r\n");
        }
        return null;
    }
}
