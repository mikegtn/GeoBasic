namespace GeoBasic.Core;

/// <summary>Replacing a String?, Integer? or Decimal? that is Nothing, and explaining that where a plain value is needed.</summary>
internal static class OptionalValues
{
    internal static string CheckValueOr(string name, IReadOnlyList<string> types, SourceSpan span)
    {
        if (types.Count != 2)
            throw new BasicException(span, $"'{name}' expects 2 arguments, but received {types.Count}.");
        if (types[1] is "String" or "Integer" or "Decimal" && (types[0] == types[1] || types[0] == types[1] + "?"))
            return types[1];
        var decimalOption = types.Any(type => type is "Decimal" or "Decimal?") ? " or (Decimal?, Decimal)" : "";
        throw new BasicException(span, $"'{name}' expects (String?, String) or (Integer?, Integer){decimalOption}, " +
            $"but received ({string.Join(", ", types)}).");
    }

    /// <summary>The advice to add to a message that says a value has the wrong type, or an empty string.</summary>
    internal static string Advice(string expected, string actual) => (expected, actual) switch
    {
        ("String" or "String or array", "String?") => " Use ValueOr to supply a String when it is Nothing.",
        ("Integer" or "Double" or "Number", "Integer?") => " Use ValueOr to supply an Integer when it is Nothing.",
        ("Decimal", "Decimal?") => " Use ValueOr to supply a Decimal when it is Nothing.",
        _ => ""
    };
}
