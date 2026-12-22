namespace GeoBasic.Core;

public sealed partial record DatabaseQuery
{
    public IReadOnlyList<DatabaseExpression> ExpressionFilters { get; private init; } = Array.Empty<DatabaseExpression>();
    public IReadOnlyList<string> GroupColumns { get; private init; } = Array.Empty<string>();
    public IReadOnlyList<DatabaseExpression> HavingFilters { get; private init; } = Array.Empty<DatabaseExpression>();

    public bool RequiresAdvancedQuerySupport => ExpressionFilters.Count > 0 || GroupColumns.Count > 0 || HavingFilters.Count > 0 ||
        Projections.Any(projection => projection.Expression is not null) || Orders.Any(order => order.Expression is not null);

    public bool HasFilters => Predicates.Count > 0 || ExpressionFilters.Count > 0;

    public bool HasWriteIncompatibleShape => RequiresJoinedQuerySupport || Projections.Count > 0 || Orders.Count > 0 || LimitCount is not null ||
        GroupColumns.Count > 0 || HavingFilters.Count > 0 || ExpressionFilters.Any(expression => expression.ContainsSubquery);

    public bool IsGrouped => GroupColumns.Count > 0 || HasAggregateProjection ||
        HavingFilters.Any(expression => expression.ContainsAggregate) || Orders.Any(order => order.Expression?.ContainsAggregate == true);

    internal bool HasAggregateProjection => Projections.Any(projection => projection.Expression?.ContainsAggregate == true);

    public DatabaseQuery Where(DatabaseExpression expression)
    {
        DatabaseExpression.RequirePredicate(expression);
        return this with { ExpressionFilters = Append(ExpressionFilters, expression) };
    }

    public DatabaseQuery ProjectAs(DatabaseExpression expression, string alias)
    {
        DatabaseExpression.RequireScalar(expression);
        ValidateIdentifier(alias);
        var projection = new DatabaseProjection("", alias) { Expression = expression };
        return WithProjections(Projections.Append(projection).ToArray());
    }

    public DatabaseQuery Aggregate(string function, string column, string alias, bool distinct = false) =>
        ProjectAs(DatabaseExpression.Column(column).Aggregate(function, distinct), alias);

    public DatabaseQuery GroupBy(string column) => GroupBy([column]);

    public DatabaseQuery GroupBy(IReadOnlyList<string> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var groups = GroupColumns.ToList();
        foreach (string column in columns)
        {
            Reference(column);
            if (!groups.Any(existing => SameColumn(existing, column))) groups.Add(column);
        }
        return this with { GroupColumns = Array.AsReadOnly(groups.ToArray()) };
    }

    public DatabaseQuery Having(DatabaseExpression expression)
    {
        DatabaseExpression.RequirePredicate(expression);
        return this with { HavingFilters = Append(HavingFilters, expression) };
    }

    public DatabaseQuery OrderBy(DatabaseExpression expression, bool descending = false)
    {
        DatabaseExpression.RequireScalar(expression);
        return this with { Orders = Append(Orders, new DatabaseOrder("", descending) { Expression = expression }) };
    }

    /// <summary>Validates the query shape before it can execute on any database provider.</summary>
    public void ValidateRead(bool projectionRequired = true) => ValidateRead(projectionRequired, null, 0);

    private sealed record OuterScope(DatabaseQuery Query, bool GroupedClause);

    private void ValidateRead(bool projectionRequired, OuterScope? outer, int depth)
    {
        CheckNesting(depth);
        ValidateReferences();
        bool grouped = IsGrouped;
        if (projectionRequired && Projections.Count == 0 && (Joins.Count > 0 || grouped))
            throw new InvalidOperationException("Select on a joined or grouped query requires an explicit projection.");
        if (HavingFilters.Count > 0 && !grouped)
            throw new InvalidOperationException("Having requires GroupBy or an aggregate expression.");
        if (GroupColumns.Count == 0 && grouped && !HasAggregateProjection && (projectionRequired || Projections.Count > 0))
            throw new InvalidOperationException("An aggregate query without GroupBy must project an aggregate.");

        foreach (var expression in ExpressionFilters)
        {
            DatabaseExpression.RequirePredicate(expression);
            ValidateExpression(expression, false, false, false, outer, depth + 1);
        }
        foreach (var projection in Projections)
        {
            if (projection.Expression is null)
                ValidateColumn(projection.Column, grouped);
            else
            {
                DatabaseExpression.RequireScalar(projection.Expression);
                ValidateExpression(projection.Expression, true, grouped, false, outer, depth + 1);
            }
        }
        foreach (var expression in HavingFilters)
        {
            DatabaseExpression.RequirePredicate(expression);
            ValidateExpression(expression, true, grouped, false, outer, depth + 1);
        }
        foreach (var order in Orders)
        {
            if (order.Expression is null)
                ValidateColumn(order.Column, grouped);
            else
            {
                DatabaseExpression.RequireScalar(order.Expression);
                ValidateExpression(order.Expression, true, grouped, false, outer, depth + 1);
            }
        }
    }

