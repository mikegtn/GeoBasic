namespace GeoBasic.Core;

/// <summary>The shared syntax and acceptance rules for secret input masks.</summary>
internal static class UiInputMask
{
    internal const int MaxSecretLength = 4096;

    internal static UiSecretDialogRequest Create(string title, string message, string mask,
        bool individualCells, bool conceal, CancellationToken cancellation, SourceSpan span)
    {
        if (title.Contains('\0') || message.Contains('\0'))
            throw new BasicException(span, "UI dialog text cannot contain NUL characters.");
        var tokens = Parse(mask, span);
        int editable = tokens.Count(token => token.Kind != "Literal");
        if (individualCells && editable is < 1 or > 32)
            throw new BasicException(span, "Individual secret cells require a mask with between 1 and 32 editable positions.");
        return new UiSecretDialogRequest(title, message, tokens, individualCells, conceal, cancellation);
    }

    private static IReadOnlyList<UiMaskToken> Parse(string mask, SourceSpan span)
    {
        var tokens = new List<UiMaskToken>();
        for (int i = 0; i < mask.Length; i++)
        {
            char character = mask[i];
            if (char.IsControl(character) || char.IsSurrogate(character))
                throw new BasicException(span, "A secret mask must contain non-control BMP characters.");
            if (character == '\\')
            {
                if (++i == mask.Length || char.IsControl(mask[i]) || char.IsSurrogate(mask[i]))
                    throw new BasicException(span, "A secret mask escape must precede a non-control BMP character.");
                tokens.Add(new UiMaskToken("Literal", mask[i].ToString()));
            }
            else
            {
                tokens.Add(character switch
                {
                    '#' => new UiMaskToken("Digit"),
                    '@' => new UiMaskToken("Letter"),
                    '?' => new UiMaskToken("Alphanumeric"),
                    '*' => new UiMaskToken("Any"),
                    _ => new UiMaskToken("Literal", character.ToString())
                });
            }
            if (tokens.Count > 256)
                throw new BasicException(span, "A secret mask cannot exceed 256 positions.");
        }
        return tokens.AsReadOnly();
    }

    internal static bool IsValid(IReadOnlyList<UiMaskToken> tokens, string value)
    {
        if (value.Length > MaxSecretLength) return false;
        if (tokens.Count == 0)
        {
            // Unmasked input permits valid Unicode scalar values, with UI control characters excluded.
            for (int i = 0; i < value.Length; i++)
            {
                char character = value[i];
                if (char.IsControl(character) || char.IsLowSurrogate(character)) return false;
                if (char.IsHighSurrogate(character) && (++i == value.Length || !char.IsLowSurrogate(value[i]))) return false;
            }
            return true;
        }
        if (value.Length != tokens.Count) return false;
        for (int i = 0; i < tokens.Count; i++)
        {
            char character = value[i];
            bool matches = tokens[i].Kind switch
            {
                "Digit" => char.IsAsciiDigit(character),
                "Letter" => char.IsAsciiLetter(character),
                "Alphanumeric" => char.IsAsciiLetterOrDigit(character),
                "Any" => !char.IsControl(character) && !char.IsSurrogate(character),
                "Literal" => tokens[i].Literal == character.ToString(),
                _ => false
            };
            if (!matches) return false;
        }
        return true;
    }
}
