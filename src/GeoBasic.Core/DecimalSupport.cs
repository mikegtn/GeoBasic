using System.Globalization;

namespace GeoBasic.Core;

internal static class DecimalSupport
{
    // Decimal.TryParse may round a significant digit off an otherwise valid token.
    // Build the coefficient directly so zeroes after the point count towards scale.
    internal static bool TryParse(string text, out decimal value)
    {
        value = default;
        if (text.Length == 0) return false;
        int start = text[0] is '+' or '-' ? 1 : 0;
        if (start == text.Length) return false;
        int point = -1;
        UInt128 coefficient = 0;
        for (int i = start; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch == '.' && point < 0 && i > start && i + 1 < text.Length)
            {
                point = i;
                continue;
            }
            if (!char.IsAsciiDigit(ch)) return false;
            coefficient = coefficient * 10 + (uint)(ch - '0');
            if (coefficient >> 96 != 0) return false;
        }

        int scale = point < 0 ? 0 : text.Length - point - 1;
        if (scale > 28) return false;
        value = new decimal((int)coefficient, (int)(coefficient >> 32), (int)(coefficient >> 64),
            text[0] == '-' && coefficient != 0, (byte)scale);
        return true;
    }

    internal static string Format(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    internal static bool Canonical(string? text, out decimal value)
    {
        value = default;
        return text is { Length: <= 31 } && TryParse(text, out value) && Format(value) == text;
    }

    internal static decimal Convert(object? value, SourceSpan span) => value switch
    {
        long number => number,
        decimal number => number,
        string text when TryParse(text, out var number) => number,
        _ => throw new BasicException(span, "Cannot convert value to Decimal.")
    };

    internal static decimal Round(decimal value, long places, SourceSpan span) =>
        places is >= 0 and <= 28 ? decimal.Round(value, (int)places, MidpointRounding.ToEven)
            : throw new BasicException(span, "Round expects between 0 and 28 decimal places.");

    internal static bool IsDecimal(string type) =>
        type.Equals("Decimal", StringComparison.OrdinalIgnoreCase) ||
        type.Equals("Decimal?", StringComparison.OrdinalIgnoreCase);

    internal sealed class DecimalOverflowException : OverflowException { }

    internal static object Binary(string op, object left, object right)
    {
        try { return Calculate(op, left, right); }
        catch (OverflowException) { throw new DecimalOverflowException(); }
    }

    private static object Calculate(string op, object left, object right)
    {
        decimal a = left is long i ? i : (decimal)left;
        decimal b = right is long j ? j : (decimal)right;
        return op switch
        {
            "+" => a + b,
            "-" => a - b,
            "*" => a * b,
            "/" => a / b,
            "<" => a < b,
            ">" => a > b,
            "<=" => a <= b,
            ">=" => a >= b,
            _ => throw new InvalidOperationException($"Unsupported Decimal operation '{op}'.")
        };
    }
}
