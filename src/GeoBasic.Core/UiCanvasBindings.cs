namespace GeoBasic.Core;

/// <summary>Language signatures for the toolkit-neutral drawing surface.</summary>
internal static class UiCanvasBindings
{
    private const string Number = "Number";
    private const string NumberArray = "numeric array";
    private sealed record Signature(string Result, params string[] Parameters);

    private static readonly Dictionary<string, Signature[]> Methods = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Clear"] = [new("Void", "String")],
        ["DrawLine"] = [new("Void", Number, Number, Number, Number, "String"), new("Void", Number, Number, Number, Number, "String", Number)],
        ["DrawRectangle"] = ShapeSignatures(),
        ["DrawEllipse"] = ShapeSignatures(),
        ["DrawPolygon"] = [new("Void", NumberArray, NumberArray, "String"), new("Void", NumberArray, NumberArray, "String", "Boolean"),
            new("Void", NumberArray, NumberArray, "String", "Boolean", Number)],
        ["DrawPolyline"] = [new("Void", NumberArray, NumberArray, "String"), new("Void", NumberArray, NumberArray, "String", Number)],
        ["DrawText"] = [new("Void", "String", Number, Number, Number, "String"), new("Void", "String", Number, Number, Number, "String", "String")],
        ["DrawImage"] = [new("Void", UiBindings.CanvasType, Number, Number), new("Void", UiBindings.CanvasType, Number, Number, Number, Number)],
        ["Load"] = [new("Void", "String")],
        ["LoadWebPage"] = [new("Void", "String")],
        ["LoadHtml"] = [new("Void", "String")],
        ["CloseWebPage"] = [new("Void")],
        ["Save"] = [new("Void", "String")],
        ["Resize"] = [new("Void", "Integer", "Integer"), new("Void", "Integer", "Integer", "Boolean")],
        ["Translate"] = [new("Void", Number, Number)],
        ["Scale"] = [new("Void", Number, Number)],
        ["Rotate"] = [new("Void", Number)],
        ["ResetTransform"] = [new("Void")],
        ["PushTransform"] = [new("Void")],
        ["PopTransform"] = [new("Void")],
        ["Clone"] = [new(UiBindings.CanvasType)],
        ["GetPixel"] = [new("String", "Integer", "Integer")]
    };

    private static Signature[] ShapeSignatures() =>
    [new("Void", Number, Number, Number, Number, "String"), new("Void", Number, Number, Number, Number, "String", "Boolean"),
        new("Void", Number, Number, Number, Number, "String", "Boolean", Number)];

    internal static string? PropertyType(string property) => property.ToUpperInvariant() switch
    {
        "WIDTH" or "HEIGHT" or "REVISION" => "Integer",
        "ISWEBPAGE" => "Boolean",
        "WEBURL" => "String?",
        _ => null
    };
    internal static bool HasMethod(string name) => Methods.ContainsKey(name);

    internal static string CheckCall(string member, string[] arguments, SourceSpan span)
    {
        foreach (var signature in Methods[member])
            if (signature.Parameters.Length == arguments.Length && signature.Parameters.Zip(arguments).All(pair => Matches(pair.First, pair.Second)))
                return signature.Result;
        throw new BasicException(span, $"UICanvas.{member} expects {string.Join(" or ", Methods[member].Select(signature => $"({string.Join(", ", signature.Parameters)})"))}.");
    }

    private static bool Matches(string expected, string actual) => expected switch
    {
        Number => actual is "Integer" or "Double",
        NumberArray => actual is "Integer[]" or "Double[]",
        _ => expected == actual
    };
}
