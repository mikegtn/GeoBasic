namespace GeoBasic.Core;

internal enum TokenKind
{
    Word, Number, String, Symbol, NewLine, End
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

        while (position < source.Length)
        {
            char current = source[position];
            var span = new SourceSpan(line, column) { SourceName = sourceName };

            if (current is '\r' or '\n')
            {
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
                    throw new BasicException(span, "Unterminated string literal.");

                tokens.Add(new Token(TokenKind.String, value.ToString(), span));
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

        tokens.Add(new Token(TokenKind.End, "", new SourceSpan(line, column) { SourceName = sourceName }));
        return tokens;
    }

    private static char Peek(string source, int position) =>
        position < source.Length ? source[position] : '\0';

    private static bool IsDigit(char c) => c is >= '0' and <= '9';

    private static bool IsWordPart(char c) => char.IsLetterOrDigit(c) || c == '_';
}
