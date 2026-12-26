namespace GeoBasic.Core;

internal static class UiBindings
{
    public const string WindowType = "UIWindow";
    public const string ElementType = "UIElement";
    public const string EventType = "UIEvent";
    public const string CanvasType = "UICanvas";
    public static readonly string[] TypeNames = [WindowType, ElementType, EventType, CanvasType];

    internal static string? CanonicalType(string name) =>
        TypeNames.FirstOrDefault(type => type.Equals(name, StringComparison.OrdinalIgnoreCase));

    internal static bool IsType(string name) => CanonicalType(name) is not null;

    internal static string? PropertyType(string type, string property) => type switch
    {
        WindowType => property.ToUpperInvariant() switch
        {
            "TITLE" or "BACKEND" => "String",
            "WIDTH" or "HEIGHT" => "Integer",
            "ISOPEN" or "RESPONSIVE" or "TRACKRESIZE" => "Boolean",
            "ROOT" => ElementType,
            _ => null
        },
        ElementType => property.ToUpperInvariant() switch
        {
            "KIND" or "NAME" or "SELECTEDTEXT" or "FORMMODE" => "String",
            "CHILDREN" => ElementType + "[]",
            "EDITABLE" or "FORMDIRTY" => "Boolean",
            "EDITABLECOLUMNS" => "String[]",
            _ => BasicUiElement.PropertyType(property)
        },
        EventType => property.ToUpperInvariant() switch
        {
            "KIND" or "NAME" or "TEXT" or "COLUMNNAME" or "OLDTEXT" or "BUTTON" or "KEY" => "String",
            "TARGET" => ElementType,
            "CHECKED" or "SHIFT" or "CONTROL" or "ALT" => "Boolean",
            "SELECTEDINDEX" or "ROWINDEX" or "COLUMNINDEX" => "Integer",
            "X" or "Y" or "CANVASREVISION" or "CLIENTWIDTH" or "CLIENTHEIGHT" => "Integer?",
            "DELTAX" or "DELTAY" => "Double",
            "OLDVALUE" => DatabaseBindings.ValueType,
            _ => null
        },
        CanvasType => UiCanvasBindings.PropertyType(property),
        _ => null
    };

    internal static bool IsWritable(string type, string property) =>
        type == WindowType && property.ToUpperInvariant() is "TITLE" or "WIDTH" or "HEIGHT" or "RESPONSIVE" or "TRACKRESIZE" ||
        type == ElementType && BasicUiElement.PropertyType(property) is not null;

    internal static bool HasMethod(string type, string name) => type switch
    {
        WindowType => name.ToUpperInvariant() is "ADD" or "FIND" or "LOADXML" or "LOADFILE" or "SHOW" or
            "CLOSE" or "REFRESH" or "NEXTEVENT" or "SHOWDIALOG" or "SHOWSECRET" or "SHOWTOOLTIP",
        ElementType => name.ToUpperInvariant() is "ADD" or "REMOVE" or "FIND" or "BIND" or "BINDROWS" or "BINDITEMS" or
            "BINDQUERY" or "BINDEDITABLEQUERY" or "PROPOSEEDIT" or "COMMITEDIT" or "UNBIND" or "BINDDETAIL" or
            "BINDFORM" or "RELOADFORM" or "BEGININSERT" or "COMMITFORM" or "PROPOSEINSERT" or "PROPOSEDELETE" or
            "INSERTRECORD" or "DELETERECORD",
        CanvasType => UiCanvasBindings.HasMethod(name),
        _ => false
    };

    internal static string CheckCreation(string type, string[] arguments, SourceSpan span)
    {
        if (type == EventType) throw new BasicException(span, "UIEvent cannot be constructed directly; it is returned by a UI window.");
        if (type == CanvasType)
        {
            RequireArguments("UICanvas", arguments, span, "Integer", "Integer");
            return CanvasType;
        }
        if (arguments.Length is < 1 or > 2 || arguments.Any(argument => argument != "String"))
            throw new BasicException(span, $"{type} expects one or two String arguments.");
        return type;
    }

