using System.Globalization;
using System.Xml;

namespace GeoBasic.Core;

// Opaque backing for Data.Table. A source token survives an explicit conversion.
// Pages and rejects share immutable rows. Display cells are materialised on demand.
internal sealed partial class DataSnapshot
{
    private readonly record struct Field(DataCell? Origin, object? Value)
    {
        public bool Missing => Origin?.Kind == DataCellKind.Missing;
        public string Display => Value switch
        {
            null => Origin?.Raw ?? "",
            DateTimeOffset date => date.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            decimal number => DecimalSupport.Format(number),
            IFormattable scalar => scalar.ToString(null, CultureInfo.InvariantCulture),
            _ => Value.ToString()!
        };
    }

    private readonly string[] headings;
    private readonly Dictionary<string, int> index;
    private readonly string?[] types;
    private readonly Field[][] rows;
    private readonly Lazy<CsvTable> display;
    private DataSnapshot? rejected, diagnostics;
    private static readonly string[] DiagnosticNames =
        ["Source", "Sheet", "Record", "FirstLine", "LastLine", "Cell", "Column", "Raw", "Code"];

    private DataSnapshot(string[] names, Field[][] values, string?[]? schema = null)
    {
        headings = names;
        index = names.Select((name, i) => (name, i)).ToDictionary(p => p.name, p => p.i, StringComparer.Ordinal);
        types = schema ?? new string?[names.Length];
        rows = values;
        display = new(() => CsvTable.FromRows(headings.Length,
            rows.Select(row => row.Select(cell => cell.Display).ToArray()), default));
    }

    private static Field[] SourceRow(DataCell[] cells) =>
        Array.ConvertAll(cells, cell => new Field(cell, cell.Kind == DataCellKind.Text ? cell.Raw : null));

#if !GEOBASIC_BROWSER
    internal static DataSnapshot Read(string path, SourceSpan span, string? sheet = null, long header = 1)
    {
        try
        {
            if (sheet is not null)
            {
                if (header is < 1 or > SpreadsheetCoordinates.MaxRows)
                    throw new InvalidDataException("Invalid worksheet header row.");
                var source = DataWorksheet.Read(path, sheet, (int)header);
                return FromSource(source.Headers, source.Rows, workbook: true);
            }

            using var reader = new DataCsvReader(path, 1);
            var result = new List<Field[]>();
            while (reader.ReadRow() is { } row)
            {
                if ((long)(result.Count + 2) * reader.Headers.Length > BasicArray.MaxLength)
                    throw new InvalidDataException("CSV snapshot exceeds the field limit.");
                result.Add(SourceRow(row));
            }
            return new(reader.Headers, result.ToArray(), Enumerable.Repeat("String", reader.Headers.Length).ToArray());
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException
            or InvalidOperationException or ArgumentException or FormatException or XmlException or OverflowException)
        {
            throw new BasicException(span, $"{path}: {error.Message}");
        }
    }
#endif

    internal long RowCount => rows.Length;
    internal BasicArray Headings(SourceSpan span) => BasicArray.FromValues("String", headings, span);
    internal CsvTable Cells(SourceSpan span)
    {
        if ((long)rows.Length * headings.Length > BasicArray.MaxLength)
            throw new BasicException(span, "Display exceeds the field limit. Use Preview.");
        return display.Value;
    }

    internal DataSnapshot Preview(long offset, long limit, SourceSpan span)
    {
        if (offset < 0 || limit < 1)
            throw new BasicException(span, "Preview requires a non-negative offset and a positive limit.");
        int first = (int)Math.Min(rows.Length, offset);
        return new(headings, rows[first..(first + (int)Math.Min(limit, rows.Length - first))], types);
    }

    private int Column(string name, SourceSpan span) =>
        index.TryGetValue(name, out int i) ? i : throw new BasicException(span, $"Unknown column '{name}'.");

    private Field At(long record, string name, SourceSpan span)
    {
        int i = Column(name, span);
        if (record < 0 || record >= rows.Length)
            throw new BasicException(span, "Row index is out of range.");
        return rows[record][i];
    }

    internal BasicArray Raw(long record, string name, SourceSpan span)
    {
        var source = At(record, name, span).Origin ??
            throw new BasicException(span, $"Column '{name}' has no source cell.");
        return BasicArray.FromValues("String", new string[] {
            source.Source, source.Sheet, source.Record.ToString(CultureInfo.InvariantCulture),
            source.FirstLine.ToString(CultureInfo.InvariantCulture), source.LastLine.ToString(CultureInfo.InvariantCulture),
            source.Cell, source.Column, source.Kind.ToString(), source.Raw, source.Date1904.ToString()
        }, span);
    }

