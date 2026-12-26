namespace GeoBasic.Core;

internal static class DatabaseBindings
{
    internal const string DatabaseType = "Database";
    internal const string ValueType = "DBValue";
    internal const string QueryType = "DBQuery";
    internal const string ExpressionType = "DBExpr";
    internal const string WindowType = "DBWindow";
    internal const string ColumnType = "DBColumn";
    internal const string TableType = "DBTable";
    internal const string MigrationType = "DBMigration";
    internal const string RowType = "Dictionary(Of String,DBValue)";
    internal const string RowsType = "List(Of Dictionary(Of String,DBValue))";
    internal const string MapType = "Dictionary(Of String,String)";
    internal static readonly string[] TypeNames = [DatabaseType, ValueType, QueryType, ExpressionType, WindowType, ColumnType, TableType, MigrationType];

    internal static string? CanonicalType(string name) =>
        TypeNames.FirstOrDefault(type => type.Equals(name, StringComparison.OrdinalIgnoreCase));

    internal static bool IsType(string type) => CanonicalType(type) is not null;

    internal static string? PropertyType(string type, string name) => (type, name.ToUpperInvariant()) switch
    {
        (DatabaseType, "DRIVER") => "String",
        (DatabaseType, "ISOPEN" or "SUPPORTSTRANSACTIONS" or "SUPPORTSSAVEPOINTS" or "SUPPORTSRETURNING" or "SUPPORTSTRANSACTIONALDDL" or "SUPPORTSJOINEDQUERIES" or "SUPPORTSADVANCEDQUERIES" or "SUPPORTSANALYTICQUERIES" or "SUPPORTSFORMULAEVALUATION") => "Boolean",
        (ValueType, "KIND") => "String",
        (ValueType, "ISNULL") => "Boolean",
        (ExpressionType, "KIND") => "String",
        (WindowType, "PARTITIONCOLUMNS") => "String[]",
        (WindowType, "HASFRAME") => "Boolean",
        (WindowType, "FRAMESTART" or "FRAMEEND") => "Integer?",
        (WindowType, "ORDERCOUNT") => "Integer",
        (QueryType, "TABLE") => "String",
        (ColumnType, "NAME" or "TYPE") => "String",
        (ColumnType, "NULLABLE" or "HASDEFAULT" or "ISIDENTITY") => "Boolean",
        (ColumnType, "LENGTH") => "Integer?",
        (TableType, "NAME") => "String",
        (TableType, "COLUMNS") => "DBColumn[]",
        (MigrationType, "NAME") => "String",
        (MigrationType, "VERSION" or "STEPCOUNT") => "Integer",
        _ => null
    };

    internal static bool HasMethod(string type, string name) => (type, name.ToUpperInvariant()) switch
    {
        (DatabaseType, "OPEN" or "CLOSE" or "SELECT" or "SELECTONE" or "COUNT" or "EXISTS" or
            "INSERT" or "INSERTMANY" or "INSERTRETURNING" or "UPDATE" or "DELETE" or
            "QUERYSQL" or "EXECUTESQL" or "TABLES" or "COLUMNS" or "MIGRATE" or "SCHEMAVERSION" or "TABLEEXISTS" or "RECALCULATE" or
            "CREATEWORKSHEET" or "FORMATRANGE" or "SETSHAREDFORMULA" or "SETARRAYFORMULA" or "CLEARARRAYFORMULA") => true,
        (DatabaseType or MigrationType, _) when IsSchemaOperation(name) => true,
        (QueryType, "WHERE" or "WHERENULL" or "ORDERBY" or "PROJECT" or "LIMIT" or "ALLROWS" or
            "ALIAS" or "INNERJOIN" or "LEFTJOIN" or "PROJECTAS" or "GROUPBY" or "HAVING" or "AGGREGATE" or
            "WITH" or "UNION" or "UNIONALL" or "INTERSECT" or "EXCEPT" or "WINDOW") => true,
        (ExpressionType, "COMPARE" or "AND" or "OR" or "NOT" or "ISNULL" or "ISNOTNULL" or "IN" or
            "NOTIN" or "BETWEEN" or "AGGREGATE" or "EXISTS" or "OUTER" or "WINDOW" or "OVER") => true,
        (WindowType, "PARTITIONBY" or "ORDERBY" or "ROWSBETWEEN") => true,
        (ValueType, "TOINT" or "TODBL" or "TOSTR" or "TOBOOL" or "TODATETIME" or "TODURATION" or "TOBYTES") => true,
        (ColumnType, "WITHDEFAULT" or "IDENTITY") => true,
        (TableType, "COLUMN" or "PRIMARYKEY" or "UNIQUE" or "FOREIGNKEY") => true,
        _ => false
    };