    internal static string CheckCall(string type, string member, string[] arguments,
        Func<string, bool> isClassReference, SourceSpan span)
    {
        if (PropertyType(type, member) is not null)
            throw new BasicException(span, $"'{member}' is a UI property, not a method.");
        if (!HasMethod(type, member))
            throw new BasicException(span, $"{type} has no method '{member}'.");

        if (type == CanvasType) return UiCanvasBindings.CheckCall(member, arguments, span);

        switch (member.ToUpperInvariant())
        {
            case "ADD": RequireArguments(member, arguments, span, ElementType); return "Void";
            case "REMOVE": RequireArguments(member, arguments, span, ElementType); return "Boolean";
            case "FIND": RequireArguments(member, arguments, span, "String"); return ElementType;
            case "LOADXML":
            case "LOADFILE": RequireArguments(member, arguments, span, "String"); return "Void";
            case "SHOWTOOLTIP": RequireArguments(member, arguments, span, EventType, "String"); return "Void";
            case "NEXTEVENT":
                if (arguments.Length > 1 || arguments.Length == 1 && arguments[0] is not ("Integer" or "Double" or "Duration"))
                    throw new BasicException(span, "NextEvent expects an optional Duration or numeric timeout in seconds.");
                return EventType;
            case "SHOWDIALOG":
                if (arguments.Length is < 2 or > 6 || arguments.Take(Math.Min(arguments.Length, 4)).Any(argument => argument != "String") ||
                    arguments.Skip(4).Any(argument => argument != "Boolean"))
                    throw new BasicException(span, "ShowDialog expects kind, title, optional message and secret-mask options.");
                return "String";
            case "SHOWSECRET":
                if (arguments.Length is < 2 or > 5 || arguments.Take(Math.Min(arguments.Length, 3)).Any(argument => argument != "String") ||
                    arguments.Skip(3).Any(argument => argument != "Boolean"))
                    throw new BasicException(span, "ShowSecret expects title, message, optional mask, individualCells and conceal.");
                return "String?";
            case "BINDROWS":
                if (arguments.Length != 2 || !isClassReference(arguments[0]) || arguments[1] != "String")
                    throw new BasicException(span, "BindRows expects a class or interface object and collection member name.");
                return "Void";
            case "BINDITEMS":
                if (arguments.Length != 3 || !isClassReference(arguments[0]) || arguments[1] != "String" || arguments[2] != "String")
                    throw new BasicException(span, "BindItems expects a class or interface object, collection member name and display member name.");
                return "Void";
            case "BINDQUERY":
                if (arguments.Length is < 2 or > 3 || arguments[0] != DatabaseBindings.DatabaseType ||
                    arguments[1] != DatabaseBindings.QueryType ||
                    arguments.Length == 3 && arguments[2] is not ("Integer" or "Double" or "Duration"))
                    throw new BasicException(span, "BindQuery expects a Database, DBQuery and optional Duration or numeric polling interval in seconds.");
                return "Void";
            case "BINDEDITABLEQUERY":
                if (arguments.Length is < 4 or > 5 || arguments[0] != DatabaseBindings.DatabaseType ||
                    arguments[1] != DatabaseBindings.QueryType || arguments[2] != DatabaseBindings.TableType || arguments[3] != "String[]" ||
                    arguments.Length == 5 && arguments[4] is not ("Integer" or "Double" or "Duration"))
                    throw new BasicException(span, "BindEditableQuery expects Database, DBQuery, DBTable, String[] editable output columns and an optional polling interval.");
                return "Void";
            case "PROPOSEEDIT":
                RequireArguments(member, arguments, span, "Integer", "Integer", "String");
                return EventType;
            case "COMMITEDIT":
                if (arguments.Length is < 1 or > 2 || arguments[0] != EventType ||
                    arguments.Length == 2 && arguments[1] != DatabaseBindings.ValueType)
                    throw new BasicException(span, "CommitEdit expects a UIEvent and an optional DBValue override.");
                return "Boolean";
            case "BINDDETAIL":
                RequireArguments(member, arguments, span, ElementType, "String[]", "String[]");
                return "Void";
            case "BINDFORM":
                RequireArguments(member, arguments, span, ElementType, GenericTypeNames.Format("Dictionary", ["String", "String"]));
                return "Void";
            case "BEGININSERT": RequireArguments(member, arguments, span, EventType); return "Void";
            case "RELOADFORM": RequireArguments(member, arguments, span); return "Void";
            case "COMMITFORM": RequireArguments(member, arguments, span); return "Boolean";
            case "PROPOSEINSERT": RequireArguments(member, arguments, span); return EventType;
            case "PROPOSEDELETE": RequireArguments(member, arguments, span, "Integer"); return EventType;
            case "INSERTRECORD": RequireArguments(member, arguments, span, EventType, DatabaseBindings.RowType); return "Boolean";
            case "DELETERECORD": RequireArguments(member, arguments, span, EventType); return "Boolean";
            case "BIND":
                if (arguments.Length is < 2 or > 4 || !isClassReference(arguments[0]) || arguments[1] != "String" ||
                    arguments.Length == 3 && arguments[2] is not ("String" or "Boolean") ||
                    arguments.Length == 4 && (arguments[2] != "String" || arguments[3] != "Boolean"))
                    throw new BasicException(span, "Bind expects a class or interface object, a member name, an optional UI property name and an optional Boolean two-way flag.");
                return "Void";
            case "UNBIND": RequireArguments(member, arguments, span, "String"); return "Boolean";
            default: RequireArguments(member, arguments, span); return "Void";
        }
    }

    private static void RequireArguments(string member, string[] arguments, SourceSpan span, params string[] expected)
    {
        if (arguments.Length != expected.Length)
            throw new BasicException(span, $"'{member}' expects {expected.Length} arguments, but received {arguments.Length}.");
        for (int i = 0; i < arguments.Length; i++)
            if (arguments[i] != expected[i] && !(expected[i] == ElementType && arguments[i] == "Nothing"))
                throw new BasicException(span, $"Argument {i + 1} of '{member}' expects {expected[i]}, but received {arguments[i]}." + OptionalValues.Advice(expected[i], arguments[i]));
    }
}
