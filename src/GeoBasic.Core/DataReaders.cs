using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace GeoBasic.Core;

// The Data module uses these internal readers. Keep the existing CsvTable
// and Spreadsheet surfaces independent of schema conversion and provenance.
internal enum DataCellKind { Missing, Text, Number, Boolean, Date, Formula, Error }

internal sealed record DataCell(string Source, string Sheet, long Record, long FirstLine, long LastLine,
    string Cell, string Column, DataCellKind Kind, string Raw, bool Date1904)
{
    internal decimal? ReadDecimal(out string? error)
    {
        error = Kind switch
        {
            DataCellKind.Missing => "missing",
            DataCellKind.Error => "cell_error",
            DataCellKind.Formula => "formula",
            DataCellKind.Text or DataCellKind.Number => Raw.Length == 0 ? "empty" : null,
            _ => "invalid_decimal"
        };
        if (error != null) return null;

        string token = Raw;
        int exponent = 0;
        int e = token.AsSpan().IndexOfAny('e', 'E');
        if (e >= 0 && Kind == DataCellKind.Number)
        {
            if (!int.TryParse(token.AsSpan(e + 1), NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out exponent))
            {
                error = "invalid_decimal";
                return null;
            }
            token = token[..e];
        }

        bool negative = token.StartsWith('-');
        if (negative || token.StartsWith('+')) token = token[1..];
        int point = token.IndexOf('.');
        long scale = point < 0 ? 0 : token.Length - point - 1;
        if (point >= 0) token = token.Remove(point, 1);
        if (token.Length == 0 || point == 0 || point == token.Length ||
            !token.All(char.IsAsciiDigit))
        {
            error = "invalid_decimal";
            return null;
        }

        // Bound the shift before allocating. A stored exponent must never
        // require a string of zeros proportional to its magnitude.
        scale -= exponent;
        token = token.TrimStart('0');
        if (scale > 28) { error = "precision"; return null; }
        if (token.Length == 0)
        {
            token = "0";
            scale = Math.Max(0, scale);
        }
        if (token.Length + Math.Max(0, -scale) > 29) { error = "overflow"; return null; }
        if (scale < 0) token += new string('0', (int)-scale);
        if (scale > 0)
        {
            token = token.PadLeft((int)scale + 1, '0');
            token = token.Insert(token.Length - (int)scale, ".");
        }
        if (DecimalSupport.TryParse(token, out var number)) return negative && number != 0 ? -number : number;
        error = "overflow";
        return null;
    }

    internal DateTimeOffset? SerialDate()
    {
        if (Kind != DataCellKind.Number || ReadDecimal(out _) is not decimal n ||
            n < 0 || n != decimal.Truncate(n) || (!Date1904 && n == 60)) return null;
        var epoch = Date1904 ? new DateTimeOffset(1904, 1, 1, 0, 0, 0, TimeSpan.Zero) :
            new DateTimeOffset(1899, 12, n < 60 ? 31 : 30, 0, 0, 0, TimeSpan.Zero);
        return n <= (DateTimeOffset.MaxValue - epoch).Days ? epoch.AddDays((int)n) : null;
    }

    internal static void CheckHeaders(string[] headers)
    {
        if (headers.Length == 0 || headers.Any(string.IsNullOrWhiteSpace) ||
            headers.Distinct(StringComparer.Ordinal).Count() != headers.Length)
            throw new InvalidDataException("Missing or duplicate column heading.");
    }
}

internal sealed class DataCsvReader : IDisposable
{
    private readonly StreamReader reader;
    private readonly string source;
    private readonly int batchSize;
    private long line = 1;
    private long record;
    internal string[] Headers { get; }

