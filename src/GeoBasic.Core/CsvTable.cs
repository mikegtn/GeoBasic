using System.Text;

namespace GeoBasic.Core;

/// <summary>An immutable, rectangular collection of CSV fields.</summary>
internal sealed class CsvTable
{
    private readonly string[][] rows;

    private CsvTable(int columns, string[][] rows)
    {
        Columns = columns;
        this.rows = rows;
    }

    public int Rows => rows.Length;
    public int Columns { get; }

    public static CsvTable Create(long columns, SourceSpan span)
    {
        if (columns is < 1 or > BasicArray.MaxLength)
            throw new BasicException(span, $"CSV column count must be between 1 and {BasicArray.MaxLength}.");
        return new CsvTable((int)columns, []);
    }

    internal static CsvTable FromRows(int columns, IEnumerable<string[]> values, SourceSpan span)
    {
        var result = new List<string[]>();
        foreach (var row in values)
        {
            CheckRowWidth(columns, row.Length, result.Count, span);
            CheckSize(columns, result.Count + 1, span);
            result.Add((string[])row.Clone());
        }
        return new CsvTable(columns, result.ToArray());
    }

    internal IReadOnlyList<IReadOnlyList<string>> SnapshotRows() =>
        rows.Select(row => (IReadOnlyList<string>)Array.AsReadOnly(row)).ToArray();

    public static CsvTable Parse(string text, SourceSpan span)
    {
        var rows = new List<string[]>();
        int columns = 0;
        int position = 0;
        while (position < text.Length)
        {
            var row = new List<string>();
            while (true)
            {
                if (row.Count == BasicArray.MaxLength)
                    throw new BasicException(span, $"CSV row exceeds {BasicArray.MaxLength} columns.");
                row.Add(ReadField(text, ref position, span));

                if (position == text.Length)
                    break;
                if (text[position] == ',')
                {
                    position++;
                    continue;
                }
                if (text[position] == '\n')
                {
                    position++;
                    break;
                }
                if (text[position] == '\r' && position + 1 < text.Length && text[position + 1] == '\n')
                {
                    position += 2;
                    break;
                }
                throw InvalidCsv(span, position, "Expected a comma or line ending.");
            }

            if (rows.Count == 0)
                columns = row.Count;
            CheckRowWidth(columns, row.Count, rows.Count, span);
            CheckSize(columns, rows.Count + 1, span);
            rows.Add(row.ToArray());
        }
        return new CsvTable(columns, rows.ToArray());
    }

    private static string ReadField(string text, ref int position, SourceSpan span)
    {
        if (position == text.Length)
            return string.Empty;

        if (text[position] != '"')
        {
            int start = position;
            while (position < text.Length && text[position] is not (',' or '\r' or '\n'))
            {
                if (text[position] == '"')
                    throw InvalidCsv(span, position, "Unexpected quotation mark in an unquoted field.");
                position++;
            }
            return text[start..position];
        }

        var field = new StringBuilder();
        position++;
        while (position < text.Length)
        {
            char next = text[position++];
            if (next != '"')
            {
                field.Append(next);
                continue;
            }
            if (position < text.Length && text[position] == '"')
            {
                field.Append('"');
                position++;
                continue;
            }
            return field.ToString();
        }
        throw InvalidCsv(span, position, "Unterminated quoted field.");
    }

    private static BasicException InvalidCsv(SourceSpan span, int position, string message) =>
        new(span, $"Invalid CSV at character {position + 1}: {message}");

    private static void CheckRowWidth(int columns, int count, int row, SourceSpan span)
    {
        if (count == 0)
            throw new BasicException(span, $"CSV row {row} must contain at least one field.");
        if (count != columns)
            throw new BasicException(span, $"CSV row {row} has {count} fields; expected {columns}.");
    }

    private static void CheckSize(int columns, int rows, SourceSpan span)
    {
        if (rows > BasicArray.MaxLength || (long)columns * rows > BasicArray.MaxLength)
            throw new BasicException(span, $"CSV table is limited to {BasicArray.MaxLength} rows and fields.");
    }

    public string Cell(long row, long column, SourceSpan span)
    {
        CheckIndex(row, Rows, "row", span);
        CheckIndex(column, Columns, "column", span);
        return rows[(int)row][(int)column];
    }

    public BasicArray Row(long row, SourceSpan span)
    {
        CheckIndex(row, Rows, "row", span);
        return BasicArray.FromValues("String", rows[(int)row], span);
    }

    public CsvTable AppendRow(string[] values, SourceSpan span)
    {
        int columns = Columns == 0 ? values.Length : Columns;
        CheckRowWidth(columns, values.Length, Rows, span);
        CheckSize(columns, Rows + 1, span);
        return new CsvTable(columns, [.. rows, (string[])values.Clone()]);
    }

    public CsvTable SetCell(long row, long column, string value, SourceSpan span)
    {
        CheckIndex(row, Rows, "row", span);
        CheckIndex(column, Columns, "column", span);
        var updated = (string[][])rows.Clone();
        var updatedRow = (string[])updated[(int)row].Clone();
        updatedRow[(int)column] = value;
        updated[(int)row] = updatedRow;
        return new CsvTable(Columns, updated);
    }

    private static void CheckIndex(long index, int count, string label, SourceSpan span)
    {
        if (index < 0 || index >= count)
            throw new BasicException(span, $"CSV {label} index {index} is out of bounds for count {count}.");
    }

    public string ToCsv()
    {
        var text = new StringBuilder();
        foreach (var row in rows)
        {
            for (int column = 0; column < row.Length; column++)
            {
                if (column > 0)
                    text.Append(',');
                string field = row[column];
                if (field.Contains(',') || field.Contains('"') || field.Contains('\r') || field.Contains('\n'))
                    text.Append('"').Append(field.Replace("\"", "\"\"")).Append('"');
                else
                    text.Append(field);
            }
            text.Append("\r\n");
        }
        return text.ToString();
    }
}
