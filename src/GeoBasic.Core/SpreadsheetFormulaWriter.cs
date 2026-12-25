using System.Text.RegularExpressions;

namespace GeoBasic.Core;

internal static partial class SpreadsheetWorkbookWriter
{
    private const string AddressPattern = @"\$?[A-Za-z]{1,3}\$?[0-9]{1,7}";
    private const string SheetPattern = @"(?:'(?:[^']|'')+'|[\p{L}\p{N}_.]+)!";
    private static readonly Regex ExcelFormulaTokens = new(
        @"""(?:[^""]|"""")*""|\[[^\]]+\]|" +
        @"(?<![\p{L}\p{N}_.])(?<sheet>" + SheetPattern + @")?(?<first>" + AddressPattern +
        @")(?::(?<lastSheet>" + SheetPattern + @")?(?<last>" + AddressPattern + @"))?(?![\p{L}\p{N}_.]|\s*\()",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

    private static readonly Regex OdfFormulaTokens = new(@"""(?:[^""]|"""")*""|\[(?<address>[^\]]+)\]",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    private static readonly Regex ExcelSeparators = new(@"""(?:[^""]|"""")*""|\{[^}]*\}|;",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

    private static readonly Regex PrefixedFunctions = new(
        @"""(?:[^""]|"""")*""|'(?:[^']|'')*'|(?<![\p{L}\p{N}_.])(?:_xlfn\.|COM\.MICROSOFT\.)?(?<name>XLOOKUP|SEQUENCE|CONCAT)(?=\s*\()",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));

    // Formula bodies in XLSX omit the leading '='; ODF uses OpenFormula
    // references and function separators. Existing native formula XML is
    // retained when just its calculated result changes.
    // Functions newer than the file formats are stored under each format's reserved name.
    internal static string NormalizeFormula(string formula, bool ods) =>
        PrefixedFunctions.Replace(ConvertFormula(formula, ods), match => !match.Groups["name"].Success ? match.Value :
            (ods ? "COM.MICROSOFT." : "_xlfn.") + match.Groups["name"].Value.ToUpperInvariant());

    private static string ConvertFormula(string formula, bool ods)
    {
        if (string.IsNullOrWhiteSpace(formula))
            throw new InvalidOperationException("A spreadsheet formula cannot be empty.");
        string trimmed = formula.Trim();
        int prefix = trimmed.IndexOf(":=", StringComparison.Ordinal);
        bool isOdf = prefix > 0 && (trimmed[..prefix].Equals("of", StringComparison.OrdinalIgnoreCase) ||
            trimmed[..prefix].Equals("oooc", StringComparison.OrdinalIgnoreCase));
        string body = isOdf ? trimmed[(prefix + 2)..] : trimmed.StartsWith("=") ? trimmed[1..] : trimmed;
        if (string.IsNullOrWhiteSpace(body)) throw new InvalidOperationException("A spreadsheet formula cannot be empty.");
        if (ods)
        {
            if (isOdf) return trimmed;
            return "of:=" + ExcelFormulaTokens.Replace(ConvertSeparators(body, true), match =>
            {
                if (match.Value.StartsWith('"')) return match.Value;
                if (match.Value.StartsWith('['))
                {
                    // Do not mistake external/structured Excel references for
                    // already-native OpenFormula addresses.
                    ExcelReference(match.Value[1..^1]);
                    return match.Value;
                }
                string first = OdfReference(match.Groups["sheet"].Value, match.Groups["first"].Value);
                return !match.Groups["last"].Success ? "[" + first + "]" :
                    "[" + first + ":" + OdfReference(match.Groups["lastSheet"].Value, match.Groups["last"].Value) + "]";
            });
        }
        if (!isOdf && !body.Contains("[.", StringComparison.Ordinal) && !body.Contains("[$", StringComparison.Ordinal) &&
            !body.Contains("['", StringComparison.Ordinal))
            return ExcelSeparators.Replace(body, match => match.Value == ";" ? "," : match.Value);
        return OdfFormulaTokens.Replace(ConvertSeparators(body, false), match =>
        {
            if (match.Value.StartsWith('"')) return match.Value;
            return ExcelReference(match.Groups["address"].Value);
        });
    }

    private static string ConvertSeparators(string formula, bool toOdf)
    {
        // Excel uses comma/semicolon for matrix columns/rows. OpenFormula uses
        // semicolon/pipe. Both formats may also have function separators.
        var result = new System.Text.StringBuilder(formula.Length);
        char quote = '\0';
        int brackets = 0, braces = 0;
        foreach (char character in formula)
        {
            if (quote != '\0')
            {
                result.Append(character);
                if (character == quote) quote = '\0';
            }
            else if (character is '"' or '\'')
            {
                quote = character;
                result.Append(character);
            }
            else if (character == '[') { brackets++; result.Append(character); }
            else if (character == ']') { brackets--; result.Append(character); }
            else if (brackets > 0) result.Append(character);
            else if (character == '{') { braces++; result.Append(character); }
            else if (character == '}') { braces--; result.Append(character); }
            else if (toOdf && character == ',') result.Append(';');
            else if (toOdf && braces > 0 && character == ';') result.Append('|');
            else if (!toOdf && character == ';') result.Append(',');
            else if (!toOdf && braces > 0 && character == '|') result.Append(';');
            else result.Append(character);
        }
        return result.ToString();
    }

    private static string OdfReference(string sheet, string address)
    {
        SpreadsheetCoordinates.ParseAddress(address.Replace("$", "", StringComparison.Ordinal));
        address = address.ToUpperInvariant();
        if (sheet.Length == 0) return "." + address;
        string name = sheet[..^1];
        if (!name.StartsWith('\'') && name.Any(character => char.IsWhiteSpace(character) || character is '.' or '#' or '$' or ']'))
            name = "'" + name.Replace("'", "''", StringComparison.Ordinal) + "'";
        return "$" + name + "." + address;
    }

    private static string ExcelReference(string reference)
    {
        bool quoted = false;
        int start = 0;
        var components = new List<(string Sheet, string Address)>();
        for (int i = 0; i < reference.Length; i++)
        {
            if (reference[i] == '\'')
            {
                if (quoted && i + 1 < reference.Length && reference[i + 1] == '\'') i++;
                else quoted = !quoted;
            }
            else if (reference[i] == ':' && !quoted)
            {
                components.Add(ExcelReferenceComponent(reference[start..i]));
                start = i + 1;
            }
        }
        components.Add(ExcelReferenceComponent(reference[start..]));
        if (components.Count > 2 || quoted)
            throw new InvalidOperationException("Unsupported OpenDocument formula reference.");
        var first = components[0];
        string prefix = first.Sheet.Length == 0 ? "" : QuoteExcelSheet(first.Sheet) + "!";
        if (components.Count == 1) return prefix + first.Address;
        var last = components[1];
        if (last.Sheet.Length > 0 && !first.Sheet.Equals(last.Sheet, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A range spanning different worksheets is unsupported.");
        // OpenFormula's omitted second SheetLocator inherits the first one.
        return prefix + first.Address + ":" + last.Address;
    }

    private static (string Sheet, string Address) ExcelReferenceComponent(string component)
    {
        int separator = component.LastIndexOf('.');
        if (separator < 0)
            throw new InvalidOperationException("Unsupported OpenDocument formula reference.");
        string address = component[(separator + 1)..];
        SpreadsheetCoordinates.ParseAddress(address.Replace("$", "", StringComparison.Ordinal));
        string sheet = component[..separator].TrimStart('$');
        if (sheet.StartsWith('\'') && sheet.EndsWith('\''))
            sheet = sheet[1..^1].Replace("''", "'", StringComparison.Ordinal);
        return (sheet, address.ToUpperInvariant());
    }

    private static string QuoteExcelSheet(string sheet) =>
        "'" + sheet.Replace("'", "''", StringComparison.Ordinal) + "'";
}