    internal static bool IsScalarType(string type, Func<string, bool> isEnum) =>
        type is "Integer" or "Integer?" or "Double" or "String" or "String?" or "Boolean" or "DateTime" or
            "Duration" or "Integer[]" or ValueType or "Nothing" || isEnum(type);

    private static void CheckWindowArguments(string name, IReadOnlyList<string> arguments, SourceSpan span, string[] required)
    {
        if (arguments.Count < required.Length || arguments.Count > required.Length + 2)
            throw new BasicException(span, $"'{name}' expects a window specification and optional offset and default value.");
        var expected = required.Concat(new[] { "Integer", ValueType }.Take(arguments.Count - required.Length)).ToArray();
        Require(name, arguments, span, expected);
    }

    internal static string CheckCreation(string type, IReadOnlyList<string> arguments, Func<string, bool> isEnum, SourceSpan span)
    {
        switch (type)
        {
            case DatabaseType:
                Require(type, arguments, span, "String", "String");
                break;
            case QueryType:
            case TableType:
                Require(type, arguments, span, "String");
                break;
            case ExpressionType:
                if (arguments.Count != 1 || arguments[0] is not ("String" or ValueType or QueryType))
                    throw new BasicException(span, "DBExpr requires one column name, DBValue or DBQuery.");
                break;
            case WindowType:
                Require(type, arguments, span);
                break;
            case ColumnType:
                CheckColumnArguments(type, arguments, span);
                break;
            case MigrationType:
                Require(type, arguments, span, "Integer", "String");
                break;
            case ValueType:
                if (arguments.Count != 1 || !IsScalarType(arguments[0], isEnum))
                    throw new BasicException(span, "DBValue requires one supported scalar, Nothing or byte array (Integer[]).");
                break;
        }
        return type;
    }

