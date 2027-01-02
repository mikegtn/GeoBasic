namespace GeoBasic.Core;

internal enum TokenKind
{
    Word, Number, String, Symbol, NewLine, End,
    // The pieces of $"Platform {number} to {place}." around its expressions: "Platform ", " to " and ".".
    TextStart, TextMiddle, TextEnd
}

internal sealed record Token(TokenKind Kind, string Text, SourceSpan Span);

internal static class Lexer
{
    public static IReadOnlyList<Token> Scan(string source, string? sourceName)
    {
        var tokens = new List<Token>();
        int position = 0;
        int line = 1;
        int column = 1;
        // The $ of each text whose expression is being read. An expression can hold another such text.
        var openTexts = new Stack<SourceSpan>();

        while (position < source.Length)
        {
            char current = source[position];
            var span = new SourceSpan(line, column) { SourceName = sourceName };

            if (current is '\r' or '\n')
            {
                if (openTexts.Count > 0)
                    throw UnterminatedString(openTexts.Peek());
                if (current == '\r' && Peek(source, position + 1) == '\n')
                    position++;
                position++;
                tokens.Add(new Token(TokenKind.NewLine, "\n", span));
                line++;
                column = 1;
                continue;
            }

            if (char.IsWhiteSpace(current))
            {
                position++;
                column++;
                continue;
            }

            if (current == '\'')
            {
                while (position < source.Length && source[position] is not ('\r' or '\n'))
                {
                    position++;
                    column++;
                }
                continue;
            }

            int start = position;

            if (char.IsLetter(current) || current == '_')
            {
                position++;
                while (position < source.Length && IsWordPart(source[position]))
                    position++;
                tokens.Add(new Token(TokenKind.Word, source[start..position], span));
            }
            else if (IsDigit(current) || current == '.' && IsDigit(Peek(source, position + 1)))
            {
                while (IsDigit(Peek(source, position)))
                    position++;

                if (Peek(source, position) == '.' && IsDigit(Peek(source, position + 1)))
                {
                    position++;
                    while (IsDigit(Peek(source, position)))
                        position++;
                }

                if (Peek(source, position) is 'e' or 'E')
                {
                    position++;
                    if (Peek(source, position) is '+' or '-')
                        position++;
                    if (!IsDigit(Peek(source, position)))
                        throw new BasicException(span, "Expected decimal digits in the exponent.");
                    while (IsDigit(Peek(source, position)))
                        position++;
                }

                // Keep the original digits for exact Decimal parsing, including the written scale.
                if (Peek(source, position) is 'D' or 'd' && !IsWordPart(Peek(source, position + 1)))
                    position++;

                tokens.Add(new Token(TokenKind.Number, source[start..position], span));
            }
            else if (current == '"')
            {
                position++;
                var value = new System.Text.StringBuilder();
                bool closed = false;

                while (position < source.Length && source[position] is not ('\r' or '\n'))
                {
                    if (source[position] == '"')
                    {
                        position++;
                        if (Peek(source, position) != '"')
                        {
                            closed = true;
                            break;
                        }

                        value.Append('"');
                        position++;
                    }
                    else
                    {
                        value.Append(source[position]);
                        position++;
                    }
                }

                if (!closed)
                    throw UnterminatedString(span);

                tokens.Add(new Token(TokenKind.String, value.ToString(), span));
            }
            else if (current == '$' && Peek(source, position + 1) == '"')
            {
                position += 2;
                string text = ScanText(source, ref position, span, span, out bool hasExpression);
                if (hasExpression)
                    openTexts.Push(span);
                tokens.Add(new Token(hasExpression ? TokenKind.TextStart : TokenKind.String, text, span));
            }
            else if (current == '}' && openTexts.Count > 0)
            {
                position++;
                string text = ScanText(source, ref position, span, openTexts.Peek(), out bool hasExpression);
                if (!hasExpression)
                    openTexts.Pop();
                tokens.Add(new Token(hasExpression ? TokenKind.TextMiddle : TokenKind.TextEnd, text, span));
            }
            else if (current == ':' && openTexts.Count > 0)
            {
                throw new BasicException(span, "Unexpected character ':'. Use a routine such as FormatNumber to format a value.");
            }
            else if ("()[]{}+-*/\\&,=<>.?".Contains(current))
            {
                position++;
                char next = Peek(source, position);
                if (current == '<' && next is '=' or '>' || current is '>' or '+' or '-' or '*' or '/' or '&' && next == '=')
                    position++;
                tokens.Add(new Token(TokenKind.Symbol, source[start..position], span));
            }
            else
            {
                throw new BasicException(span, $"Unexpected character '{current}'.");
            }

            column += position - start;
        }

        if (openTexts.Count > 0)
            throw UnterminatedString(openTexts.Peek());
        tokens.Add(new Token(TokenKind.End, "", new SourceSpan(line, column) { SourceName = sourceName }));
        return tokens;
    }

    /// <summary>Reads text up to the { of an expression or the closing quotation mark, and passes it.</summary>
    private static string ScanText(string source, ref int position, SourceSpan start, SourceSpan opening, out bool hasExpression)
    {
        int first = position;
        int column = start.Column + (source[position - 1] == '"' ? 2 : 1);
        var value = new System.Text.StringBuilder();
        while (position < source.Length && source[position] is not ('\r' or '\n'))
        {
            char current = source[position++];
            if (current is not ('"' or '{' or '}'))
            {
                value.Append(current);
                continue;
            }

            // Each of these characters is written twice to show it once.
            if (Peek(source, position) == current)
            {
                value.Append(current);
                position++;
                continue;
            }

            if (current == '}')
                throw new BasicException(start with { Column = column + position - 1 - first },
                    "Write }} to show a } in text that begins with $.");
            hasExpression = current == '{';
            return value.ToString();
        }
        throw UnterminatedString(opening);
    }

    private static BasicException UnterminatedString(SourceSpan opening) => new(opening, "Unterminated string literal.");

    private static char Peek(string source, int position) =>
        position < source.Length ? source[position] : '\0';

    private static bool IsDigit(char c) => c is >= '0' and <= '9';

    private static bool IsWordPart(char c) => char.IsLetterOrDigit(c) || c == '_';
}
