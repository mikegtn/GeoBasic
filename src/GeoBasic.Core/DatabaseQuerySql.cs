using System.Globalization;
using System.Text;

namespace GeoBasic.Core;

/// <summary>Shared SQL fragments for portable, identifier-quoted read queries.</summary>
internal static class DatabaseQuerySql
{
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
        bool needsOrder = query.Orders.Count > 0 && (!counting && !nested || query.LimitCount > 0);
        if (needsOrder || sqlServer && query.LimitCount > 0)
        {
            sql.Append(" ORDER BY ");
            if (query.Orders.Count == 0)
                sql.Append("(SELECT NULL)");
            else
                sql.AppendJoin(", ", query.Orders.Select(order =>
                    (order.Expression is null ? Column(query, order.Column, quote, nested) : Expression(query, order.Expression, provider, quote, parameters, nested)) +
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
        return sql.ToString();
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
        string Subquery(DatabaseQuery inner, bool exists = false) => Select(inner,
            exists ? "1" : Projection(inner, provider, quote, parameters, nested: true), provider, quote, parameters, nested: true);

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