    internal static string CheckCall(string type, string name, IReadOnlyList<string> arguments, string? target,
        Func<string, bool> isEntity, Func<string, bool> isEnum, SourceSpan span)
    {
        string method = name.ToUpperInvariant();
        if (PropertyType(type, name) is not null)
            throw new BasicException(span, $"'{name}' is a database property, not a method.");
        if (!HasMethod(type, name))
            throw new BasicException(span, $"{type} has no method '{name}'.");
        if (target is not null && (type != DatabaseType || method is not ("SELECT" or "SELECTONE" or "QUERYSQL" or "INSERTRETURNING")))
            throw new BasicException(span, $"'{name}' does not accept a type argument.");

        if (type == ValueType)
        {
            Require(name, arguments, span);
            return method switch
            {
                "TOINT" => "Integer",
                "TODBL" => "Double",
                "TOSTR" => "String",
                "TOBOOL" => "Boolean",
                "TODATETIME" => "DateTime",
                "TODURATION" => "Duration",
                "TOBYTES" => "Integer[]",
                _ => throw new InvalidOperationException("Unknown DBValue conversion.")
            };
        }
        if (type == QueryType)
        {
            switch (method)
            {
                case "WHERE":
                    if (arguments.Count == 1) Require(name, arguments, span, ExpressionType);
                    else Require(name, arguments, span, "String", "String", ValueType);
                    break;
                case "WHERENULL": Require(name, arguments, span, "String"); break;
                case "ORDERBY":
                    string ordering = StringOrExpressionType(arguments, 0);
                    if (arguments.Count == 1) Require(name, arguments, span, ordering);
                    else Require(name, arguments, span, ordering, "Boolean");
                    break;
                case "PROJECT": Require(name, arguments, span, "String[]"); break;
                case "LIMIT":
                    if (arguments.Count == 1) Require(name, arguments, span, "Integer");
                    else Require(name, arguments, span, "Integer", "Integer");
                    break;
                case "ALLROWS": Require(name, arguments, span); break;
                case "ALIAS": Require(name, arguments, span, "String"); break;
                case "INNERJOIN":
                case "LEFTJOIN": Require(name, arguments, span, "String", "String", "String", "String"); break;
                case "PROJECTAS": Require(name, arguments, span, StringOrExpressionType(arguments, 0), "String"); break;
                case "GROUPBY": Require(name, arguments, span, ColumnNameType(arguments, 0)); break;
                case "HAVING": Require(name, arguments, span, ExpressionType); break;
                case "AGGREGATE":
                    if (arguments.Count == 3) Require(name, arguments, span, "String", "String", "String");
                    else Require(name, arguments, span, "String", "String", "String", "Boolean");
                    break;
                case "WITH": Require(name, arguments, span, "String", QueryType); break;
                case "UNION":
                case "UNIONALL":
                case "INTERSECT":
                case "EXCEPT": Require(name, arguments, span, QueryType); break;
                case "WINDOW":
                    CheckWindowArguments(name, arguments, span, ["String", "String", "String", WindowType]);
                    break;
            }
            return QueryType;
        }

        if (type == ExpressionType)
        {
            switch (method)
            {
                case "COMPARE": Require(name, arguments, span, "String", ValueOrExpressionType(arguments, 1)); break;
                case "AND":
                case "OR": Require(name, arguments, span, ExpressionType); break;
                case "IN":
                case "NOTIN":
                    Require(name, arguments, span, arguments.Count == 1 && arguments[0] == QueryType ? QueryType : "DBValue[]");
                    break;
                case "BETWEEN": Require(name, arguments, span, ValueOrExpressionType(arguments, 0), ValueOrExpressionType(arguments, 1)); break;
                case "AGGREGATE":
                    if (arguments.Count == 1) Require(name, arguments, span, "String");
                    else Require(name, arguments, span, "String", "Boolean");
                    break;
                case "WINDOW": CheckWindowArguments(name, arguments, span, ["String", WindowType]); break;
                case "OVER": Require(name, arguments, span, WindowType); break;
                default: Require(name, arguments, span); break;
            }
            return ExpressionType;
        }

        if (type == WindowType)
        {
            switch (method)
            {
                case "PARTITIONBY": Require(name, arguments, span, ColumnNameType(arguments, 0)); break;
                case "ORDERBY":
                    if (arguments.Count == 1) Require(name, arguments, span, "String");
                    else Require(name, arguments, span, "String", "Boolean");
                    break;
                case "ROWSBETWEEN":
                    if (arguments.Count != 2 || arguments.Any(argument => argument is not ("Integer" or "Integer?" or "Nothing")))
                        throw new BasicException(span, "RowsBetween expects two Integer? row bounds.");
                    break;
            }
            return WindowType;
        }

        if (type == ColumnType)
        {
            if (method == "WITHDEFAULT") Require(name, arguments, span, ValueType);
            else Require(name, arguments, span);
            return ColumnType;
        }

        if (type == TableType)
        {
            switch (method)
            {
                case "COLUMN":
                    if (arguments.Count == 1) Require(name, arguments, span, ColumnType);
                    else CheckColumnArguments(name, arguments, span);
                    break;
                case "PRIMARYKEY":
                case "UNIQUE":
                    Require(name, arguments, span, ColumnNameType(arguments, 0));
                    break;
                case "FOREIGNKEY":
                    string columns = ColumnNameType(arguments, 0);
                    string references = ColumnNameType(arguments, 2);
                    if (arguments.Count == 3) Require(name, arguments, span, columns, "String", references);
                    else Require(name, arguments, span, columns, "String", references, "String");
                    break;
            }
            return TableType;
        }

        if (IsSchemaOperation(name))
        {
            CheckSchemaArguments(name, arguments, span);
            return type == MigrationType ? MigrationType : "Void";
        }

        switch (method)
        {
            case "OPEN":
            case "CLOSE":
            case "RECALCULATE":
                Require(name, arguments, span);
                return "Void";
            case "CREATEWORKSHEET":
                if (arguments.Count == 1) Require(name, arguments, span, "String");
                else Require(name, arguments, span, "String", "String[]");
                return "Void";
            case "FORMATRANGE":
                Require(name, arguments, span, "String", "String", MapType);
                return "Void";
            case "SETSHAREDFORMULA":
            case "SETARRAYFORMULA":
                Require(name, arguments, span, "String", "String", "String");
                return "Void";
            case "CLEARARRAYFORMULA":
                Require(name, arguments, span, "String", "String");
                return "Void";
            case "SELECT":
                CheckReadArguments(name, arguments, span, target is not null);
                if (arguments.Count == 2 && target is not null &&
                    (SequenceElementType(target) is not { } row || !isEntity(row)))
                    throw new BasicException(span, "A database column-to-member mapping requires an entity projection.");
                return target is null ? RowsType : CheckProjection(target, true, isEntity, isEnum, span);
            case "SELECTONE":
                if (target is null) throw new BasicException(span, "SelectOne requires a result type argument (Of T).");
                CheckReadArguments(name, arguments, span, true);
                if (arguments.Count == 2 && !isEntity(target))
                    throw new BasicException(span, "A database column-to-member mapping requires an entity projection.");
                return CheckProjection(target, false, isEntity, isEnum, span);
            case "COUNT":
            case "EXISTS":
            case "DELETE":
                Require(name, arguments, span, QueryType);
                return method == "EXISTS" ? "Boolean" : "Integer";
            case "INSERT":
                CheckWriteArguments(name, arguments, span, "String", isEntity, many: false);
                return "Integer";
            case "INSERTMANY":
                CheckWriteArguments(name, arguments, span, "String", isEntity, many: true);
                return "Integer";
            case "UPDATE":
                CheckWriteArguments(name, arguments, span, QueryType, isEntity, many: false);
                return "Integer";
            case "INSERTRETURNING":
                if (target is null) throw new BasicException(span, "InsertReturning requires one result type argument (Of T).");
                if (arguments.Count is < 3 or > 4 || arguments[2] != "String[]")
                    throw new BasicException(span, "InsertReturning expects a table, values, returning columns and optional mapping.");
                CheckWriteArguments(name, arguments.Where((_, i) => i != 2).ToArray(), span, "String", isEntity, many: false);
                return CheckProjection(target, false, isEntity, isEnum, span);
            case "QUERYSQL":
            case "EXECUTESQL":
                if (arguments.Count == 1) Require(name, arguments, span, "String");
                else Require(name, arguments, span, "String", RowType);
                return method == "EXECUTESQL" ? "Integer" :
                    target is null ? RowsType : CheckProjection(target, true, isEntity, isEnum, span);
            case "TABLES":
                Require(name, arguments, span);
                return "String[]";
            case "COLUMNS":
                Require(name, arguments, span, "String");
                return "String[]";
            case "MIGRATE":
                Require(name, arguments, span, MigrationType);
                return "Boolean";
            case "SCHEMAVERSION":
                Require(name, arguments, span);
                return "Integer";
            case "TABLEEXISTS":
                Require(name, arguments, span, "String");
                return "Boolean";
            default: throw new InvalidOperationException($"Unknown database method '{name}'.");
        }
    }

