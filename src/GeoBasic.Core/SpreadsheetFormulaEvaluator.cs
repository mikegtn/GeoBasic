using System.Globalization;
using System.Text;

namespace GeoBasic.Core;

/// <summary>Evaluates the portable, side-effect-free subset of workbook formulas.</summary>
internal static class SpreadsheetFormulaEvaluator
{
    private const int MaxFormulaLength = 65_536;
    private const int MaxTokens = 8_192;
    private const int MaxDepth = 128;
    private const int MaxDependencyDepth = 256;
    private const int MaxRangeCells = 100_000;
    private const int MaxReferencedCells = 5_000_000;
    private const int MaxTextLength = 1_048_576;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    internal static IReadOnlyList<SpreadsheetSheet> Recalculate(IReadOnlyList<SpreadsheetSheet> sheets) =>
        new Workbook(sheets).Recalculate();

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

    private enum TokenKind { End, Number, Text, Word, SheetName, Bracket, Error, Symbol }
    private readonly record struct Token(TokenKind Kind, string Text);

    private sealed class Parser
    {
        private readonly string formula;
        private int position;
        private int tokenCount;
        private Token current;

        internal Parser(string original)
        {
            if (original.Length > MaxFormulaLength) throw InvalidValue();
            string source = original.Trim();
            int prefix = source.IndexOf(":=", StringComparison.Ordinal);
            if (prefix >= 0 && source[..prefix].ToLowerInvariant() is "of" or "oooc" or "msoxl") source = source[(prefix + 2)..];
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
                        do arguments.Add(Comparison(depth + 1));
                        while (Take(",") || Take(";"));
                        Require(")");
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
                foreach (string error in new[] { "#DIV/0!", "#VALUE!", "#REF!", "#NAME?", "#NULL!", "#NUM!", "#N/A" })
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
            if ("+-*/^%&=<>!:(),;".Contains(ch)) return new(TokenKind.Symbol, formula[start..position]);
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

    private static object Normalize(double value)
    {
        if (!double.IsFinite(value)) throw InvalidNumber();
        if (value >= long.MinValue && value < 9_223_372_036_854_775_808d && Math.Truncate(value) == value)
            return (long)value;
        return value;
    }

    private sealed class Workbook
    {
        private readonly IReadOnlyList<SpreadsheetSheet> sheets;
        private readonly Dictionary<string, int> sheetIndices = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(int Sheet, int Row, int Column), SpreadsheetValue> source = [];
        private readonly Dictionary<(int Sheet, int Row, int Column), SpreadsheetValue> evaluated = [];
        private readonly HashSet<(int Sheet, int Row, int Column)> evaluating = [];
        private readonly Stack<(int Sheet, int Row, int Column)> evaluationStack = [];
        private readonly HashSet<(int Sheet, int Row, int Column)> circular = [];
        private int referencedCells;

        internal Workbook(IReadOnlyList<SpreadsheetSheet> sheets)
        {
            this.sheets = sheets;
            for (int i = 0; i < sheets.Count; i++)
            {
                if (!sheetIndices.TryAdd(sheets[i].Name, i))
                    throw new InvalidOperationException("Workbook sheet names must be unique regardless of case.");
                foreach (var cell in sheets[i].Cells)
                    source[(i, cell.Row, cell.Column)] = cell.Value;
            }
        }

        internal IReadOnlyList<SpreadsheetSheet> Recalculate()
        {
            var result = new SpreadsheetSheet[sheets.Count];
            for (int index = 0; index < sheets.Count; index++)
            {
                var sheet = sheets[index];
                result[index] = sheet with
                {
                    Cells = sheet.Cells.Select(cell => cell.Value.Formula is null ? cell :
                        cell with { Value = EvaluateCell(index, cell.Row, cell.Column, 0) }).ToArray()
                };
            }
            return result;
        }

        private static SpreadsheetValue Result(object? result, string? formula = null)
        {
            if (result is double number) result = Normalize(number);
            if (result is string text && text.Length > MaxTextLength) throw InvalidValue();
            var value = new DatabaseValue(result);
            return new(value, value.Kind, formula);
        }

        private SpreadsheetValue EvaluateCell(int sheet, int row, int column, int depth)
        {
            if (depth > MaxDependencyDepth) throw InvalidValue();
            var key = (sheet, row, column);
            if (!source.TryGetValue(key, out var cell)) return Result(null);
            if (cell.Formula is null) return cell;
            if (evaluated.TryGetValue(key, out var result)) return result;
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
            try
            {
                var expression = new Parser(cell.Formula).Parse();
                object? value = Evaluate(expression, sheet, depth + 1);
                if (circular.Contains(key)) throw InvalidReference();
                result = Result(value ?? 0L, cell.Formula);
            }
            catch (FormulaError error)
            {
                result = new SpreadsheetValue(new DatabaseValue(error.Code), "Error", cell.Formula);
            }
            finally
            {
                evaluationStack.Pop();
                evaluating.Remove(key);
            }
            evaluated.Add(key, result);
            return result;
        }

        private int SheetIndex(string? name, int current) => name is null ? current :
            sheetIndices.TryGetValue(name, out int index) ? index : throw InvalidReference();

        private SpreadsheetValue ReadCell(int sheet, int row, int column, int depth)
        {
            if (++referencedCells > MaxReferencedCells) throw InvalidValue();
            return EvaluateCell(sheet, row, column, depth + 1);
        }

        private object? Evaluate(Expr expression, int sheet, int depth)
        {
            if (depth > MaxDependencyDepth) throw InvalidValue();
            switch (expression)
            {
                case Constant constant: return constant.Value;
                case Error error: throw new FormulaError(error.Code);
                case Reference reference:
                    return RequireValue(ReadCell(SheetIndex(reference.Sheet, sheet), reference.Row, reference.Column, depth));
                case Range: throw InvalidValue();
                case Unary unary:
                    double operand = Number(Evaluate(unary.Operand, sheet, depth + 1));
                    return Normalize(unary.Op switch { "+" => operand, "-" => -operand, "%" => operand / 100, _ => throw InvalidValue() });
                case Binary binary:
                    return BinaryOperation(binary.Op, Evaluate(binary.Left, sheet, depth + 1), Evaluate(binary.Right, sheet, depth + 1));
                case Call call: return Function(call, sheet, depth + 1);
                default: throw InvalidValue();
            }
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

        private object? Function(Call call, int sheet, int depth)
        {
            if (depth > MaxDependencyDepth) throw InvalidValue();
            var args = call.Arguments;
            string name = call.Name.StartsWith("_XLFN.", StringComparison.Ordinal) ? call.Name[6..] : call.Name;
            object? Arg(int index) => Evaluate(args[index], sheet, depth + 1);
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
                    return Boolean(Arg(0)) ? Arg(1) : args.Count == 3 ? Arg(2) : false;
                case "IFERROR":
                    Count(2, 2);
                    try { return Arg(0); }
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
                case "NOT": Count(1, 1); return !Boolean(Arg(0));
                case "SUM":
                case "PRODUCT":
                case "AVERAGE":
                case "MIN":
                case "MAX":
                case "COUNT":
                case "COUNTA":
                    Count(1, MaxTokens);
                    return Aggregate(name, Arguments(args, sheet, depth));
                case "ABS": Count(1, 1); return Normalize(Math.Abs(Number(Arg(0))));
                case "INT": Count(1, 1); return Normalize(Math.Floor(Number(Arg(0))));
                case "ROUND": Count(2, 2); return Round(Number(Arg(0)), Number(Arg(1)));
                case "MOD":
                    Count(2, 2);
                    double dividend = Number(Arg(0)), divisor = Number(Arg(1));
                    if (divisor == 0) throw new FormulaError("#DIV/0!");
                    return Normalize(dividend - divisor * Math.Floor(dividend / divisor));
                case "SQRT": Count(1, 1); return Normalize(Math.Sqrt(Number(Arg(0))));
                case "POWER": Count(2, 2); return Normalize(Math.Pow(Number(Arg(0)), Number(Arg(1))));
                case "LEN": Count(1, 1); return (long)Text(Arg(0)).Length;
                case "LOWER": Count(1, 1); return Text(Arg(0)).ToLowerInvariant();
                case "UPPER": Count(1, 1); return Text(Arg(0)).ToUpperInvariant();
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
                    SpreadsheetValue value;
                    try { value = Result(Evaluate(expression, sheet, depth + 1)); }
                    catch (FormulaError error) { value = new(new DatabaseValue(error.Code), "Error"); }
                    yield return (value, true);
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
