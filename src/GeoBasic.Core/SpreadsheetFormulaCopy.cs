using System.Globalization;
using System.Text.RegularExpressions;

namespace GeoBasic.Core;

internal readonly record struct SpreadsheetRange(int FirstRow, int FirstColumn, int LastRow, int LastColumn)
{
    internal const int MaxArrayCells = 100_000;
    internal long Area => (long)(LastRow - FirstRow + 1) * (LastColumn - FirstColumn + 1);
    internal string Address => FirstRow == LastRow && FirstColumn == LastColumn
        ? SpreadsheetCoordinates.Address(FirstRow, FirstColumn)
        : SpreadsheetCoordinates.Address(FirstRow, FirstColumn) + ":" + SpreadsheetCoordinates.Address(LastRow, LastColumn);
    internal bool Contains(int row, int column) =>
        row >= FirstRow && row <= LastRow && column >= FirstColumn && column <= LastColumn;
    internal bool Overlaps(SpreadsheetRange other) => FirstRow <= other.LastRow && LastRow >= other.FirstRow &&
        FirstColumn <= other.LastColumn && LastColumn >= other.FirstColumn;

    internal void Validate()
    {
        if (FirstRow < 1 || FirstColumn < 1 || LastRow < FirstRow || LastColumn < FirstColumn ||
            LastRow > SpreadsheetCoordinates.MaxRows || LastColumn > SpreadsheetCoordinates.MaxColumns)
            throw new InvalidOperationException("Invalid spreadsheet range.");
    }

    internal static SpreadsheetRange Parse(string address)
    {
        var parts = address.Split(':');
        if (parts.Length > 2) throw new InvalidOperationException($"Invalid spreadsheet range '{address}'.");
        var first = ParseCoordinate(parts[0]);
        var last = parts.Length == 1 ? first : ParseCoordinate(parts[1]);
        var range = new SpreadsheetRange(first.Row, first.Column, last.Row, last.Column);
        range.Validate();
        return range;
    }

    private static (int Row, int Column) ParseCoordinate(string component)
    {
        string address = component.Trim();
        if (!Regex.IsMatch(address, @"^\$?[A-Za-z]{1,3}\$?[0-9]{1,7}$", RegexOptions.CultureInvariant))
            throw new InvalidOperationException($"Invalid spreadsheet cell address '{component}'.");
        return SpreadsheetCoordinates.ParseAddress(address.Replace("$", "", StringComparison.Ordinal));
    }
}

internal sealed record SpreadsheetArrayFormula(SpreadsheetRange Range, string Formula);

/// <summary>Copies Excel A1 and OpenFormula references relative to the source cell.</summary>
internal static class SpreadsheetFormulaCopy
{
    private const string Cell = @"\$?[A-Za-z]{1,3}\$?[0-9]{1,7}";
    private const string Sheet = @"(?:'(?:[^']|'')+'|[\p{L}\p{N}_.]+)!";
    private static readonly Regex Tokens = new(
        @"(?<text>""(?:[^""]|"""")*"")|(?<odf>\[(?:'[^']*(?:''[^']*)*'|[^\]'])*\])|" +
        @"(?<![\p{L}\p{N}_.$])(?<sheet1>" + Sheet + @")?(?<cell1>" + Cell +
        @")(?:(?<separator>\s*:\s*)(?<sheet2>" + Sheet + @")?(?<cell2>" + Cell +
        @"))?(?![\p{L}\p{N}_.$]|\s*\()|(?<quoted>'(?:[^']|'')*')",
        RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex OpenFormulaRange = new(
        @"^(?<sheet1>\$?(?:'(?:[^']|'')+'|[^:.'\]]*)\.)(?<cell1>" + Cell +
        @")(?:(?<separator>:)(?<sheet2>\$?(?:'(?:[^']|'')+'|[^:.'\]]*)\.)(?<cell2>" + Cell + @"))?$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex Address = new(@"^(?<absColumn>\$?)(?<column>[A-Za-z]{1,3})(?<absRow>\$?)(?<row>[0-9]{1,7})$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    internal static string Translate(string formula, int rowDelta, int columnDelta)
    {
        if (rowDelta == 0 && columnDelta == 0) return formula;
        return Tokens.Replace(formula, match =>
        {
            if (match.Groups["text"].Success || match.Groups["quoted"].Success) return match.Value;
            if (match.Groups["odf"].Success)
            {
                var reference = OpenFormulaRange.Match(match.Value[1..^1]);
                if (!reference.Success) return match.Value;
                var translated = ShiftRange(reference, rowDelta, columnDelta);
                return translated == "#REF!" ? translated : "[" + translated + "]";
            }
            return ShiftRange(match, rowDelta, columnDelta);
        });
    }

    private static string ShiftRange(Match match, int rowDelta, int columnDelta)
    {
        string? first = ShiftAddress(match.Groups["cell1"].Value, rowDelta, columnDelta);
        if (first is null) return "#REF!";
        string result = match.Groups["sheet1"].Value + first;
        if (!match.Groups["cell2"].Success) return result;
        string? second = ShiftAddress(match.Groups["cell2"].Value, rowDelta, columnDelta);
        return second is null ? "#REF!" : result + match.Groups["separator"].Value + match.Groups["sheet2"].Value + second;
    }

    private static string? ShiftAddress(string source, int rowDelta, int columnDelta)
    {
        var match = Address.Match(source);
        string letters = match.Groups["column"].Value;
        int column;
        try { column = SpreadsheetCoordinates.ColumnNumber(letters); }
        catch (InvalidOperationException) { return source; } // May be a named range rather than a reference.
        if (!int.TryParse(match.Groups["row"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int row) ||
            row is < 1 or > SpreadsheetCoordinates.MaxRows) return source;
        bool absoluteRow = match.Groups["absRow"].Value.Length != 0;
        bool absoluteColumn = match.Groups["absColumn"].Value.Length != 0;
        long targetRow = row + (absoluteRow ? 0L : rowDelta), targetColumn = column + (absoluteColumn ? 0L : columnDelta);
        if (targetRow is < 1 or > SpreadsheetCoordinates.MaxRows || targetColumn is < 1 or > SpreadsheetCoordinates.MaxColumns)
            return null;
        string name = SpreadsheetCoordinates.ColumnName((int)targetColumn);
        if (letters.All(char.IsLower)) name = name.ToLowerInvariant();
        return (absoluteColumn ? "$" : "") + name + (absoluteRow ? "$" : "") + targetRow.ToString(CultureInfo.InvariantCulture);
    }
}