    internal static string? SequenceElementType(string type)
    {
        if (type.EndsWith("[]", StringComparison.Ordinal))
            return type[..^2];
        return GenericTypeNames.TryParse(type, out var name, out var arguments) &&
            name.Equals("List", StringComparison.OrdinalIgnoreCase) && arguments.Count == 1 ? arguments[0] : null;
    }

    internal static bool IsSchemaOperation(string name) => name.ToUpperInvariant() is
        "CREATETABLE" or "ADDCOLUMN" or "CREATEINDEX" or "DROPTABLE" or "DROPCOLUMN" or "RENAMETABLE" or "RENAMECOLUMN";

    private static string ColumnNameType(IReadOnlyList<string> arguments, int index) =>
        arguments.Count > index && arguments[index] == "String" ? "String" : "String[]";

    private static string StringOrExpressionType(IReadOnlyList<string> arguments, int index) =>
        arguments.Count > index && arguments[index] == ExpressionType ? ExpressionType : "String";

    private static string ValueOrExpressionType(IReadOnlyList<string> arguments, int index) =>
        arguments.Count > index && arguments[index] == ValueType ? ValueType : ExpressionType;

    private static void CheckColumnArguments(string name, IReadOnlyList<string> arguments, SourceSpan span)
    {
        switch (arguments.Count)
        {
            case 2: Require(name, arguments, span, "String", "String"); break;
            case 3: Require(name, arguments, span, "String", "String", "Boolean"); break;
            default: Require(name, arguments, span, "String", "String", "Boolean", "Integer"); break;
        }
    }

