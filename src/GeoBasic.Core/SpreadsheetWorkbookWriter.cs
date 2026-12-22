using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace GeoBasic.Core;

/// <summary>Writes a candidate workbook package without replacing the source file.</summary>
internal static partial class SpreadsheetWorkbookWriter
{
    private static readonly XNamespace RelationshipsNamespace = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace ContentTypesNamespace = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly XNamespace Office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    private static readonly XNamespace Table = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
    private static readonly XNamespace Text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    private static readonly XNamespace CalcExt = SpreadsheetWorkbookReader.OdfCalcExt;
    private static readonly XNamespace ExplicitNull = SpreadsheetWorkbookReader.ExplicitNullNamespace;
    private const int MaxCells = 500_000;
    private const int MaxText = 1_048_576;

    private sealed record Change(int Row, int Column, SpreadsheetValue? Before, SpreadsheetValue? After);

    internal static void Write(string originalPath, string destinationPath, IReadOnlyList<SpreadsheetSheet> previous,
        IReadOnlyList<SpreadsheetSheet> current)
    {
        string extension = Path.GetExtension(originalPath).ToLowerInvariant();
        if (extension is not (".xlsx" or ".ods"))
            throw new InvalidOperationException("The spreadsheet writer requires XLSX or ODS.");
        if (previous.Count != current.Count || !previous.Select(sheet => sheet.Name).SequenceEqual(current.Select(sheet => sheet.Name)))
            throw new InvalidOperationException("Spreadsheet writes cannot add, remove or rename worksheets.");

        long textCharacters = 0;
        int cellCount = 0;
        var changes = new Dictionary<string, Change[]>(StringComparer.Ordinal);
        foreach (var (before, after) in previous.Zip(current))
        {
            var originals = before.Cells.ToDictionary(cell => (cell.Row, cell.Column), cell => cell.Value);
            var updated = after.Cells.ToDictionary(cell => (cell.Row, cell.Column), cell => cell.Value);
            foreach (var cell in after.Cells)
            {
                cellCount++;
                textCharacters += (cell.Value.Value.Value as string)?.Length ?? 0;
                textCharacters += cell.Value.Formula?.Length ?? 0;
            }
            if (cellCount > MaxCells || textCharacters > 32L * 1024 * 1024)
                throw new InvalidOperationException("Spreadsheet writes exceed the workbook cell or text limit.");
            var edits = originals.Keys.Union(updated.Keys)
                .Select(key => new Change(key.Row, key.Column, originals.GetValueOrDefault(key), updated.GetValueOrDefault(key)))
                .Where(change => !Same(change.Before, change.After))
                .OrderBy(change => change.Row).ThenBy(change => change.Column).ToArray();
            // An existing native value can use representations our writer
            // cannot recreate. Leave untouched cells intact instead of
            // unnecessarily rejecting an edit elsewhere in the workbook.
            foreach (var edit in edits)
                if (edit.After is not null)
                    ValidateCell(new SpreadsheetCell(edit.Row, edit.Column, edit.After), extension);
            if (edits.Length > 0) changes.Add(after.Name, edits);
        }

        using var source = new FileStream(originalPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var archive = new ZipArchive(source, ZipArchiveMode.Read);
        if (archive.Entries.Select(entry => entry.FullName).Distinct(StringComparer.Ordinal).Count() != archive.Entries.Count)
            throw new InvalidOperationException("A workbook package contains duplicate entries.");
        if (changes.Count > 0 && archive.Entries.Any(entry =>
            entry.FullName.StartsWith("_xmlsignatures/", StringComparison.OrdinalIgnoreCase) ||
            entry.FullName.Equals("META-INF/documentsignatures.xml", StringComparison.OrdinalIgnoreCase) ||
            entry.FullName.Equals("META-INF/macrosignatures.xml", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("A signed workbook cannot be modified without invalidating its signature.");

        var reader = new SpreadsheetWorkbookReader(archive);
        var replacements = new Dictionary<string, XDocument>(StringComparer.Ordinal);
        var removed = new HashSet<string>(StringComparer.Ordinal);
        if (changes.Count > 0)
        {
            if (extension == ".xlsx") UpdateXlsx(reader, changes, replacements, removed);
            else UpdateOds(reader, changes, replacements);
        }

        using var output = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var candidate = new ZipArchive(output, ZipArchiveMode.Create);
        // ODS requires the mimetype entry to be first and uncompressed.
        var ordered = extension == ".ods" ? archive.Entries.OrderBy(entry => entry.FullName != "mimetype") : archive.Entries.AsEnumerable();
        foreach (var entry in ordered)
        {
            if (removed.Contains(entry.FullName)) continue;
            var destination = candidate.CreateEntry(entry.FullName,
                extension == ".ods" && entry.FullName == "mimetype" ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
            destination.LastWriteTime = entry.LastWriteTime;
            destination.ExternalAttributes = entry.ExternalAttributes;
            using var stream = destination.Open();
            if (replacements.TryGetValue(entry.FullName, out var xml))
            {
                using var writer = XmlWriter.Create(stream, new XmlWriterSettings
                {
                    Encoding = new System.Text.UTF8Encoding(false),
                    Indent = false,
                    NewLineHandling = NewLineHandling.Entitize,
                    CloseOutput = false
                });
                xml.Save(writer);
            }
            else
            {
                using var original = entry.Open();
                original.CopyTo(stream);
            }
        }
    }

    private static bool Same(SpreadsheetValue? left, SpreadsheetValue? right) =>
        left is null ? right is null : right is not null && left.Kind == right.Kind &&
        left.Formula == right.Formula && Equals(left.Value.Value, right.Value.Value);

    private static void ValidateCell(SpreadsheetCell cell, string extension)
    {
        if (cell.Row is < 1 or > SpreadsheetCoordinates.MaxRows || cell.Column is < 1 or > SpreadsheetCoordinates.MaxColumns)
            throw new InvalidOperationException("A written cell is outside the spreadsheet coordinate limits.");
        if (cell.Value.Value.Value is string text)
        {
            if (text.Length > (extension == ".xlsx" ? 32_767 : MaxText))
                throw new InvalidOperationException("The cell text exceeds the spreadsheet format's supported length.");
            XmlConvert.VerifyXmlChars(text);
        }
        if (cell.Value.Formula is string formula)
        {
            if (formula.Length > (extension == ".xlsx" ? 8_192 : MaxText) || string.IsNullOrWhiteSpace(formula))
                throw new InvalidOperationException("A written formula is empty or exceeds the spreadsheet length limit.");
            XmlConvert.VerifyXmlChars(formula);
        }
        if (cell.Value.Value.Value is byte[])
            throw new InvalidOperationException("Spreadsheet cells cannot store binary database values.");
        if (extension == ".xlsx" && cell.Value.Kind == "Duration")
            throw new InvalidOperationException("XLSX has no native duration cell type. Store the duration as text or a number.");
    }

    private static string FormatScalar(SpreadsheetValue value) => value.Value.Value switch
    {
        null => "",
        long integer => integer.ToString(CultureInfo.InvariantCulture),
        double number => FormatDouble(number),
        bool boolean => boolean ? "true" : "false",
        DateTimeOffset date => date.ToString("O", CultureInfo.InvariantCulture),
        TimeSpan duration => XmlConvert.ToString(duration),
        string text => text,
        _ => throw new InvalidOperationException("Unsupported spreadsheet scalar.")
    };

    private static string FormatDouble(double number)
    {
        string text = number.ToString("R", CultureInfo.InvariantCulture);
        // Preserve the distinction between integers and integral doubles.
        return text.Contains('.') || text.Contains('E') || text.Contains('e') ? text : text + ".0";
    }
}