    internal bool Missing(long record, string name, SourceSpan span) => At(record, name, span).Missing;
    internal T Value<T>(long record, string name, SourceSpan span) =>
        At(record, name, span).Value is T value ? value :
            throw new BasicException(span, $"Column '{name}' is missing or has the wrong type.");

    private static object? Parse(DataCell source, string kind, SourceSpan span, out string? error)
    {
        if (kind == "Decimal") return source.ReadDecimal(out error);
        var text = source.Raw;
        error = source.Kind switch
        {
            DataCellKind.Missing => "missing",
            DataCellKind.Formula => "formula",
            DataCellKind.Error => "cell_error",
            _ when text.Length == 0 && kind != "String" => "empty",
            _ => null
        };
        if (error is not null) return null;
        switch (kind)
        {
            case "String":
                return text;
            case "Boolean":
                if (text.Equals("True", StringComparison.OrdinalIgnoreCase) ||
                    source.Kind == DataCellKind.Boolean && text == "1") return true;
                if (text.Equals("False", StringComparison.OrdinalIgnoreCase) ||
                    source.Kind == DataCellKind.Boolean && text == "0") return false;
                error = "invalid_boolean";
                break;
            case "Integer":
                var digits = text.AsSpan(text[0] is '+' or '-' ? 1 : 0);
                if (source.Kind is not (DataCellKind.Number or DataCellKind.Text) ||
                    digits.IsEmpty || digits.ContainsAnyExceptInRange('0', '9'))
                    error = "invalid_integer";
                else if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long n))
                    return n;
                else error = "overflow";
                break;
            case "DateTime":
                if (source.Kind == DataCellKind.Number && source.SerialDate() is { } serial) return serial;
                if (source.Kind is DataCellKind.Text or DataCellKind.Date)
                {
                    try { return DateTimeLibrary.ParseDateTime(text, span); }
                    catch (BasicException) { }
                }
                error = "invalid_date";
                break;
        }
        return null;
    }

    internal DataSnapshot ConvertColumn(string name, string kind, SourceSpan span)
    {
        int i = Column(name, span);
        if (kind is not ("String" or "Decimal" or "Integer" or "Boolean" or "DateTime"))
            throw new BasicException(span, $"Unknown conversion '{kind}'.");
        var accepted = new List<Field[]>();
        var failed = new List<Field[]>();
        var issues = new List<Field[]>();
        foreach (var row in rows)
        {
            var source = row[i].Origin ?? throw new BasicException(span, $"Column '{name}' has no source cell.");
            object? value = Parse(source, kind, span, out var error);
            if (error is null)
            {
                var copy = (Field[])row.Clone();
                copy[i] = new(source, value);
                accepted.Add(copy);
            }
            else
            {
                failed.Add(row);
                issues.Add([new(null, source.Source), new(null, source.Sheet), new(null, source.Record),
                    new(null, source.FirstLine), new(null, source.LastLine), new(null, source.Cell),
                    new(null, source.Column), new(null, source.Raw), new(null, error)]);
            }
        }
        var schema = (string?[])types.Clone();
        schema[i] = kind;
        return new(headings, accepted.ToArray(), schema)
        {
            rejected = new(headings, failed.ToArray(), types),
            diagnostics = new(DiagnosticNames, issues.ToArray(),
                ["String", "String", "Integer", "Integer", "Integer", "String", "String", "String", "String"])
        };
    }

    internal DataSnapshot Diagnostics(SourceSpan span) =>
        diagnostics ?? throw new BasicException(span, "Expected a conversion result.");
    internal DataSnapshot Rejected(SourceSpan span) =>
        rejected ?? throw new BasicException(span, "Expected a conversion result.");

    internal DataSnapshot GroupSum(string key, string amount, SourceSpan span)
    {
        int k = Column(key, span), a = Column(amount, span);
        if (a == k || types[a] != "Decimal")
            throw new BasicException(span, "Group sum requires a distinct Decimal column.");
        var totals = new List<Field[]>();
        foreach (var group in Buckets(k))
        {
            decimal total = 0;
            foreach (var row in group)
            {
                if (row[a].Value is not decimal number)
                    throw new BasicException(span, $"Missing Decimal value in '{amount}'.");
                try { total += number; }
                catch (OverflowException) { throw new BasicException(span, "Decimal overflow in group sum."); }
            }
            totals.Add([group[0][k], new(null, total)]);
        }
        return new([key, amount], totals.ToArray(), [types[k], "Decimal"]);
    }
}