    private void ValidateExpression(DatabaseExpression expression, bool aggregatesAllowed, bool groupedClause, bool insideAggregate,
        OuterScope? outer, int depth)
    {
        CheckNesting(depth);
        switch (expression)
        {
            case DatabaseColumnExpression { IsOuter: true } column:
                ValidateOuterColumn(column.Column, outer);
                return;
            case DatabaseColumnExpression column:
                ValidateColumn(column.Column, groupedClause && !insideAggregate);
                return;
            case DatabaseAggregateExpression aggregate:
                if (!aggregatesAllowed || insideAggregate)
                    throw new InvalidOperationException("Aggregate expressions are not allowed in Where or inside another aggregate.");
                if (aggregate.Operand is not null)
                    ValidateExpression(aggregate.Operand, aggregatesAllowed, groupedClause, true, outer, depth + 1);
                return;
            case DatabaseSubqueryExpression subquery:
                ValidateSubquery(subquery.Query, true, true, groupedClause && !insideAggregate, depth + 1);
                return;
            case DatabaseExistsExpression exists:
                ValidateSubquery(exists.Query, false, false, groupedClause && !insideAggregate, depth + 1);
                return;
            case DatabaseInExpression { Query: not null } membership:
                ValidateSubquery(membership.Query, true, false, groupedClause && !insideAggregate, depth + 1);
                break;
        }

        foreach (var child in expression.Children())
            ValidateExpression(child, aggregatesAllowed, groupedClause, insideAggregate, outer, depth + 1);
    }

    private void ValidateSubquery(DatabaseQuery query, bool singleColumn, bool singleRow, bool groupedClause, int depth)
    {
        if (singleColumn && query.Projections.Count != 1)
            throw new InvalidOperationException("A scalar or In subquery requires exactly one projected column.");
        if (singleRow && query.LimitCount is not (0 or 1) && !(query.GroupColumns.Count == 0 && query.HasAggregateProjection))
            throw new InvalidOperationException("A scalar subquery requires Limit(1) or a single ungrouped aggregate projection.");
        query.ValidateRead(singleColumn, new OuterScope(this, groupedClause), depth);
    }

    private void ValidateOuterColumn(string column, OuterScope? scope)
    {
        if (scope is null)
            throw new InvalidOperationException("An outer reference requires an enclosing query.");
        var reference = SplitQualifiedReference(column);
        scope.Query.ResolveAlias(reference.Alias);
        if ((BaseAlias ?? Table).Equals(reference.Alias, StringComparison.OrdinalIgnoreCase) ||
            Joins.Any(join => join.Alias.Equals(reference.Alias, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Outer alias '{reference.Alias}' is shadowed by a table in the subquery.");
        scope.Query.ValidateColumn(column, scope.GroupedClause);
    }

    private void ValidateColumn(string column, bool groupedClause)
    {
        Reference(column);
        if (groupedClause && !GroupColumns.Any(group => SameColumn(group, column)))
            throw new InvalidOperationException($"Column '{column}' must appear in GroupBy or an aggregate expression.");
    }

    private bool SameColumn(string left, string right)
    {
        var a = Reference(left);
        var b = Reference(right);
        return string.Equals(a.Alias, b.Alias, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
    }

    private static void CheckNesting(int depth)
    {
        if (depth > 256)
            throw new InvalidOperationException("Database expression and subquery nesting exceeds the supported depth.");
    }
}
