using System.Globalization;

namespace GeoBasic.Core;

/// <summary>Conditional aggregates and table lookups for the workbook formula evaluator.</summary>
internal static partial class SpreadsheetFormulaEvaluator
{
    private const int MaxWildcardPattern = 255;

    /// <summary>
    /// A SUMIF-style criterion: a value to equal, or text holding an optional comparison operator and operand.
    /// </summary>
    private sealed class Criterion
    {
        private readonly string op = "=";
        private readonly object? operand;
        private readonly bool wildcard;
        private readonly bool acceptsEmptyText;

        internal Criterion(object? value)
        {
            if (value is not string text)
            {
                operand = value ?? 0L;
                return;
            }
            string? prefix = new[] { "<=", ">=", "<>", "=", "<", ">" }.FirstOrDefault(item => text.StartsWith(item, StringComparison.Ordinal));
            string rest = text[(prefix?.Length ?? 0)..];
            op = prefix ?? "=";
            if (rest.Length == 0 && op is "=" or "<>")
            {
                // A null operand selects blank cells. Only a criterion without
                // an operator also treats empty text as blank.
                acceptsEmptyText = prefix is null;
                return;
            }
            if (TryNumber(rest, out double number)) operand = Normalize(number);
            else if (bool.TryParse(rest, out bool flag)) operand = flag;
            else if (ErrorCodes.FirstOrDefault(code => code.Equals(rest, StringComparison.OrdinalIgnoreCase)) is { } error)
                operand = new FormulaError(error);
            else
            {
                operand = rest;
                wildcard = op is "=" or "<>" && IsWildcard(rest);
            }
        }

        internal bool Matches(object? cell)
        {
            if (op == "=") return EqualTo(cell);
            if (op == "<>") return !EqualTo(cell);
            if (cell is null or FormulaError || operand is null or FormulaError || !SameType(cell, operand)) return false;
            int compare = Compare(cell, operand);
            return op switch { "<" => compare < 0, "<=" => compare <= 0, ">" => compare > 0, _ => compare >= 0 };
        }

        private bool EqualTo(object? cell)
        {
            if (operand is null) return cell is null || acceptsEmptyText && cell is "";
            if (cell is FormulaError found) return operand is FormulaError expected && found.Code == expected.Code;
            if (cell is null || operand is FormulaError) return false;
            // Numbers stored as text satisfy a numeric criterion, as in Excel.
            if (operand is long or double && cell is string text) return TryNumber(text, out double number) && number == Number(operand);
            return ValuesMatch(cell, operand, wildcard);
        }
    }

    private static bool TryNumber(string text, out double number) =>
        double.TryParse(text, NumberStyles.Float, Invariant, out number) && double.IsFinite(number);

    private static bool SameType(object left, object right) =>
        left is string ? right is string : left is bool ? right is bool : right is long or double;

    private static bool ValuesMatch(object cell, object expected, bool wildcard) => SameType(cell, expected) &&
        (wildcard ? WildcardMatch((string)cell, (string)expected) : Compare(cell, expected) == 0);

    private static bool IsWildcard(string pattern)
    {
        if (pattern.IndexOfAny(['*', '?', '~']) < 0) return false;
        return pattern.Length <= MaxWildcardPattern ? true : throw InvalidValue();
    }

