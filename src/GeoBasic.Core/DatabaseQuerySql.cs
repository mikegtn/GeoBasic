using System.Globalization;
using System.Text;

namespace GeoBasic.Core;

/// <summary>Shared SQL fragments for portable, identifier-quoted read queries.</summary>
internal static class DatabaseQuerySql
{
    // WITH belongs to the command itself, before an enclosing Count/Exists
    // SELECT. Rendering definitions first also retains one parameter sequence
    // in the same order as the text of the command.
    internal static string Read(DatabaseQuery query, DatabaseSchemaProvider provider,
        Func<string, string> quote, List<DatabaseValue> parameters, Func<string, string>? outer = null)
    {
        string prefix = query.CommonTables.Count == 0 ? "" : "WITH " +
            string.Join(", ", query.CommonTables.Select(table =>
                $"{quote(table.Name)} AS ({Body(table.Query, provider, quote, parameters, nested: true)})")) + " ";
        string body = Body(query, provider, quote, parameters, nested: outer is not null, counting: outer is not null);
        return prefix + (outer is null ? body : outer(body));
    }

    private static string Body(DatabaseQuery query, DatabaseSchemaProvider provider,
        Func<string, string> quote, List<DatabaseValue> parameters, bool nested = false, bool counting = false)
    {
        if (query.SetOperations.Count > 0)
            return Compound(query, provider, quote, parameters, nested || counting);
        string projection = counting ? "1" : Projection(query, provider, quote, parameters, nested);
        return Select(query, projection, provider, quote, parameters, nested);
    }

    private static string Compound(DatabaseQuery query, DatabaseSchemaProvider provider,
        Func<string, string> quote, List<DatabaseValue> parameters, bool nested)
    {
        // SQLite uses equal precedence for compound operators. Other engines
        // give INTERSECT higher precedence. Isolate accumulated and nested
        // compounds so that every provider groups the builder operations the
        // same way, and isolate paginated operands to retain their limits.
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddNames(DatabaseQuery branch)
        {
            usedNames.Add(branch.Table);
            if (branch.BaseAlias is not null) usedNames.Add(branch.BaseAlias);
            foreach (var join in branch.Joins) usedNames.Add(join.Alias);
            foreach (var table in branch.CommonTables) usedNames.Add(table.Name);
            foreach (var operation in branch.SetOperations) AddNames(operation.Query);
        }
        AddNames(query);
        string UniqueAlias(string stem)
        {
            string name = stem;
            for (int suffix = 1; !usedNames.Add(name); suffix++)
                name = stem + suffix.ToString(CultureInfo.InvariantCulture);
            return quote(name);
        }
        string leftAlias = UniqueAlias("geobasic_set_left");
        string rightAlias = UniqueAlias("geobasic_set_right");
        string resultAlias = UniqueAlias("geobasic_set_rows");
        string left = Body(query.WithoutGlobalClauses(), provider, quote, parameters, nested: true);
        for (int index = 0; index < query.SetOperations.Count; index++)
        {
            var operation = query.SetOperations[index];
            string keyword = operation.Kind switch
            {
                DatabaseSetKind.Union => "UNION",
                DatabaseSetKind.UnionAll => "UNION ALL",
                DatabaseSetKind.Intersect => "INTERSECT",
                DatabaseSetKind.Except => "EXCEPT",
                _ => throw new InvalidOperationException("Unsupported database set operation.")
            };
            string right = Body(operation.Query, provider, quote, parameters, nested: true);
            if (index > 0) left = $"SELECT * FROM ({left}) AS {leftAlias}";
            if (operation.Query.LimitCount.HasValue || operation.Query.SetOperations.Count > 0)
                right = $"SELECT * FROM ({right}) AS {rightAlias}";
            // PostgreSQL resolves an untyped NULL projected in a standalone
            // derived query to text. Keep simple SELECT operands together so
            // their result types can be inferred jointly by the set operator.
            left = $"{left} {keyword} {right}";
        }

        string select = provider == DatabaseSchemaProvider.SQLServer && query.LimitCount == 0
            ? "SELECT TOP (0) *" : "SELECT *";
        var sql = new StringBuilder($"{select} FROM ({left}) AS {resultAlias}");
        AppendOrderAndLimit(sql, query, provider, parameters, nested, order =>
        {
            if (order.Expression is not null)
                throw new InvalidOperationException("A compound query must order by its output column names.");
            return quote(order.Column);
        });
        return sql.ToString();
    }

    internal static string Projection(DatabaseQuery query, DatabaseSchemaProvider provider,
        Func<string, string> quote, List<DatabaseValue> parameters, bool nested = false)
    {
        if (query.Projections.Count == 0)
        {
            if (query.Joins.Count > 0)
                throw new InvalidOperationException("Select on a joined query requires an explicit projection.");
            return "*";
        }

        return string.Join(", ", query.Projections.Select(projection =>
        {
            string column = projection.Expression is null ? Column(query, projection.Column, quote, nested) :
                Expression(query, projection.Expression, provider, quote, parameters, nested);
            return projection.OutputAlias is null ? column : column + " AS " + quote(projection.OutputAlias);
        }));
    }

