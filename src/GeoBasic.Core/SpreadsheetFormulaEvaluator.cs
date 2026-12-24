using System.Globalization;
using System.Text;

namespace GeoBasic.Core;

/// <summary>Evaluates the portable, side-effect-free subset of workbook formulas.</summary>
internal static partial class SpreadsheetFormulaEvaluator
{
    private const int MaxFormulaLength = 65_536;
    private const int MaxTokens = 8_192;
    private const int MaxDepth = 128;
    private const int MaxDependencyDepth = 256;
    private const int MaxRangeCells = SpreadsheetRange.MaxArrayCells;
    private const int MaxReferencedCells = 5_000_000;
    private const int MaxTextLength = 1_048_576;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly string[] ErrorCodes = ["#DIV/0!", "#VALUE!", "#REF!", "#NAME?", "#NULL!", "#NUM!", "#N/A"];
    private static readonly SpreadsheetValue BlankValue = new(new DatabaseValue(null), "Null");

    internal static IReadOnlyList<SpreadsheetSheet> Recalculate(IReadOnlyList<SpreadsheetSheet> sheets)
    {
        // A literal workbook needs no dependency index or copies of its cells.
        // The driver treats the supplied sheet models as immutable snapshots.
        // Validate names in order until ordinary formula evaluation is required.
        var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < sheets.Count; index++)
        {
            var sheet = sheets[index];
            if (!names.TryAdd(sheet.Name, index))
                throw new InvalidOperationException("Workbook sheet names must be unique regardless of case.");
            if (sheet.ArrayFormulas.Count > 0 || sheet.Cells.Any(cell => cell.Value.Formula is not null))
                return new Workbook(sheets).Recalculate();
        }
        return sheets;
    }

    private sealed class FormulaError(string code) : Exception(code)
    {
        internal string Code => Message;
    }

    private static FormulaError InvalidValue() => new("#VALUE!");
    private static FormulaError InvalidReference() => new("#REF!");
    private static FormulaError InvalidNumber() => new("#NUM!");
    private static FormulaError UnknownName() => new("#NAME?");

    private abstract record Expr;
    private sealed record Constant(object? Value) : Expr;
    private sealed record Error(string Code) : Expr;
    private sealed record Reference(string? Sheet, int Row, int Column) : Expr;
    private sealed record Range(Reference Start, Reference End) : Expr;
    private sealed record Unary(string Op, Expr Operand) : Expr;
    private sealed record Binary(string Op, Expr Left, Expr Right) : Expr;
    private sealed record Call(string Name, IReadOnlyList<Expr> Arguments) : Expr;
    private sealed record Omitted : Expr;
    private sealed record ArrayConstant(int Rows, int Columns, IReadOnlyList<Expr> Values) : Expr;

    private enum MatrixStorage { General, Numeric, Boolean }

    private sealed class Matrix
    {
        private object?[]? values;
        internal int Rows { get; }
        internal int Columns { get; }
        internal int Length => Rows * Columns;
        internal double[]? Numbers { get; private set; }
        internal bool[]? Booleans { get; private set; }

        internal static int CheckedLength(int rows, int columns)
        {
            if (rows < 1 || columns < 1 || (long)rows * columns > MaxRangeCells) throw InvalidValue();
            return rows * columns;
        }

        internal Matrix(int rows, int columns, MatrixStorage storage = MatrixStorage.General)
        {
            int length = CheckedLength(rows, columns);
            Rows = rows;
            Columns = columns;
            switch (storage)
            {
                case MatrixStorage.Numeric: Numbers = new double[length]; break;
                case MatrixStorage.Boolean: Booleans = new bool[length]; break;
                default: values = new object?[length]; break;
            }
        }

        // Arithmetic produces numbers via Normalize. Keep their identical numeric
        // representation unboxed, including canonical zero, until a consumer
        // needs a scalar. An element error switches to general storage.
        internal void SetNumber(int index, double value)
        {
            if (Numbers is { } numbers && double.IsFinite(value))
            {
                numbers[index] = value == 0 ? 0 : value;
                return;
            }
            Values[index] = double.IsFinite(value) ? Normalize(value) : new FormulaError("#NUM!");
        }

        internal object?[] Values
        {
            get
            {
                if (values is not null) return values;
                var boxed = new object?[Length];
                if (Numbers is { } numbers)
                {
                    for (int i = 0; i < numbers.Length; i++) boxed[i] = Normalize(numbers[i]);
                    Numbers = null;
                }
                else if (Booleans is { } booleans)
                {
                    for (int i = 0; i < booleans.Length; i++) boxed[i] = booleans[i];
                    Booleans = null;
                }
                return values = boxed;
            }
        }

        internal object? this[int row, int column]
        {
            get => GetValue(row * Columns + column);
            set => Values[row * Columns + column] = value;
        }

        internal object? GetValue(int index)
        {
            if (Numbers is { } numbers) return Normalize(numbers[index]);
            if (Booleans is { } booleans) return booleans[index];
            return values![index];
        }

        internal static Matrix From(object? value)
        {
            if (value is Matrix matrix) return matrix;
            // Only compact a scalar if reading it back retains its original type
            // and value. Referenced integers can exceed double's exact precision.
            if (value is long integer && IsInteger((double)integer) && (long)(double)integer == integer ||
                value is double number && double.IsFinite(number) && !IsInteger(number))
            {
                var numeric = new Matrix(1, 1, MatrixStorage.Numeric);
                numeric.Numbers![0] = Number(value);
                return numeric;
            }
            if (value is bool flag)
            {
                var boolean = new Matrix(1, 1, MatrixStorage.Boolean);
                boolean.Booleans![0] = flag;
                return boolean;
            }
            var result = new Matrix(1, 1);
            result[0, 0] = value;
            return result;
        }
    }

    private enum TokenKind { End, Number, Text, Word, SheetName, Bracket, Error, Symbol }
    private readonly record struct Token(TokenKind Kind, string Text);

    private sealed class Parser
    {
        private readonly string formula;
        private readonly bool openFormula;
        private int position;
        private int tokenCount;
        private Token current;

        internal Parser(string original)
        {
            if (original.Length > MaxFormulaLength) throw InvalidValue();
            string source = original.Trim();
            int prefix = source.IndexOf(":=", StringComparison.Ordinal);
            if (prefix >= 0 && source[..prefix].ToLowerInvariant() is "of" or "oooc" or "msoxl")
            {
                openFormula = true;
                source = source[(prefix + 2)..];
            }
            else if (source.StartsWith('=')) source = source[1..];
            formula = source;
            current = NextToken();
        }

        internal Expr Parse()
        {
            Expr expression = Comparison(0);
            if (current.Kind != TokenKind.End) throw InvalidValue();
            return expression;
        }

        private Expr Comparison(int depth)
        {
            Expr left = Concatenation(depth);
            while (current.Kind == TokenKind.Symbol && current.Text is "=" or "<>" or "<" or "<=" or ">" or ">=")
            {
                string op = Advance().Text;
                left = new Binary(op, left, Concatenation(depth));
            }
            return left;
        }

        private Expr Concatenation(int depth)
        {
            Expr left = Additive(depth);
            while (Take("&")) left = new Binary("&", left, Additive(depth));
            return left;
        }

        private Expr Additive(int depth)
        {
            Expr left = Multiplicative(depth);
            while (current.Kind == TokenKind.Symbol && current.Text is "+" or "-")
            {
                string op = Advance().Text;
                left = new Binary(op, left, Multiplicative(depth));
            }
            return left;
        }

        private Expr Multiplicative(int depth)
        {
            Expr left = Power(depth);
            while (current.Kind == TokenKind.Symbol && current.Text is "*" or "/")
            {
                string op = Advance().Text;
                left = new Binary(op, left, Power(depth));
            }
            return left;
        }

        private Expr Power(int depth)
        {
            CheckDepth(depth);
            Expr left = Signed(depth);
            while (Take("^")) left = new Binary("^", left, Signed(depth));
            return left;
        }

        private Expr Signed(int depth)
        {
            CheckDepth(depth);
            if (current.Kind == TokenKind.Symbol && current.Text is "+" or "-")
            {
                string op = Advance().Text;
                return new Unary(op, Signed(depth + 1));
            }
            Expr value = Primary(depth);
            while (Take("%")) value = new Unary("%", value);
            return value;
        }

        private Expr Primary(int depth)
        {
            CheckDepth(depth);
            if (Take("("))
            {
                Expr expression = Comparison(depth + 1);
                Require(")");
                return expression;
            }
            if (Take("{"))
            {
                var values = new List<Expr>();
                int rows = 0, columns = 0;
                do
                {
                    int count = 0;
                    do
                    {
                        values.Add(Comparison(depth + 1));
                        count++;
                    } while (Take(openFormula ? ";" : ","));
                    if (columns != 0 && columns != count) throw InvalidValue();
                    columns = count;
                    rows++;
                } while (Take(openFormula ? "|" : ";"));
                Require("}");
                return new ArrayConstant(rows, columns, values);
            }
            if (current.Kind == TokenKind.Number)
            {
                string number = Advance().Text;
                if (!double.TryParse(number, NumberStyles.Float, Invariant, out var parsed) || !double.IsFinite(parsed))
                    throw InvalidNumber();
                return new Constant(Normalize(parsed));
            }
            if (current.Kind == TokenKind.Text) return new Constant(Advance().Text);
            if (current.Kind == TokenKind.Error) return new Error(Advance().Text.ToUpperInvariant());
            if (current.Kind == TokenKind.Bracket)
            {
                var address = ParseOpenFormulaReference(Advance().Text);
                return address is Reference reference ? MaybeRange(reference) : address;
            }
            if (current.Kind is TokenKind.Word or TokenKind.SheetName)
            {
                var token = Advance();
                if (Take("!")) return MaybeRange(ParseReference(ReadCellToken(), token.Text));
                if (token.Kind == TokenKind.SheetName) throw InvalidReference();
                if (Take("("))
                {
                    var arguments = new List<Expr>();
                    if (!Take(")"))
                    {
                        do arguments.Add(current.Kind == TokenKind.Symbol && current.Text is "," or ";" or ")"
                            ? new Omitted() : Comparison(depth + 1));
                        while (Take(",") || Take(";"));
                        Require(")");
                        // Only the lookups give an empty argument a meaning.
                        if (FunctionName(token.Text.ToUpperInvariant()) is not ("VLOOKUP" or "XLOOKUP") &&
                            arguments.Any(argument => argument is Omitted)) throw InvalidValue();
                    }
                    return new Call(token.Text.ToUpperInvariant(), arguments);
                }
                if (token.Text.Equals("TRUE", StringComparison.OrdinalIgnoreCase)) return new Constant(true);
                if (token.Text.Equals("FALSE", StringComparison.OrdinalIgnoreCase)) return new Constant(false);
                return MaybeRange(ParseReference(token.Text, null));
            }
            throw InvalidValue();
        }

        private Expr MaybeRange(Reference start)
        {
            if (!Take(":")) return start;
            Reference end;
            if (current.Kind == TokenKind.Bracket)
                end = ParseOpenFormulaReference(Advance().Text) as Reference ?? throw InvalidReference();
            else if (current.Kind is TokenKind.Word or TokenKind.SheetName)
            {
                Token token = Advance();
                if (Take("!")) end = ParseReference(ReadCellToken(), token.Text);
                else if (token.Kind == TokenKind.Word) end = ParseReference(token.Text, start.Sheet);
                else throw InvalidReference();
            }
            else throw InvalidReference();
            return new Range(start, end);
        }

        private string ReadCellToken() => current.Kind == TokenKind.Word ? Advance().Text : throw InvalidReference();

        private static Reference ParseReference(string text, string? sheet)
        {
            int index = text.StartsWith('$') ? 1 : 0;
            int first = index;
            while (index < text.Length && char.IsAsciiLetter(text[index])) index++;
            if (first == index) throw UnknownName();
            string letters = text[first..index];
            if (index < text.Length && text[index] == '$') index++;
            int rowStart = index;
            while (index < text.Length && char.IsAsciiDigit(text[index])) index++;
            if (rowStart == index || index != text.Length) throw UnknownName();
            if (!int.TryParse(text.AsSpan(rowStart), NumberStyles.None, Invariant, out int row) ||
                row is < 1 or > SpreadsheetCoordinates.MaxRows) throw InvalidReference();
            int column;
            try { column = SpreadsheetCoordinates.ColumnNumber(letters); }
            catch (InvalidOperationException) { throw InvalidReference(); }
            return new Reference(sheet, row, column);
        }

        private static Expr ParseOpenFormulaReference(string address)
        {
            int separator = OutsideQuotes(address, ':');
            if (separator < 0) return OpenFormulaCell(address);
            var start = OpenFormulaCell(address[..separator]);
            var end = OpenFormulaCell(address[(separator + 1)..]);
            return new Range(start, end);
        }

        private static Reference OpenFormulaCell(string address)
        {
            int dot = OutsideQuotes(address, '.');
            if (dot < 0) throw InvalidReference();
            string sheet = address[..dot].TrimStart('$');
            if (sheet.StartsWith('\''))
            {
                if (!sheet.EndsWith('\'') || sheet.Length < 2) throw InvalidReference();
                sheet = sheet[1..^1].Replace("''", "'", StringComparison.Ordinal);
            }
            if (sheet.Contains('#') || sheet.Contains('[') || sheet.Contains(']')) throw InvalidReference();
            return ParseReference(address[(dot + 1)..], sheet.Length == 0 ? null : sheet);
        }

        private static int OutsideQuotes(string value, char separator)
        {
            bool quoted = false;
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] == '\'')
                {
                    if (quoted && i + 1 < value.Length && value[i + 1] == '\'') i++;
                    else quoted = !quoted;
                }
                else if (!quoted && value[i] == separator) return i;
            }
            return -1;
        }

        private static void CheckDepth(int depth) { if (depth > MaxDepth) throw InvalidValue(); }
        private bool Take(string symbol)
        {
            if (current.Kind != TokenKind.Symbol || current.Text != symbol) return false;
            Advance();
            return true;
        }
        private void Require(string symbol) { if (!Take(symbol)) throw InvalidValue(); }
        private Token Advance()
        {
            Token token = current;
            current = NextToken();
            return token;
        }

        private Token NextToken()
        {
            while (position < formula.Length && char.IsWhiteSpace(formula[position])) position++;
            if (position == formula.Length) return new(TokenKind.End, "");
            if (++tokenCount > MaxTokens) throw InvalidValue();
            int start = position;
            char ch = formula[position++];
            if (char.IsAsciiDigit(ch) || ch == '.' && position < formula.Length && char.IsAsciiDigit(formula[position]))
            {
                while (position < formula.Length && char.IsAsciiDigit(formula[position])) position++;
                if (ch != '.' && position < formula.Length && formula[position] == '.')
                {
                    position++;
                    while (position < formula.Length && char.IsAsciiDigit(formula[position])) position++;
                }
                if (position < formula.Length && formula[position] is 'e' or 'E')
                {
                    position++;
                    if (position < formula.Length && formula[position] is '+' or '-') position++;
                    while (position < formula.Length && char.IsAsciiDigit(formula[position])) position++;
                }
                return new(TokenKind.Number, formula[start..position]);
            }
            if (ch is '"' or '\'')
                return new(ch == '"' ? TokenKind.Text : TokenKind.SheetName, Quoted(ch));
            if (ch == '[')
            {
                bool quoted = false;
                while (position < formula.Length)
                {
                    char next = formula[position++];
                    if (next == '\'')
                    {
                        if (quoted && position < formula.Length && formula[position] == '\'') position++;
                        else quoted = !quoted;
                    }
                    else if (next == ']' && !quoted) return new(TokenKind.Bracket, formula[(start + 1)..(position - 1)]);
                }
                throw InvalidReference();
            }
            if (ch == '#')
            {
                foreach (string error in ErrorCodes)
                    if (formula.AsSpan(start).StartsWith(error, StringComparison.OrdinalIgnoreCase))
                    {
                        position = start + error.Length;
                        return new(TokenKind.Error, error);
                    }
                throw InvalidValue();
            }
            if (char.IsLetter(ch) || ch is '_' or '$')
            {
                while (position < formula.Length && (char.IsLetterOrDigit(formula[position]) || formula[position] is '_' or '$' or '.')) position++;
                return new(TokenKind.Word, formula[start..position]);
            }
            if (ch == '<' && position < formula.Length && formula[position] is '=' or '>' ||
                ch == '>' && position < formula.Length && formula[position] == '=') position++;
            if ("+-*/^%&=<>!:(),;{}|".Contains(ch)) return new(TokenKind.Symbol, formula[start..position]);
            throw InvalidValue();
        }

        private string Quoted(char delimiter)
        {
            var result = new StringBuilder();
            while (position < formula.Length)
            {
                char next = formula[position++];
                if (next == delimiter)
                {
                    if (position >= formula.Length || formula[position] != delimiter) return result.ToString();
                    position++;
                }
                result.Append(next);
            }
            throw InvalidValue();
        }
    }

    // Newer functions carry a reserved prefix inside XLSX and ODS files.
    private static string FunctionName(string name)
    {
        if (name.StartsWith("_XLFN.", StringComparison.Ordinal)) name = name[6..];
        return name.StartsWith("COM.MICROSOFT.", StringComparison.Ordinal) ? name[14..] : name;
    }

    private static object Normalize(double value)
    {
        if (!double.IsFinite(value)) throw InvalidNumber();
        if (IsInteger(value))
            return (long)value;
        return value;
    }

    private static bool IsInteger(double value) =>
        value >= long.MinValue && value < 9_223_372_036_854_775_808d && Math.Truncate(value) == value;

    private sealed partial class Workbook
    {
        private sealed class ArrayEvaluation(SpreadsheetArrayFormula formula)
        {
            internal SpreadsheetArrayFormula Formula { get; } = formula;
            internal SpreadsheetValue[]? Values { get; set; }

            internal int Offset(int row, int column)
            {
                var range = Formula.Range;
                return (row - range.FirstRow) * (range.LastColumn - range.FirstColumn + 1) + column - range.FirstColumn;
            }
        }

        private readonly IReadOnlyList<SpreadsheetSheet> sheets;
        private readonly Dictionary<string, int> sheetIndices = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(int Sheet, int Row, int Column), SpreadsheetValue> source = [];
        private readonly Dictionary<(int Sheet, int Row, int Column), ArrayEvaluation> arrayMembers = [];
        private readonly ArrayEvaluation?[] singleArrays;
        private readonly List<SpreadsheetCell>[] additionalCells;
        private readonly bool[] requiresCalculation;
        private readonly Dictionary<(int Sheet, int Row, int Column), SpreadsheetValue> evaluated = [];
        private readonly HashSet<(int Sheet, int Row, int Column)> evaluating = [];
        private readonly Stack<(int Sheet, int Row, int Column)> evaluationStack = [];
        private readonly HashSet<(int Sheet, int Row, int Column)> circular = [];
        private int referencedCells;

        internal Workbook(IReadOnlyList<SpreadsheetSheet> sheets)
        {
            this.sheets = sheets;
            additionalCells = new List<SpreadsheetCell>[sheets.Count];
            singleArrays = new ArrayEvaluation?[sheets.Count];
            requiresCalculation = new bool[sheets.Count];
            int arrayCellCount = 0;
            for (int i = 0; i < sheets.Count; i++)
            {
                if (!sheetIndices.TryAdd(sheets[i].Name, i))
                    throw new InvalidOperationException("Workbook sheet names must be unique regardless of case.");
                requiresCalculation[i] = sheets[i].ArrayFormulas.Count > 0;
                foreach (var cell in sheets[i].Cells)
                {
                    source[(i, cell.Row, cell.Column)] = cell.Value;
                    requiresCalculation[i] |= cell.Value.Formula is not null;
                }
                additionalCells[i] = [];
                foreach (var array in sheets[i].ArrayFormulas)
                {
                    var range = array.Range;
                    range.Validate();
                    if (range.Area > MaxRangeCells || range.Area > 500_000 - arrayCellCount)
                        throw new InvalidOperationException("Workbook array formulas exceed the spreadsheet driver's cell limit.");
                    arrayCellCount += (int)range.Area;
                    var evaluation = new ArrayEvaluation(array);
                    bool single = sheets[i].ArrayFormulas.Count == 1;
                    if (single)
                    {
                        singleArrays[i] = evaluation;
                        // No overlap is possible and the result can generate its
                        // own row-major cells without dummy members or sorting.
                        if (sheets[i].Cells.Count == 0) continue;
                    }
                    for (int row = range.FirstRow; row <= range.LastRow; row++)
                    for (int column = range.FirstColumn; column <= range.LastColumn; column++)
                    {
                        var key = (i, row, column);
                        if (!single && !arrayMembers.TryAdd(key, evaluation)) throw new InvalidOperationException("Workbook array formula ranges overlap.");
                        if (!source.ContainsKey(key))
                            additionalCells[i].Add(new(row, column, BlankValue));
                    }
                }
            }
        }

        internal IReadOnlyList<SpreadsheetSheet> Recalculate()
        {
            var result = new SpreadsheetSheet[sheets.Count];
            for (int index = 0; index < sheets.Count; index++)
            {
                var sheet = sheets[index];
                if (!requiresCalculation[index])
                {
                    result[index] = sheet;
                    continue;
                }
                if (sheet.Cells.Count == 0 && singleArrays[index] is { } single)
                {
                    // The first member is also the first cell in sorted order.
                    // Preserve this order and any already cached calculation
                    // from a reference on another worksheet.
                    var values = EvaluateArray(index, single, 0);
                    var range = single.Formula.Range;
                    var materialised = new SpreadsheetCell[values.Length];
                    int position = 0;
                    for (int row = range.FirstRow; row <= range.LastRow; row++)
                    for (int column = range.FirstColumn; column <= range.LastColumn; column++)
                    {
                        materialised[position] = new(row, column, values[position]);
                        position++;
                    }
                    result[index] = sheet with { Cells = materialised };
                    continue;
                }
                IEnumerable<SpreadsheetCell> cells = sheet.Cells;
                if (sheet.ArrayFormulas.Count > 0)
                    cells = cells.Concat(additionalCells[index]).OrderBy(cell => cell.Row).ThenBy(cell => cell.Column);
                result[index] = sheet with
                {
                    Cells = cells.Select(cell =>
                        cell.Value.Formula is not null || FindArray(index, cell.Row, cell.Column) is not null
                            ? cell with { Value = EvaluateCell(index, cell.Row, cell.Column, 0) }
                            : cell).ToArray()
                };
            }
            return result;
        }

        private ArrayEvaluation? FindArray(int sheet, int row, int column)
        {
            if (singleArrays[sheet] is { } single)
                return single.Formula.Range.Contains(row, column) ? single : null;
            return arrayMembers.GetValueOrDefault((sheet, row, column));
        }

        private static SpreadsheetValue Result(object? result, string? formula = null)
        {
            if (result is FormulaError error) return new(new DatabaseValue(error.Code), "Error", formula);
            if (result is double number) result = Normalize(number);
            if (result is string text && text.Length > MaxTextLength) throw InvalidValue();
            var value = new DatabaseValue(result);
            return new(value, value.Kind, formula);
        }

        private static SpreadsheetValue NumericResult(double value, string? formula = null) =>
            IsInteger(value) ? new(new DatabaseValue((long)value), "Integer", formula)
                : new(new DatabaseValue(value), "Double", formula);

        private SpreadsheetValue EvaluateCell(int sheet, int row, int column, int depth)
        {
            if (depth > MaxDependencyDepth) throw InvalidValue();
            var key = (sheet, row, column);
            if (evaluated.TryGetValue(key, out var result)) return result;
            if (FindArray(sheet, row, column) is { } array)
                return EvaluateArray(sheet, array, depth)[array.Offset(row, column)];
            if (!source.TryGetValue(key, out var cell)) return BlankValue;
            if (cell.Formula is null) return cell;
            BeginEvaluation(key);
            try
            {
                var expression = new Parser(cell.Formula).Parse();
                object? value = Evaluate(expression, sheet, depth + 1);
                if (circular.Contains(key)) throw InvalidReference();
                if (value is Matrix matrix) value = matrix[0, 0];
                result = Result(value ?? 0L, cell.Formula);
            }
            catch (FormulaError error)
            {
                result = Result(error, cell.Formula);
            }
            finally { EndEvaluation(key); }
            evaluated.Add(key, result);
            return result;
        }

        private void BeginEvaluation((int Sheet, int Row, int Column) key)
        {
            if (!evaluating.Add(key))
            {
                // Record every cell in the dependency cycle, so an IFERROR in
                // that cycle cannot turn a circular reference into a value.
                foreach (var active in evaluationStack)
                {
                    circular.Add(active);
                    if (active == key) break;
                }
                throw InvalidReference();
            }
            evaluationStack.Push(key);
        }

        private void EndEvaluation((int Sheet, int Row, int Column) key)
        {
            evaluationStack.Pop();
            evaluating.Remove(key);
        }

        private SpreadsheetValue[] EvaluateArray(int sheet, ArrayEvaluation evaluation, int depth)
        {
            if (evaluation.Values is { } cached) return cached;
            var array = evaluation.Formula;
            var range = array.Range;
            var anchor = (sheet, range.FirstRow, range.FirstColumn);
            BeginEvaluation(anchor);
            object? result;
            try
            {
                result = Evaluate(new Parser(array.Formula).Parse(), sheet, depth + 1, true);
                if (circular.Contains(anchor)) throw InvalidReference();
            }
            catch (FormulaError error) { result = error; }
            finally { EndEvaluation(anchor); }
            var values = new SpreadsheetValue[(int)range.Area];
            // A numeric matrix already contains finite normalized values. Write
            // the snapshot directly, with its formula metadata on the anchor.
            if (result is Matrix numeric && numeric.Numbers is { } numbers &&
                numeric.Rows == range.LastRow - range.FirstRow + 1 && numeric.Columns == range.LastColumn - range.FirstColumn + 1)
            {
                values[0] = NumericResult(numbers[0], array.Formula);
                for (int i = 1; i < values.Length; i++) values[i] = NumericResult(numbers[i]);
                return evaluation.Values = values;
            }
            int index = 0;
            for (int row = range.FirstRow; row <= range.LastRow; row++)
            for (int column = range.FirstColumn; column <= range.LastColumn; column++)
            {
                object? value = result;
                if (result is Matrix matrix)
                {
                    int r = row - range.FirstRow, c = column - range.FirstColumn;
                    value = r < matrix.Rows && c < matrix.Columns ? matrix[r, c] : new FormulaError("#N/A");
                }
                string? formula = (sheet, row, column) == anchor ? array.Formula : null;
                SpreadsheetValue cell;
                try { cell = Result(value ?? 0L, formula); }
                catch (FormulaError error) { cell = Result(error, formula); }
                values[index++] = cell;
            }
            return evaluation.Values = values;
        }

        private int SheetIndex(string? name, int current) => name is null ? current :
            sheetIndices.TryGetValue(name, out int index) ? index : throw InvalidReference();

        private SpreadsheetValue ReadCell(int sheet, int row, int column, int depth)
        {
            if (++referencedCells > MaxReferencedCells) throw InvalidValue();
            return EvaluateCell(sheet, row, column, depth + 1);
        }

        private object? Evaluate(Expr expression, int sheet, int depth, bool matrix = false)
        {
            if (depth > MaxDependencyDepth) throw InvalidValue();
            switch (expression)
            {
                case Constant constant: return constant.Value;
                case Error error: throw new FormulaError(error.Code);
                case Reference reference:
                    return RequireValue(ReadCell(SheetIndex(reference.Sheet, sheet), reference.Row, reference.Column, depth));
                case Range range: return matrix ? ReadRange(range, sheet, depth) : throw InvalidValue();
                case ArrayConstant array:
                    var elements = new Matrix(array.Rows, array.Columns);
                    for (int i = 0; i < elements.Length; i++)
                    {
                        try { elements.Values[i] = RequireScalar(Evaluate(array.Values[i], sheet, depth + 1)); }
                        catch (FormulaError error) { elements.Values[i] = error; }
                    }
                    return elements;
                case Unary unary:
                    return MapNumber(Evaluate(unary.Operand, sheet, depth + 1, matrix), unary.Op switch
                    {
                        "+" => static value => value,
                        "-" => static value => -value,
                        "%" => static value => value / 100,
                        _ => throw InvalidValue()
                    });
                case Binary binary:
                    return Map(Evaluate(binary.Left, sheet, depth + 1, matrix), Evaluate(binary.Right, sheet, depth + 1, matrix),
                        (left, right) => BinaryOperation(binary.Op, left, right), binary.Op);
                case Call call: return Function(call, sheet, depth + 1, matrix);
                default: throw InvalidValue();
            }
        }

        private Matrix ReadRange(Range range, int sheet, int depth) => ReadArea(ResolveArea(range, sheet, depth), depth);

        private static object? Safe(Func<object?> operation)
        {
            try { return operation(); }
            catch (FormulaError error) { return error; }
        }

        private static object? RequireScalar(object? value) => value switch
        {
            FormulaError error => throw error,
            Matrix => throw InvalidValue(),
            _ => value
        };

        private object? Map(object? value, Func<object?, object?> operation)
        {
            if (value is not Matrix matrix) return operation(RequireScalar(value));
            var result = new Matrix(matrix.Rows, matrix.Columns);
            Spend(result.Length);
            for (int i = 0; i < result.Length; i++)
            {
                try { result.Values[i] = operation(RequireScalar(matrix.GetValue(i))); }
                catch (FormulaError error) { result.Values[i] = error; }
            }
            return result;
        }

        private object? MapNumber(object? value, Func<double, double> operation)
        {
            if (value is not Matrix matrix) return Normalize(operation(Number(RequireScalar(value))));
            if (matrix.Numbers is not { } numbers)
                return Map(value, item => Normalize(operation(Number(item))));
            var result = new Matrix(matrix.Rows, matrix.Columns, MatrixStorage.Numeric);
            Spend(result.Length);
            for (int i = 0; i < numbers.Length; i++) result.SetNumber(i, operation(numbers[i]));
            return result;
        }

        private enum NumericOperation { None, Add, Subtract, Multiply, Divide, Power, Mod, Equal, NotEqual, Less, LessEqual, Greater, GreaterEqual }

        private object? Map(object? first, object? second, Func<object?, object?, object?> operation, string? numericOperator = null)
        {
            if (first is not Matrix && second is not Matrix) return operation(RequireScalar(first), RequireScalar(second));
            var left = Matrix.From(first);
            var right = Matrix.From(second);
            int rows = Math.Max(left.Rows, right.Rows), columns = Math.Max(left.Columns, right.Columns);
            if (left.Rows != rows && left.Rows != 1 || right.Rows != rows && right.Rows != 1 ||
                left.Columns != columns && left.Columns != 1 || right.Columns != columns && right.Columns != 1)
                throw InvalidValue();
            Spend(Matrix.CheckedLength(rows, columns));
            var numericOperation = numericOperator switch
            {
                "+" => NumericOperation.Add, "-" => NumericOperation.Subtract, "*" => NumericOperation.Multiply,
                "/" => NumericOperation.Divide, "^" => NumericOperation.Power, "MOD" => NumericOperation.Mod, "=" => NumericOperation.Equal,
                "<>" => NumericOperation.NotEqual, "<" => NumericOperation.Less, "<=" => NumericOperation.LessEqual,
                ">" => NumericOperation.Greater, ">=" => NumericOperation.GreaterEqual, _ => NumericOperation.None
            };
            if (numericOperation != NumericOperation.None && NumericValues(left) is { } a && NumericValues(right) is { } b)
                return MapNumeric(left, right, rows, columns, numericOperation, a, b);
            var result = new Matrix(rows, columns);
            for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
            {
                try
                {
                    result[row, column] = operation(
                        RequireScalar(left[left.Rows == 1 ? 0 : row, left.Columns == 1 ? 0 : column]),
                        RequireScalar(right[right.Rows == 1 ? 0 : row, right.Columns == 1 ? 0 : column]));
                }
                catch (FormulaError error) { result[row, column] = error; }
            }
            return result;
        }

        private Matrix MapNumeric(Matrix left, Matrix right, int rows, int columns, NumericOperation operation, double[] a, double[] b)
        {
            var result = new Matrix(rows, columns, operation >= NumericOperation.Equal ? MatrixStorage.Boolean : MatrixStorage.Numeric);
            bool[]? flags = result.Booleans;
            int leftRowStride = left.Rows == 1 ? 0 : left.Columns, rightRowStride = right.Rows == 1 ? 0 : right.Columns;
            int leftColumnStride = left.Columns == 1 ? 0 : 1, rightColumnStride = right.Columns == 1 ? 0 : 1;
            int index = 0;
            for (int row = 0; row < rows; row++)
            {
                int ai = row * leftRowStride, bi = row * rightRowStride;
                for (int column = 0; column < columns; column++, ai += leftColumnStride, bi += rightColumnStride, index++)
                {
                    double x = a[ai], y = b[bi];
                    if (flags is not null)
                    {
                        flags[index] = operation switch
                        {
                            NumericOperation.Equal => x == y,
                            NumericOperation.NotEqual => x != y,
                            NumericOperation.Less => x < y,
                            NumericOperation.LessEqual => x <= y,
                            NumericOperation.Greater => x > y,
                            _ => x >= y
                        };
                    }
                    else if (operation is NumericOperation.Divide or NumericOperation.Mod && y == 0)
                        result.Values[index] = new FormulaError("#DIV/0!");
                    else
                        result.SetNumber(index, operation switch
                        {
                            NumericOperation.Add => x + y,
                            NumericOperation.Subtract => x - y,
                            NumericOperation.Multiply => x * y,
                            NumericOperation.Divide => x / y,
                            NumericOperation.Mod => x - y * Math.Floor(x / y),
                            _ => Math.Pow(x, y)
                        });
                }
            }
            return result;
        }

        private void Spend(long count)
        {
            if (count > MaxReferencedCells - referencedCells) throw InvalidValue();
            referencedCells += (int)count;
        }

        private static object BinaryOperation(string operation, object? left, object? right)
        {
            if (operation == "&")
            {
                string first = Text(left), second = Text(right);
                if (first.Length > MaxTextLength - second.Length) throw InvalidValue();
                return first + second;
            }
            if (operation is "=" or "<>" or "<" or "<=" or ">" or ">=")
            {
                int compare = Compare(left, right);
                return operation switch
                {
                    "=" => compare == 0,
                    "<>" => compare != 0,
                    "<" => compare < 0,
                    "<=" => compare <= 0,
                    ">" => compare > 0,
                    _ => compare >= 0
                };
            }
            double a = Number(left), b = Number(right);
            return Normalize(operation switch
            {
                "+" => a + b,
                "-" => a - b,
                "*" => a * b,
                "/" when b == 0 => throw new FormulaError("#DIV/0!"),
                "/" => a / b,
                "^" => Math.Pow(a, b),
                _ => throw InvalidValue()
            });
        }

        private object? Function(Call call, int sheet, int depth, bool matrix)
        {
            if (depth > MaxDependencyDepth) throw InvalidValue();
            var args = call.Arguments;
            string name = FunctionName(call.Name);
            object? Arg(int index) => Evaluate(args[index], sheet, depth + 1, matrix);
            Matrix RangeArg(int index) => Matrix.From(Evaluate(args[index], sheet, depth + 1, true));
            void Count(int min, int max)
            {
                if (args.Count < min || args.Count > max) throw InvalidValue();
            }

            switch (name)
            {
                case "TRUE": Count(0, 0); return true;
                case "FALSE": Count(0, 0); return false;
                case "IF":
                    Count(2, 3);
                    object? condition = Arg(0);
                    if (condition is not Matrix conditions)
                        return Boolean(RequireScalar(condition)) ? Arg(1) : args.Count == 3 ? Arg(2) : false;
                    return Select(conditions, Matrix.From(Safe(() => Arg(1))), Matrix.From(args.Count == 3 ? Safe(() => Arg(2)) : false));
                case "IFERROR":
                    Count(2, 2);
                    try
                    {
                        object? value = Arg(0);
                        if (value is Matrix values)
                        {
                            if (values.Numbers is not null || values.Booleans is not null) return values;
                            if (!values.Values.Any(item => item is FormulaError)) return values;
                            var errors = new Matrix(values.Rows, values.Columns, MatrixStorage.Boolean);
                            for (int i = 0; i < errors.Length; i++) errors.Booleans![i] = values.Values[i] is FormulaError;
                            return Select(errors, Matrix.From(Safe(() => Arg(1))), values);
                        }
                        return RequireScalar(value);
                    }
                    catch (FormulaError) { return Arg(1); }
                case "AND":
                case "OR":
                    Count(1, MaxTokens);
                    bool result = name == "AND";
                    bool seen = false;
                    foreach (var (value, direct) in Arguments(args, sheet, depth))
                    {
                        object? scalar = RequireValue(value);
                        if (!direct && (scalar is null || scalar is string)) continue;
                        seen = true;
                        bool boolean = Boolean(scalar);
                        result = name == "AND" ? result && boolean : result || boolean;
                    }
                    return seen ? result : throw InvalidValue();
                case "NOT": Count(1, 1); return Map(Arg(0), value => !Boolean(value));
                case "SUM":
                case "PRODUCT":
                case "AVERAGE":
                case "MIN":
                case "MAX":
                case "COUNT":
                case "COUNTA":
                    Count(1, MaxTokens);
                    return Aggregate(name, Arguments(args, sheet, depth));
                case "ABS": Count(1, 1); return MapNumber(Arg(0), Math.Abs);
                case "INT": Count(1, 1); return MapNumber(Arg(0), Math.Floor);
                case "ROUND": Count(2, 2); return Map(Arg(0), Arg(1), (value, digits) => Round(Number(value), Number(digits)));
                case "MOD":
                    Count(2, 2);
                    return Map(Arg(0), Arg(1), (a, b) =>
                    {
                        double dividend = Number(a), divisor = Number(b);
                        if (divisor == 0) throw new FormulaError("#DIV/0!");
                        return Normalize(dividend - divisor * Math.Floor(dividend / divisor));
                    }, "MOD");
                case "SQRT": Count(1, 1); return MapNumber(Arg(0), Math.Sqrt);
                case "POWER": Count(2, 2); return Map(Arg(0), Arg(1), (a, b) => Normalize(Math.Pow(Number(a), Number(b))), "^");
                case "LEN": Count(1, 1); return Map(Arg(0), value => (long)Text(value).Length);
                case "LOWER": Count(1, 1); return Map(Arg(0), value => Text(value).ToLowerInvariant());
                case "UPPER": Count(1, 1); return Map(Arg(0), value => Text(value).ToUpperInvariant());
                case "TRANSPOSE":
                    Count(1, 1);
                    var original = RangeArg(0);
                    var transposed = new Matrix(original.Columns, original.Rows, original.Numbers is not null ? MatrixStorage.Numeric :
                        original.Booleans is not null ? MatrixStorage.Boolean : MatrixStorage.General);
                    Spend(transposed.Length);
                    for (int row = 0; row < original.Rows; row++)
                    for (int column = 0; column < original.Columns; column++)
                    {
                        if (original.Numbers is { } numbers) transposed.Numbers![column * original.Rows + row] = numbers[row * original.Columns + column];
                        else if (original.Booleans is { } flags) transposed.Booleans![column * original.Rows + row] = flags[row * original.Columns + column];
                        else transposed[column, row] = original[row, column];
                    }
                    return transposed;
                case "SEQUENCE":
                    Count(1, 4);
                    int rows = Dimension(Arg(0)), columns = args.Count > 1 ? Dimension(Arg(1)) : 1;
                    double start = args.Count > 2 ? Number(Arg(2)) : 1, step = args.Count > 3 ? Number(Arg(3)) : 1;
                    var sequence = new Matrix(rows, columns, MatrixStorage.Numeric);
                    Spend(sequence.Length);
                    for (int i = 0; i < sequence.Length; i++) sequence.SetNumber(i, start + i * step);
                    return sequence;
                case "MMULT":
                    Count(2, 2);
                    return Multiply(RangeArg(0), RangeArg(1));
                case "SUMPRODUCT":
                    Count(1, MaxTokens);
                    var factors = new Matrix[args.Count];
                    for (int i = 0; i < factors.Length; i++) factors[i] = RangeArg(i);
                    return SumProduct(factors);
                case "ROWS":
                    Count(1, 1); return (long)RangeArg(0).Rows;
                case "COLUMNS":
                    Count(1, 1); return (long)RangeArg(0).Columns;
                case "INDEX":
                    Count(2, 3);
                    var indexed = RangeArg(0);
                    int indexRow = Dimension(Arg(1)), indexColumn = args.Count == 3 ? Dimension(Arg(2)) : 1;
                    if (indexRow > indexed.Rows || indexColumn > indexed.Columns) throw InvalidReference();
                    return RequireScalar(indexed[indexRow - 1, indexColumn - 1]);
                case "MATCH":
                    Count(2, 3);
                    if (args.Count == 3 && Number(Arg(2)) != 0) throw InvalidValue();
                    var lookup = RangeArg(1);
                    if (lookup.Rows != 1 && lookup.Columns != 1) throw InvalidValue();
                    object? search = Arg(0);
                    for (int i = 0; i < lookup.Length; i++)
                        if (Compare(search, RequireScalar(lookup.GetValue(i))) == 0) return (long)i + 1;
                    throw new FormulaError("#N/A");
                case "SUMIF":
                case "SUMIFS":
                case "COUNTIF":
                case "COUNTIFS":
                case "AVERAGEIF":
                case "AVERAGEIFS":
                    return ConditionalAggregate(name, args, sheet, depth, matrix);
                case "VLOOKUP": return VLookup(args, sheet, depth, matrix);
                case "XLOOKUP": return XLookup(args, sheet, depth, matrix);
                case "CONCAT":
                case "CONCATENATE":
                    Count(1, MaxTokens);
                    var text = new StringBuilder();
                    foreach (var (value, _) in Arguments(args, sheet, depth))
                    {
                        string segment = Text(RequireValue(value));
                        if (text.Length > MaxTextLength - segment.Length) throw InvalidValue();
                        text.Append(segment);
                    }
                    return text.ToString();
                default: throw UnknownName();
            }
        }

        private Matrix Select(Matrix condition, Matrix whenTrue, Matrix whenFalse)
        {
            int rows = Math.Max(condition.Rows, Math.Max(whenTrue.Rows, whenFalse.Rows));
            int columns = Math.Max(condition.Columns, Math.Max(whenTrue.Columns, whenFalse.Columns));
            foreach (var matrix in new[] { condition, whenTrue, whenFalse })
                if (matrix.Rows != 1 && matrix.Rows != rows || matrix.Columns != 1 && matrix.Columns != columns) throw InvalidValue();
            if ((condition.Booleans is not null || condition.Numbers is not null) &&
                whenTrue.Numbers is { } yes && whenFalse.Numbers is { } no)
            {
                var numeric = new Matrix(rows, columns, MatrixStorage.Numeric);
                Spend(numeric.Length);
                double[] target = numeric.Numbers!;
                var flags = condition.Booleans;
                var numbers = condition.Numbers;
                int offset = 0;
                for (int row = 0; row < rows; row++)
                for (int column = 0; column < columns; column++)
                {
                    int ci = (condition.Rows == 1 ? 0 : row) * condition.Columns + (condition.Columns == 1 ? 0 : column);
                    bool flag = flags is not null ? flags[ci] : numbers![ci] != 0;
                    Matrix choice = flag ? whenTrue : whenFalse;
                    target[offset++] = (flag ? yes : no)[(choice.Rows == 1 ? 0 : row) * choice.Columns + (choice.Columns == 1 ? 0 : column)];
                }
                return numeric;
            }
            var result = new Matrix(rows, columns);
            Spend(result.Length);
            for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
            {
                object? At(Matrix matrix) => matrix[matrix.Rows == 1 ? 0 : row, matrix.Columns == 1 ? 0 : column];
                try { result[row, column] = RequireScalar(At(Boolean(RequireScalar(At(condition))) ? whenTrue : whenFalse)); }
                catch (FormulaError error) { result[row, column] = error; }
            }
            return result;
        }

        private static int Dimension(object? value)
        {
            double number = Number(value);
            if (number < 1 || number > MaxRangeCells || Math.Truncate(number) != number) throw InvalidValue();
            return (int)number;
        }

        private Matrix Multiply(Matrix left, Matrix right)
        {
            if (left.Columns != right.Rows) throw InvalidValue();
            Spend((long)Matrix.CheckedLength(left.Rows, right.Columns) * left.Columns);
            // Prove that every operand is numeric before entering a typed
            // kernel. The ordinary path below retains element-specific error
            // and invalid-type ordering for all mixed matrices.
            if (NumericValues(left) is { } leftValues && NumericValues(right) is { } rightValues)
            {
                var numeric = new Matrix(left.Rows, right.Columns, MatrixStorage.Numeric);
                for (int row = 0; row < left.Rows; row++)
                for (int column = 0; column < right.Columns; column++)
                {
                    double sum = 0;
                    for (int k = 0; k < left.Columns; k++)
                        sum += leftValues[row * left.Columns + k] * rightValues[k * right.Columns + column];
                    numeric.SetNumber(row * right.Columns + column, sum);
                }
                return numeric;
            }
            var result = new Matrix(left.Rows, right.Columns);
            for (int row = 0; row < left.Rows; row++)
            for (int column = 0; column < right.Columns; column++)
            {
                try
                {
                    double sum = 0;
                    for (int k = 0; k < left.Columns; k++)
                    {
                        object? a = RequireScalar(left[row, k]), b = RequireScalar(right[k, column]);
                        if (a is not (long or double) || b is not (long or double)) throw InvalidValue();
                        sum += Number(a) * Number(b);
                    }
                    result[row, column] = Normalize(sum);
                }
                catch (FormulaError error) { result[row, column] = error; }
            }
            return result;
        }

        private static double[]? NumericValues(Matrix matrix)
        {
            if (matrix.Numbers is { } numbers) return numbers;
            if (matrix.Booleans is not null || matrix.GetValue(0) is not (long or double)) return null;
            var result = new double[matrix.Length];
            for (int index = 0; index < result.Length; index++)
            {
                switch (matrix.GetValue(index))
                {
                    case long integer: result[index] = integer; break;
                    case double number: result[index] = number; break;
                    default: return null;
                }
            }
            return result;
        }

        private object SumProduct(Matrix[] factors)
        {
            var first = factors[0];
            if (factors.Any(factor => factor.Rows != first.Rows || factor.Columns != first.Columns)) throw InvalidValue();
            Spend((long)first.Length * factors.Length);
            double sum = 0;
            for (int i = 0; i < first.Length; i++)
            {
                double product = 1;
                foreach (var factor in factors)
                {
                    object? value = RequireScalar(factor.GetValue(i));
                    product *= value is long or double ? Number(value) : 0;
                }
                sum += product;
            }
            return Normalize(sum);
        }

        private IEnumerable<(SpreadsheetValue Value, bool Direct)> Arguments(IReadOnlyList<Expr> expressions, int sheet, int depth)
        {
            foreach (var expression in expressions)
            {
                if (expression is Range range)
                {
                    int startSheet = SheetIndex(range.Start.Sheet, sheet);
                    int endSheet = SheetIndex(range.End.Sheet ?? range.Start.Sheet, sheet);
                    if (startSheet != endSheet) throw InvalidReference();
                    int firstRow = Math.Min(range.Start.Row, range.End.Row), lastRow = Math.Max(range.Start.Row, range.End.Row);
                    int firstColumn = Math.Min(range.Start.Column, range.End.Column), lastColumn = Math.Max(range.Start.Column, range.End.Column);
                    if ((long)(lastRow - firstRow + 1) * (lastColumn - firstColumn + 1) > MaxRangeCells) throw InvalidValue();
                    for (int row = firstRow; row <= lastRow; row++)
                    for (int column = firstColumn; column <= lastColumn; column++)
                        yield return (ReadCell(startSheet, row, column, depth), false);
                }
                else if (expression is Reference reference)
                    yield return (ReadCell(SheetIndex(reference.Sheet, sheet), reference.Row, reference.Column, depth), false);
                else
                {
                    object? value = Safe(() => Evaluate(expression, sheet, depth + 1, true));
                    if (value is Matrix matrix)
                    {
                        for (int i = 0; i < matrix.Length; i++) yield return (Result(matrix.GetValue(i)), false);
                    }
                    else yield return (Result(value), true);
                }
            }
        }
    }

    private static object? RequireValue(SpreadsheetValue cell) => cell.Kind == "Error"
        ? throw new FormulaError(cell.Value.Value as string ?? "#VALUE!")
        : cell.Value.Value;

    private static object Aggregate(string name, IEnumerable<(SpreadsheetValue Value, bool Direct)> arguments)
    {
        int count = 0;
        double aggregate = name == "PRODUCT" ? 1 : 0;
        foreach (var (value, direct) in arguments)
        {
            if (name == "COUNTA")
            {
                if (value.Value.Value is not null) count++;
                continue;
            }
            if (name == "COUNT" && value.Kind == "Error") continue;
            object? scalar = RequireValue(value);
            if (scalar is null) continue;
            if (!direct && scalar is not (long or double)) continue;
            if (name == "COUNT")
            {
                try { Number(scalar); count++; }
                catch (FormulaError) { }
                continue;
            }
            double number = Number(scalar);
            if (count == 0 && name is "MIN" or "MAX") aggregate = number;
            else aggregate = name switch
            {
                "MIN" => Math.Min(aggregate, number),
                "MAX" => Math.Max(aggregate, number),
                "PRODUCT" => aggregate * number,
                _ => aggregate + number
            };
            count++;
        }
        return name switch
        {
            "COUNT" or "COUNTA" => (long)count,
            "AVERAGE" when count == 0 => throw new FormulaError("#DIV/0!"),
            "AVERAGE" => Normalize(aggregate / count),
            "PRODUCT" when count == 0 => 0L,
            _ => Normalize(aggregate)
        };
    }

    private static double Number(object? value) => value switch
    {
        null => 0,
        long integer => integer,
        double number => number,
        bool boolean => boolean ? 1 : 0,
        string text when double.TryParse(text, NumberStyles.Float, Invariant, out double number) && double.IsFinite(number) => number,
        _ => throw InvalidValue()
    };

    private static bool Boolean(object? value) => value switch
    {
        null => false,
        bool flag => flag,
        string text when bool.TryParse(text, out bool flag) => flag,
        _ => Number(value) != 0
    };

    private static string Text(object? value) => value switch
    {
        null => "",
        bool flag => flag ? "TRUE" : "FALSE",
        string text => text,
        IFormattable number => number.ToString(null, Invariant),
        _ => throw InvalidValue()
    };

    private static int Compare(object? left, object? right)
    {
        if (left is null) left = right switch { string => "", bool => false, _ => 0L };
        if (right is null) right = left switch { string => "", bool => false, _ => 0L };
        if (left is string first && right is string second) return StringComparer.OrdinalIgnoreCase.Compare(first, second);
        if (left is bool a && right is bool b) return a.CompareTo(b);
        int Rank(object value) => value is bool ? 2 : value is string ? 1 : 0;
        int rank = Rank(left).CompareTo(Rank(right));
        return rank != 0 ? rank : Number(left).CompareTo(Number(right));
    }

    private static object Round(double number, double digits)
    {
        digits = Math.Truncate(digits);
        if (digits > 308) return Normalize(number);
        if (digits < -308) return 0L;
        int places = (int)digits;
        if (places is >= 0 and <= 15) return Normalize(Math.Round(number, places, MidpointRounding.AwayFromZero));
        if (places > 15) return Normalize(number);
        double scale = Math.Pow(10, -places);
        return Normalize(Math.Round(number / scale, MidpointRounding.AwayFromZero) * scale);
    }
}
