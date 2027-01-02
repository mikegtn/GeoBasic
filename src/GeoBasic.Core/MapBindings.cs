namespace GeoBasic.Core;

internal static class MapBindings
{
    internal const string ViewType = "MapView";
    internal const string LayerType = "MapLayer";
    internal static readonly string[] TypeNames = [ViewType, LayerType];
    internal static string? CanonicalType(string name) => TypeNames.FirstOrDefault(type =>
        type.Equals(name, StringComparison.OrdinalIgnoreCase));
    internal static bool IsType(string name) => CanonicalType(name) is not null;

    internal static string? PropertyType(string type, string name) => (type, name.ToUpperInvariant()) switch
    {
        (ViewType, "CANVAS") => UiBindings.CanvasType,
        (ViewType, "LONGITUDE" or "LATITUDE" or "ZOOM") => "Double",
        (ViewType, "PROJECTION" or "BACKGROUND" or "BASEMAP" or "ATTRIBUTION") => "String",
        (ViewType, "LAYERCOUNT") => "Integer",
        (ViewType, "LAYERS") => "MapLayer[]",
        (ViewType, "SELECTION") => "JsonValue",
        (LayerType, "NAME" or "FILL" or "STROKE") => "String",
        (LayerType, "VISIBLE") => "Boolean",
        (LayerType, "OPACITY" or "STROKEWIDTH" or "POINTRADIUS") => "Double",
        (LayerType, "FEATURECOUNT") => "Integer",
        (LayerType, "GEOJSON") => "JsonValue",
        _ => null
    };

    internal static bool IsWritable(string type, string name) => (type, name.ToUpperInvariant()) switch
    {
        (ViewType, "BACKGROUND") or (LayerType, "VISIBLE" or "OPACITY") => true,
        _ => false
    };

    private const string N = "Number";
    private sealed record Method(string Result, params string[][] Signatures);
    private static Method? FindMethod(string type, string name) => (type, name.ToUpperInvariant()) switch
    {
        ("Map", "CREATE") => new(ViewType, ["Integer", "Integer"]),
        ("Map", "ATTACH") => new(ViewType, [UiBindings.CanvasType]),
        ("Map", "PROJECT") => new("Double[]", [N, N, "String", "String"]),
        (ViewType, "ADDGEOJSON") => new(LayerType, ["String", "JsonValue"], ["String", "JsonValue", "String"]),
        (ViewType, "LOADGEOJSON") => new(LayerType, ["String", "String"], ["String", "String", "String"]),
        (ViewType, "LAYER") => new(LayerType, ["String"]),
        (ViewType, "REMOVELAYER") => new("Boolean", ["String"]),
        (ViewType, "MOVELAYER") => new("Void", ["String", "Integer"]),
        (ViewType, "SETPROJECTION" or "SETBASEMAP" or "SETBACKGROUND" or "SAVELEAFLET") => new("Void", ["String"]),
        (ViewType, "SETTILEBASEMAP") => new("Void", ["String", "String"], ["String", "String", "String"]),
        (ViewType, "SETVIEW") => new("Void", [N, N, N]),
        (ViewType, "FITLAYERS" or "RENDER" or "CLEARSELECTION") => new("Void", Array.Empty<string>()),
        (ViewType, "FITBOUNDS") => new("Void", [N, N, N, N]),
        (ViewType, "PAN") => new("Void", [N, N]),
        (ViewType, "ZOOMBY") => new("Void", [N], [N, N, N]),
        (ViewType, "COORDINATETOSCREEN" or "SCREENTOCOORDINATE") => new("Double[]", [N, N]),
        (ViewType, "SELECT") => new("JsonValue", [N, N], [N, N, N]),
        (ViewType, "LEAFLETHTML") => new("String", Array.Empty<string>()),
        (LayerType, "SETSTYLE") => new("Void", ["String", "String", N, N]),
        (LayerType, "SETFEATURESTYLE") => new("Void", ["Integer", "String", "String", N, N]),
        (LayerType, "CLEARFEATURESTYLE") => new("Void", ["Integer"]),
        _ => null
    };

    internal static bool HasMethod(string type, string name) => FindMethod(type, name) is not null;

    internal static string CheckCall(string type, string name, IReadOnlyList<string> arguments, SourceSpan span)
    {
        var method = FindMethod(type, name) ?? throw new BasicException(span, $"{type} has no method named '{name}'.");
        if (!method.Signatures.Any(signature => signature.Length == arguments.Count &&
            signature.Zip(arguments).All(pair => pair.First == N ? pair.Second is "Integer" or "Double" : pair.First == pair.Second)))
            throw new BasicException(span, $"'{type}.{name}' expects {string.Join(" or ", method.Signatures.Select(signature => $"({string.Join(", ", signature)})"))}.");
        return method.Result;
    }

    internal static double Number(object? value) => value is long integer ? integer : (double)value!;
    internal static BasicArray Coordinates(double[] values, SourceSpan span) =>
        BasicArray.FromValues("Double", values.Cast<object?>().ToArray(), span);
}

internal static class MapLibrary
{
    internal static bool IsBuiltIn(string name) => name.StartsWith("Map.", StringComparison.OrdinalIgnoreCase) &&
        MapBindings.HasMethod("Map", name[4..]);
    internal static bool IsExternalOperation(string name) => !name.Equals("Map.Project", StringComparison.OrdinalIgnoreCase);
    internal static string CheckCall(string name, IReadOnlyList<string> arguments, SourceSpan span) =>
        MapBindings.CheckCall("Map", name[4..], arguments, span);

    internal static object Invoke(string name, IReadOnlyList<object?> arguments, SourceSpan span)
    {
        switch (name.ToUpperInvariant())
        {
#if GEOBASIC_BROWSER
            case "MAP.CREATE":
            case "MAP.ATTACH":
                throw BrowserHost.Unavailable(span);
#else
            case "MAP.CREATE":
                var canvas = new BasicUiCanvas((long)arguments[0]!, (long)arguments[1]!, span);
                try { return new BasicMapView(canvas, span); }
                catch { canvas.Dispose(); throw; }
            case "MAP.ATTACH":
                return new BasicMapView(arguments[0] as BasicUiCanvas ??
                    throw new BasicException(span, "Map.Attach requires an existing UICanvas."), span);
#endif
            case "MAP.PROJECT":
                return MapBindings.Coordinates(MapProjection.Project(MapBindings.Number(arguments[0]),
                    MapBindings.Number(arguments[1]), (string)arguments[2]!, (string)arguments[3]!, span), span);
            default:
                throw new InvalidOperationException($"Unresolved map routine '{name}'.");
        }
    }
}