    internal static string Select(DatabaseQuery query, string projection, DatabaseSchemaProvider provider,
        Func<string, string> quote, List<DatabaseValue> parameters, bool nested = false)
    {
        bool counting = projection == "1";
        bool sqlServer = provider == DatabaseSchemaProvider.SQLServer;
        // COUNT/EXISTS count the rows of the query, including the one implicit
        // group returned by an ungrouped aggregate even on empty input.
        if (counting && query.IsGrouped && query.GroupColumns.Count == 0)
            projection = sqlServer ? "COUNT_BIG(*)" : "COUNT(*)";
        if (counting && sqlServer)
            projection += " AS [geobasic_row]";

        string select = sqlServer && query.LimitCount == 0 ? "SELECT TOP (0) " : "SELECT ";
        var sql = new StringBuilder($"{select}{projection} FROM {From(query, quote)}");
        AppendPredicates(sql, query, provider, quote, parameters, nested);
        if (query.GroupColumns.Count > 0)
            sql.Append(" GROUP BY ").AppendJoin(", ", query.GroupColumns.Select(column => Column(query, column, quote, nested)));
        if (query.HavingFilters.Count > 0)
            sql.Append(" HAVING ").AppendJoin(" AND ", query.HavingFilters.Select(filter => Expression(query, filter, provider, quote, parameters, nested)));

        // Order without a limit cannot affect an enclosing COUNT/EXISTS or the
        // contents of a subquery. SQL Server disallows this order syntax there.
        AppendOrderAndLimit(sql, query, provider, parameters, counting || nested, order =>
        {
            if (order.Expression is not null)
                return Expression(query, order.Expression, provider, quote, parameters, nested);
            if (query.WindowOrderProjection(order.Column) is { } windowProjection)
                return counting
                    ? Expression(query, windowProjection.Expression!, provider, quote, parameters, nested)
                    : quote(windowProjection.OutputAlias!);
            return Column(query, order.Column, quote, nested);
        });
        return sql.ToString();
    }

    private static void AppendOrderAndLimit(StringBuilder sql, DatabaseQuery query, DatabaseSchemaProvider provider,
        List<DatabaseValue> parameters, bool nested, Func<DatabaseOrder, string> orderExpression)
    {
        bool sqlServer = provider == DatabaseSchemaProvider.SQLServer;
        bool needsOrder = query.Orders.Count > 0 && (!nested || query.LimitCount > 0);
        if (needsOrder || sqlServer && query.LimitCount > 0)
        {
            sql.Append(" ORDER BY ");
            if (query.Orders.Count == 0)
                sql.Append("(SELECT NULL)");
            else
                sql.AppendJoin(", ", query.Orders.Select(order => orderExpression(order) +
                    (order.Descending ? " DESC" : " ASC")));
        }

        if (query.LimitCount is long limit)
        {
            if (sqlServer)
            {
                if (limit > 0)
                {
                    sql.Append(" OFFSET ").Append(Bind(parameters, new DatabaseValue(query.Offset))).Append(" ROWS");
                    sql.Append(" FETCH NEXT ").Append(Bind(parameters, new DatabaseValue(limit))).Append(" ROWS ONLY");
                }
            }
            else
            {
                sql.Append(" LIMIT ").Append(Bind(parameters, new DatabaseValue(limit)));
                if (query.Offset > 0)
                    sql.Append(" OFFSET ").Append(Bind(parameters, new DatabaseValue(query.Offset)));
            }
        }
    }

    internal static void AppendPredicates(StringBuilder sql, DatabaseQuery query, DatabaseSchemaProvider provider,
        Func<string, string> quote, List<DatabaseValue> parameters, bool nested = false)
    {
        if (!query.HasFilters)
            return;

        var predicates = query.Predicates.Select(predicate =>
        {
            string column = Column(query, predicate.Column, quote, nested);
            return predicate.Operation is "IS NULL" or "IS NOT NULL" ? $"{column} {predicate.Operation}" :
                $"{column} {predicate.Operation} {Bind(parameters, predicate.Value)}";
        });
        sql.Append(" WHERE ").AppendJoin(" AND ", predicates.Concat(query.ExpressionFilters.Select(filter =>
            Expression(query, filter, provider, quote, parameters, nested))));
    }