    // Matches the whole text without regard to case. '~' makes a following
    // '*', '?' or '~' literal. Only the latest '*' can need to be retried.
    private static bool WildcardMatch(string text, string pattern)
    {
        int t = 0, p = 0, retryPattern = -1, retryText = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && pattern[p] == '*')
            {
                retryPattern = ++p;
                retryText = t;
                continue;
            }
            if (p < pattern.Length)
            {
                bool escaped = pattern[p] == '~' && p + 1 < pattern.Length && pattern[p + 1] is '*' or '?' or '~';
                char expected = pattern[escaped ? p + 1 : p];
                if (!escaped && expected == '?' || char.ToUpperInvariant(expected) == char.ToUpperInvariant(text[t]))
                {
                    p += escaped ? 2 : 1;
                    t++;
                    continue;
                }
            }
            if (retryPattern < 0) return false;
            p = retryPattern;
            t = ++retryText;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }

    private sealed partial class Workbook
    {
        /// <summary>A referenced rectangle, or the values of a calculated matrix.</summary>
        private readonly record struct Area(int Sheet, int Row, int Column, int Rows, int Columns, Matrix? Values = null)
        {
            internal int Length => Rows * Columns;
            internal bool SameShape(Area other) => Rows == other.Rows && Columns == other.Columns;
        }

        private Area ResolveArea(Expr expression, int sheet, int depth)
        {
            if (expression is Reference cell) return new(SheetIndex(cell.Sheet, sheet), cell.Row, cell.Column, 1, 1);
            if (expression is Range range)
            {
                int index = SheetIndex(range.Start.Sheet, sheet);
                if (SheetIndex(range.End.Sheet ?? range.Start.Sheet, sheet) != index) throw InvalidReference();
                int rows = Math.Abs(range.End.Row - range.Start.Row) + 1, columns = Math.Abs(range.End.Column - range.Start.Column) + 1;
                Matrix.CheckedLength(rows, columns);
                return new(index, Math.Min(range.Start.Row, range.End.Row), Math.Min(range.Start.Column, range.End.Column), rows, columns);
            }
            var values = Matrix.From(Evaluate(expression, sheet, depth + 1, true));
            return new(0, 0, 0, values.Rows, values.Columns, values);
        }

        private Matrix ReadArea(Area area, int depth) => area.Values ?? ReadPart(area, 0, 0, area.Rows, area.Columns, depth);

        private Matrix ReadPart(Area area, int firstRow, int firstColumn, int rows, int columns, int depth)
        {
            var result = new Matrix(rows, columns);
            for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
            {
                if (area.Values is { } values)
                {
                    result[row, column] = values[firstRow + row, firstColumn + column];
                    continue;
                }
                var cell = ReadCell(area.Sheet, area.Row + firstRow + row, area.Column + firstColumn + column, depth);
                result[row, column] = cell.Kind == "Error" ? new FormulaError(cell.Value.Value as string ?? "#VALUE!") : cell.Value.Value;
            }
            return result;
        }

        // SUMIF, SUMIFS, COUNTIF, COUNTIFS, AVERAGEIF and AVERAGEIFS.
        private object ConditionalAggregate(string name, IReadOnlyList<Expr> args, int sheet, int depth, bool matrix)
        {
            bool plural = name.EndsWith('S');
            string aggregate = name[..name.IndexOf("IF", StringComparison.Ordinal)];
            bool counts = aggregate == "COUNT";
            // The plural forms put the aggregated range before the criteria pairs.
            int firstPair = plural && !counts ? 1 : 0;
            int pairs = plural ? (args.Count - firstPair) / 2 : 1;
            if (plural ? pairs < 1 || (args.Count - firstPair) % 2 != 0 : args.Count < 2 || args.Count > (counts ? 2 : 3))
                throw InvalidValue();

            var areas = new Area[pairs];
            var criteria = new Matrix[pairs];
            bool array = false;
            int rows = 1, columns = 1;
            for (int i = 0; i < pairs; i++)
            {
                areas[i] = ResolveArea(args[firstPair + 2 * i], sheet, depth);
                if (!areas[i].SameShape(areas[0])) throw InvalidValue();
                object? criterion = Evaluate(args[firstPair + 2 * i + 1], sheet, depth + 1, matrix);
                array |= criterion is Matrix;
                criteria[i] = Matrix.From(criterion);
                rows = Math.Max(rows, criteria[i].Rows);
                columns = Math.Max(columns, criteria[i].Columns);
            }
            if (criteria.Any(item => item.Rows != 1 && item.Rows != rows || item.Columns != 1 && item.Columns != columns)) throw InvalidValue();

            Area? target = counts ? null : plural ? ResolveArea(args[0], sheet, depth) :
                args.Count == 3 ? ResolveArea(args[2], sheet, depth) : null;
            if (target is { } given && !given.SameShape(areas[0]))
            {
                // SUMIF and AVERAGEIF take only the top-left cell from a reference.
                if (plural || given.Values is not null) throw InvalidValue();
                if (given.Row + areas[0].Rows - 1 > SpreadsheetCoordinates.MaxRows ||
                    given.Column + areas[0].Columns - 1 > SpreadsheetCoordinates.MaxColumns) throw InvalidReference();
                target = given with { Rows = areas[0].Rows, Columns = areas[0].Columns };
            }

            // Reading the ranges pays for one pass. Array criteria repeat it.
            Spend(((long)Matrix.CheckedLength(rows, columns) - 1) * areas[0].Length * pairs);
            var tested = areas.Select(area => ReadArea(area, depth)).ToArray();
            var values = target is { } resolved ? ReadArea(resolved, depth) : tested[0];

            object Calculate(int row, int column)
            {
                var tests = criteria.Select(item => new Criterion(RequireScalar(
                    item[item.Rows == 1 ? 0 : row, item.Columns == 1 ? 0 : column]))).ToArray();
                bool Selected(int index)
                {
                    for (int i = 0; i < tests.Length; i++)
                        if (!tests[i].Matches(tested[i].GetValue(index))) return false;
                    return true;
                }
                var selected = Enumerable.Range(0, values.Length).Where(Selected);
                return counts ? (long)selected.Count() : Aggregate(aggregate, selected.Select(index => (Result(values.GetValue(index)), false)));
            }

            if (!array) return Calculate(0, 0);
            var result = new Matrix(rows, columns);
            for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
                result[row, column] = Safe(() => Calculate(row, column));
            return result;
        }

        private object? VLookup(IReadOnlyList<Expr> args, int sheet, int depth, bool matrix)
        {
            if (args.Count is < 3 or > 4) throw InvalidValue();
            object? search = Evaluate(args[0], sheet, depth + 1, matrix);
            object? position = Evaluate(args[2], sheet, depth + 1, matrix);
            bool approximate = args.Count == 3 ||
                args[3] is not Omitted && Boolean(RequireScalar(Evaluate(args[3], sheet, depth + 1, matrix)));
            var table = ResolveArea(args[1], sheet, depth);
            // Only the key column and the selected results are dependencies.
            var keys = ReadPart(table, 0, 0, table.Rows, 1, depth);
            bool repeated = false;
            return Map(search, position, (value, item) =>
            {
                int column = Dimension(item);
                if (column > table.Columns) throw InvalidReference();
                if (repeated) Spend(keys.Length);
                repeated = true;
                value ??= 0L;
                int row = approximate ? FindSorted(keys, value) : Find(keys, value, 2, false);
                return RequireScalar(ReadPart(table, row, column - 1, 1, 1, depth)[0, 0]);
            });
        }

        private object? XLookup(IReadOnlyList<Expr> args, int sheet, int depth, bool matrix)
        {
            if (args.Count is < 3 or > 6) throw InvalidValue();
            int Option(int index, int standard)
            {
                if (args.Count <= index || args[index] is Omitted) return standard;
                double number = Number(RequireScalar(Evaluate(args[index], sheet, depth + 1, matrix)));
                return number is -2 or -1 or 0 or 1 or 2 ? (int)number : throw InvalidValue();
            }
            object? search = Evaluate(args[0], sheet, depth + 1, matrix);
            var lookup = ResolveArea(args[1], sheet, depth);
            var results = ResolveArea(args[2], sheet, depth);
            int match = Option(4, 0), order = Option(5, 1);
            // A binary search (2 or -2) has the same result as a scan of sorted keys.
            if (match == -2 || order == 0 || match == 2 && order is 2 or -2) throw InvalidValue();
            if (lookup.Rows != 1 && lookup.Columns != 1) throw InvalidValue();
            bool vertical = lookup.Columns == 1 && results.Rows == lookup.Rows;
            if (!vertical && (lookup.Rows != 1 || results.Columns != lookup.Columns)) throw InvalidValue();
            // Several search values can each supply one cell, but not a row or column.
            if (search is Matrix && (vertical ? results.Columns : results.Rows) != 1) throw InvalidValue();

            var keys = ReadArea(lookup, depth);
            bool repeated = false;
            object? Lookup(object? value)
            {
                if (repeated) Spend(keys.Length);
                repeated = true;
                int index = Find(keys, value, match, order < 0, required: false);
                if (index < 0)
                    return args.Count > 3 && args[3] is not Omitted
                        ? RequireScalar(Evaluate(args[3], sheet, depth + 1, matrix)) : throw new FormulaError("#N/A");
                var found = vertical ? ReadPart(results, index, 0, 1, results.Columns, depth) : ReadPart(results, 0, index, results.Rows, 1, depth);
                return found.Length == 1 ? RequireScalar(found[0, 0]) : found;
            }
            return search is Matrix ? Map(search, Lookup) : Lookup(RequireScalar(search));
        }

        // Match modes are those of XLOOKUP: 0 exact, 2 wildcard, and -1 or 1 for
        // the nearest smaller or larger key. Keys in error never match.
        private static int Find(Matrix keys, object? value, int match, bool reverse, bool required = true)
        {
            bool wildcard = match == 2 && value is string pattern && IsWildcard(pattern);
            int best = -1;
            object? bestKey = null;
            for (int i = 0; i < keys.Length; i++)
            {
                int index = reverse ? keys.Length - 1 - i : i;
                object? key = keys.GetValue(index);
                if (key is FormulaError) continue;
                if (key is null || value is null)
                {
                    if (key is null && value is null) return index;
                    continue;
                }
                if (ValuesMatch(key, value, wildcard)) return index;
                if (match is not (-1 or 1) || !SameType(key, value) || Math.Sign(Compare(key, value)) != match) continue;
                if (bestKey is not null && Math.Sign(Compare(bestKey, key)) != match) continue;
                best = index;
                bestKey = key;
            }
            return best >= 0 || !required ? best : throw new FormulaError("#N/A");
        }

        // The last key not above the value, in keys sorted into ascending order.
        private static int FindSorted(Matrix keys, object value)
        {
            int found = -1;
            for (int i = 0; i < keys.Length; i++)
            {
                object? key = keys.GetValue(i);
                if (key is null or FormulaError || !SameType(key, value)) continue;
                if (Compare(key, value) > 0) break;
                found = i;
            }
            return found >= 0 ? found : throw new FormulaError("#N/A");
        }
    }
}