    internal DataCsvReader(string path, int batchSize)
    {
        if (batchSize <= 0) throw new ArgumentOutOfRangeException(nameof(batchSize));
        this.batchSize = batchSize;
        source = path;
        reader = new StreamReader(path, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
        try
        {
            if (reader.Peek() == '\uFEFF') reader.Read();
            Headers = ReadFields(out _) ?? [];
            DataCell.CheckHeaders(Headers);
            if ((long)Headers.Length * batchSize > BasicArray.MaxLength)
                throw new InvalidDataException("CSV batch exceeds the field limit.");
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    public void Dispose() => reader.Dispose();

    internal DataCell[]? ReadRow()
    {
        long first = line;
        var fields = ReadFields(out long last, Headers.Length);
        if (fields is null) return null;
        if (fields.Length != Headers.Length)
            throw new InvalidDataException($"CSV width differs from header on line {first}.");
        record++;
        var row = new DataCell[fields.Length];
        for (int i = 0; i < row.Length; i++)
            row[i] = new(source, "", record, first, last, "", Headers[i], DataCellKind.Text, fields[i], false);
        return row;
    }

    internal List<DataCell[]>? ReadBatch()
    {
        var rows = new List<DataCell[]>();
        while (rows.Count < batchSize && ReadRow() is { } row) rows.Add(row);
        return rows.Count == 0 ? null : rows;
    }

    private string[]? ReadFields(out long last, int width = BasicArray.MaxLength)
    {
        last = line;
        if (reader.Peek() < 0) return null;
        long first = line;
        var fields = new List<string>();
        var field = new StringBuilder();
        bool quoted = false, closed = false;
        int characters = 0;
        while (true)
        {
            int ch = reader.Read();
            if (++characters > 16 * 1024 * 1024 || fields.Count >= BasicArray.MaxLength)
                throw new InvalidDataException($"CSV record too large at line {first}.");
            if (quoted)
            {
                if (ch == -1) throw new InvalidDataException($"unterminated_quote at line {first}.");
                if (ch == '"')
                {
                    if (reader.Peek() == '"') field.Append((char)reader.Read());
                    else { quoted = false; closed = true; }
                }
                else
                {
                    if (ch == '\n') line++;
                    field.Append((char)ch);
                }
                continue;
            }
            if (ch is ',' or '\n' or '\r' or -1)
            {
                fields.Add(field.ToString());
                field.Clear();
                closed = false;
                if (ch == ',')
                {
                    if (fields.Count >= width)
                        throw new InvalidDataException($"CSV width exceeds {width} fields on line {first}.");
                    continue;
                }
                if (ch == '\r' && reader.Read() != '\n')
                    throw new InvalidDataException($"Expected LF at line {line}.");
                last = line;
                if (ch != -1) line++;
                return fields.ToArray();
            }
            if (closed || (ch == '"' && field.Length > 0))
                throw new InvalidDataException($"Invalid CSV quoting on line {line}.");
            if (ch == '"') quoted = true;
            else field.Append((char)ch);
        }
    }
}

// The reader is owned by this cursor, never by an individual snapshot. Closing
// one alias closes the cursor for all aliases. EOF is repeatable until Close.
internal sealed class DataCursor : IDisposable
{
    private readonly object gate = new();
    private readonly string path;
    private DataCsvReader? input;
    private bool closed;

    internal DataCursor(string path, long batchSize, SourceSpan span)
    {
        if (batchSize is < 1 or > BasicArray.MaxLength)
            throw new BasicException(span, $"CSV batch size must be between 1 and {BasicArray.MaxLength}.");
        this.path = path;
        try { input = new DataCsvReader(path, (int)batchSize); }
        catch (Exception error) when (IsReaderError(error)) { throw Failure(span, error); }
    }

    internal DataSnapshot? ReadBatch(SourceSpan span)
    {
        lock (gate)
        {
            if (closed) throw new BasicException(span, $"{path}: CSV reader is closed.");
            if (input is null) return null;
            try
            {
                if (input.ReadBatch() is { } rows)
                    return DataSnapshot.FromSource(input.Headers, rows);
                input.Dispose();
                input = null;
                return null;
            }
            catch (Exception error) when (IsReaderError(error))
            {
                // A malformed record may already have consumed part of the next
                // batch. Never allow a retry to treat the remaining tail as EOF.
                Close();
                throw Failure(span, error);
            }
        }
    }

    private static bool IsReaderError(Exception error) => error is
        InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private BasicException Failure(SourceSpan span, Exception error) =>
        new(span, $"{path}: {(error is DecoderFallbackException ? "Invalid UTF-8." : error.Message)}");

    internal void Close()
    {
        lock (gate)
        {
            closed = true;
            input?.Dispose();
            input = null;
        }
    }

    public void Dispose() => Close();
}

#if !GEOBASIC_BROWSER
internal sealed record DataWorksheet(string[] Headers, IReadOnlyList<DataCell[]> Rows)
{
    internal static DataWorksheet Read(string path, string name, int headerRow)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (headerRow < 1) throw new ArgumentOutOfRangeException(nameof(headerRow));
        using var archive = ZipFile.OpenRead(path);
        var reader = new SpreadsheetWorkbookReader(archive);
        var sheet = reader.ReadXlsx(name).SingleOrDefault() ??
            throw new InvalidDataException($"No worksheet named '{name}'.");
        var cells = sheet.Cells.ToDictionary(c => (c.Row, c.Column), c => c.Value);
        // A cached value within an array formula also derives from a formula.
        foreach (var (range, formula) in sheet.ArrayFormulas)
            for (int r = range.FirstRow; r <= range.LastRow; r++)
                for (int c = range.FirstColumn; c <= range.LastColumn; c++)
                    cells[(r, c)] = new SpreadsheetValue(new DatabaseValue(null), "Null", formula);

        var titles = cells.Where(x => x.Key.Row == headerRow).OrderBy(x => x.Key.Column).ToArray();
        var headers = new string[titles.Length];
        for (int i = 0; i < titles.Length; i++)
        {
            var (position, title) = titles[i];
            if (position.Column != i + 1 || title.Formula != null || title.Kind != "String")
                throw new InvalidDataException("Expected contiguous text headings.");
            headers[i] = (string)title.Value.Value!;
        }
        DataCell.CheckHeaders(headers);
        var rows = new List<DataCell[]>();
        foreach (var group in cells.Where(c => c.Key.Row > headerRow).GroupBy(c => c.Key.Row).OrderBy(g => g.Key))
        {
            if (group.Any(x => x.Key.Column > headers.Length))
                throw new InvalidDataException($"Cell beyond header width on row {group.Key}.");
            if ((long)(rows.Count + 1) * headers.Length > BasicArray.MaxLength)
                throw new InvalidDataException("Worksheet snapshot exceeds the field limit.");
            var row = new DataCell[headers.Length];
            for (int i = 0; i < headers.Length; i++)
            {
                int r = group.Key;
                cells.TryGetValue((r, i + 1), out var item);
                var kind = item?.Formula != null ? DataCellKind.Formula : item?.Kind switch
                {
                    null or "Null" => DataCellKind.Missing,
                    "String" => DataCellKind.Text,
                    "Number" => DataCellKind.Number,
                    "Boolean" => DataCellKind.Boolean,
                    "DateTime" => DataCellKind.Date,
                    "Error" => DataCellKind.Error,
                    _ => throw new InvalidDataException("Unknown spreadsheet cell type.")
                };
                string raw = item?.Formula ?? item?.Value.Value as string ?? "";
                row[i] = new(path, name, rows.Count + 1, r, r, SpreadsheetCoordinates.Address(r, i + 1),
                    headers[i], kind, raw, reader.Date1904);
            }
            rows.Add(row);
        }
        return new DataWorksheet(headers, rows);
    }
}
#endif