    private static string Expression(DatabaseQuery query, DatabaseExpression expression, DatabaseSchemaProvider provider,
        Func<string, string> quote, List<DatabaseValue> parameters, bool nested)
    {
        string Render(DatabaseExpression child) => Expression(query, child, provider, quote, parameters, nested);
        string Subquery(DatabaseQuery inner, bool exists = false) =>
            Body(inner, provider, quote, parameters, nested: true, counting: exists);

        switch (expression)
        {
            case DatabaseColumnExpression column:
                if (!column.IsOuter)
                    return Column(query, column.Column, quote, nested);
                // Resolve has already checked the immediate enclosing query's
                // alias, physical column name, and alias shadowing.
                int separator = column.Column.IndexOf('.');
                if (separator < 1 || separator == column.Column.Length - 1)
                    throw new InvalidOperationException("Outer column references require an alias.column name.");
                return quote(column.Column[..separator]) + "." + quote(column.Column[(separator + 1)..]);
            case DatabaseLiteralExpression literal:
                return literal.Value.Kind == "Null" ? "NULL" : Bind(parameters, literal.Value);
            case DatabaseAggregateExpression aggregate:
                return Aggregate(aggregate, provider, Render);
            case DatabaseWindowExpression window:
                return Window(query, window, provider, quote, parameters, nested, Render);
            case DatabaseComparisonExpression comparison:
                string operation = comparison.Operation.ToUpperInvariant();
                if (operation is not ("=" or "<>" or "<" or "<=" or ">" or ">=" or "LIKE" or "NOT LIKE"))
                    throw new InvalidOperationException("Unsupported database comparison operator.");
                return $"({Render(comparison.Left)} {operation} {Render(comparison.Right)})";
            case DatabaseLogicalExpression logical:
                string logicalOperator = logical.Operation.ToUpperInvariant();
                if (logicalOperator is not ("AND" or "OR"))
                    throw new InvalidOperationException("Unsupported database logical operator.");
                return $"({Render(logical.Left)} {logicalOperator} {Render(logical.Right)})";
            case DatabaseNotExpression not:
                return $"(NOT {Render(not.Operand)})";
            case DatabaseNullTestExpression nullTest:
                return $"({Render(nullTest.Operand)} IS {(nullTest.Negated ? "NOT " : "")}NULL)";
            case DatabaseBetweenExpression between:
                return $"({Render(between.Operand)} BETWEEN {Render(between.Lower)} AND {Render(between.Upper)})";
            case DatabaseInExpression membership:
                if (membership.Query is null && membership.Values.Count == 0)
                    return membership.Negated ? "(1 = 1)" : "(1 = 0)";
                string operand = Render(membership.Operand);
                string values = membership.Query is null ? string.Join(", ", membership.Values.Select(Render)) : Subquery(membership.Query);
                // MySQL rejects LIMIT directly in an IN subquery. The single
                // projected column of the derived result has the same values,
                // including NULL, and retains ordering/pagination in the inner query.
                if (provider == DatabaseSchemaProvider.MySQL && membership.Query?.LimitCount is not null)
                    values = $"SELECT * FROM ({values}) AS {quote("geobasic_in_rows")}";
                return $"({operand} {(membership.Negated ? "NOT " : "")}IN ({values}))";
            case DatabaseExistsExpression exists:
                return $"(EXISTS ({Subquery(exists.Query, exists: true)}))";
            case DatabaseSubqueryExpression scalar:
                return $"({Subquery(scalar.Query)})";
            default:
                throw new InvalidOperationException("Unsupported database expression.");
        }
    }

    private static string Aggregate(DatabaseAggregateExpression aggregate, DatabaseSchemaProvider provider,
        Func<DatabaseExpression, string> render)
    {
        string function = aggregate.Function.ToUpperInvariant();
        if (function is not ("COUNT" or "SUM" or "AVG" or "MIN" or "MAX"))
            throw new InvalidOperationException("Unsupported database aggregate function.");
        string operand = aggregate.Operand is null ? "*" : render(aggregate.Operand);
        string distinct = aggregate.Distinct ? "DISTINCT " : "";
        if (function == "COUNT" && provider == DatabaseSchemaProvider.SQLServer)
            function = "COUNT_BIG";
        if (function == "AVG" && provider == DatabaseSchemaProvider.SQLServer)
        {
            // SQL Server AVG over bigint truncates fractions. AVG DISTINCT
            // must also deduplicate before any float conversion; otherwise
            // different large integers that round alike could be merged.
            if (aggregate.Distinct)
                return $"(CAST(SUM(DISTINCT {operand}) AS FLOAT(53)) / NULLIF(COUNT_BIG(DISTINCT {operand}), 0))";
            operand = $"CAST({operand} AS FLOAT(53))";
        }

        string sql = $"{function}({distinct}{operand})";
        if (function == "AVG")
        {
            // PostgreSQL and MySQL return exact decimal averages for integer
            // inputs. Convert the result, preserving DISTINCT before conversion.
            if (provider == DatabaseSchemaProvider.PostgreSQL)
                sql = $"CAST({sql} AS DOUBLE PRECISION)";
            else if (provider == DatabaseSchemaProvider.MySQL)
                sql = $"CAST({sql} AS DOUBLE)";
        }
        return sql;
    }