    private static void CheckSchemaArguments(string name, IReadOnlyList<string> arguments, SourceSpan span)
    {
        switch (name.ToUpperInvariant())
        {
            case "CREATETABLE": Require(name, arguments, span, TableType); break;
            case "ADDCOLUMN": Require(name, arguments, span, "String", ColumnType); break;
            case "CREATEINDEX":
                string columns = ColumnNameType(arguments, 2);
                if (arguments.Count == 3) Require(name, arguments, span, "String", "String", columns);
                else Require(name, arguments, span, "String", "String", columns, "Boolean");
                break;
            case "DROPTABLE": Require(name, arguments, span, "String"); break;
            case "DROPCOLUMN":
            case "RENAMETABLE": Require(name, arguments, span, "String", "String"); break;
            case "RENAMECOLUMN": Require(name, arguments, span, "String", "String", "String"); break;
        }
    }

    private static string CheckProjection(string target, bool multiple, Func<string, bool> isEntity,
        Func<string, bool> isEnum, SourceSpan span)
    {
        string? row = multiple ? SequenceElementType(target) : target;
        if (row is null || !(row == RowType || isEntity(row) || IsScalarType(row, isEnum) && row != "Nothing"))
            throw new BasicException(span, multiple
                ? "A database query projection requires an array or List of supported scalar, DBValue, dictionary, class or record types."
                : "A single-row database projection requires a supported scalar, DBValue, dictionary, class or record type.");
        return target;
    }

    private static void CheckReadArguments(string name, IReadOnlyList<string> arguments, SourceSpan span, bool typed)
    {
        if (typed && arguments.Count == 2)
            Require(name, arguments, span, QueryType, MapType);
        else
            Require(name, arguments, span, QueryType);
    }

    private static void CheckWriteArguments(string name, IReadOnlyList<string> arguments, SourceSpan span,
        string first, Func<string, bool> isEntity, bool many)
    {
        if (arguments.Count is < 2 or > 3 || arguments[0] != first ||
            arguments.Count == 3 && arguments[2] != MapType)
            throw new BasicException(span, $"'{name}' expects {first}, row values and an optional column-to-member mapping.");
        string? row = many ? SequenceElementType(arguments[1]) : arguments[1];
        if (row is null || !(row == RowType || isEntity(row)))
            throw new BasicException(span, many
                ? $"'{name}' requires an array or List of dictionary, class or record values."
                : $"'{name}' requires a row dictionary, class or record value.");
        if (row == RowType && arguments.Count == 3)
            throw new BasicException(span, "A row dictionary already supplies column names and does not accept a mapping.");
    }

    private static void Require(string name, IReadOnlyList<string> arguments, SourceSpan span, params string[] expected)
    {
        if (arguments.Count != expected.Length)
            throw new BasicException(span, $"'{name}' expects {expected.Length} arguments, but received {arguments.Count}.");
        for (int i = 0; i < expected.Length; i++)
            if (arguments[i] != expected[i])
                throw new BasicException(span, $"Argument {i + 1} of '{name}' expects {expected[i]}, but received {arguments[i]}." + OptionalValues.Advice(expected[i], arguments[i]));
    }
}