    private static string Window(DatabaseQuery query, DatabaseWindowExpression expression, DatabaseSchemaProvider provider,
        Func<string, string> quote, List<DatabaseValue> parameters, bool nested, Func<DatabaseExpression, string> render)
    {
        string function = expression.Function.ToUpperInvariant();
        if (function is not ("ROW_NUMBER" or "RANK" or "DENSE_RANK" or "LAG" or "LEAD" or
            "FIRST_VALUE" or "LAST_VALUE" or "COUNT" or "SUM" or "AVG" or "MIN" or "MAX"))
            throw new InvalidOperationException("Unsupported database window function.");

        string arguments = expression.Operand is null ? "*" : render(expression.Operand);
        if (function is "ROW_NUMBER" or "RANK" or "DENSE_RANK")
            arguments = "";
        else if (function is "LAG" or "LEAD")
        {
            // An offset is grammar rather than an arbitrary expression. An
            // integer literal has portable types for PostgreSQL's integer
            // overload and MySQL's nonnegative-literal restriction.
            if (expression.Offset is not null || expression.DefaultValue is not null)
                arguments += ", " + (expression.Offset ?? 1).ToString(CultureInfo.InvariantCulture);
            if (expression.DefaultValue is { } value)
                arguments += ", " + (value.Kind == "Null" ? "NULL" : Bind(parameters, value));
        }
        else if (function == "AVG" && provider == DatabaseSchemaProvider.SQLServer)
            arguments = $"CAST({arguments} AS FLOAT(53))";

        string nativeFunction = function == "COUNT" && provider == DatabaseSchemaProvider.SQLServer ? "COUNT_BIG" : function;
        var clauses = new List<string>();
        var window = expression.Window;
        if (window.PartitionColumns.Count > 0)
            clauses.Add("PARTITION BY " + string.Join(", ", window.PartitionColumns.Select(column => Column(query, column, quote, nested))));
        if (window.Orders.Count > 0)
            clauses.Add("ORDER BY " + string.Join(", ", window.Orders.Select(order =>
                Column(query, order.Column, quote, nested) + (order.Descending ? " DESC" : " ASC"))));
        if (window.HasFrame)
            clauses.Add($"ROWS BETWEEN {FrameBoundary(window.Start, true)} AND {FrameBoundary(window.End, false)}");

        string sql = $"{nativeFunction}({arguments}) OVER ({string.Join(" ", clauses)})";
        if (function == "AVG")
        {
            if (provider == DatabaseSchemaProvider.PostgreSQL)
                sql = $"CAST({sql} AS DOUBLE PRECISION)";
            else if (provider == DatabaseSchemaProvider.MySQL)
                sql = $"CAST({sql} AS DOUBLE)";
        }
        return sql;
    }

    private static string FrameBoundary(long? offset, bool start)
    {
        if (!offset.HasValue) return start ? "UNBOUNDED PRECEDING" : "UNBOUNDED FOLLOWING";
        if (offset.Value == 0) return "CURRENT ROW";
        if (offset.Value < 0) return checked(-offset.Value).ToString(CultureInfo.InvariantCulture) + " PRECEDING";
        return offset.Value.ToString(CultureInfo.InvariantCulture) + " FOLLOWING";
    }

    private static string Bind(List<DatabaseValue> parameters, DatabaseValue value)
    {
        string name = "@p" + parameters.Count.ToString(CultureInfo.InvariantCulture);
        parameters.Add(value);
        return name;
    }

    internal static string From(DatabaseQuery query, Func<string, string> quote)
    {
        var sql = new StringBuilder(quote(query.Table));
        if (query.BaseAlias is not null)
            sql.Append(" AS ").Append(quote(query.BaseAlias));

        foreach (var join in query.Joins)
        {
            sql.Append(join.Kind == DatabaseJoinKind.Inner ? " INNER JOIN " : " LEFT JOIN ");
            sql.Append(quote(join.Table)).Append(" AS ").Append(quote(join.Alias));
            sql.Append(" ON ").Append(Column(query, join.LeftColumn, quote));
            sql.Append(" = ").Append(Column(query, join.RightColumn, quote));
        }
        return sql.ToString();
    }

    internal static string Column(DatabaseQuery query, string column, Func<string, string> quote, bool nested = false)
    {
        var reference = query.Reference(column);
        // An unqualified misspelled local column inside a subquery can bind
        // silently to the enclosing table. Correlation must always use Outer().
        string? qualifier = reference.Alias ?? (nested ? query.Table : null);
        return qualifier is null ? quote(reference.Name) : quote(qualifier) + "." + quote(reference.Name);
    }
}
