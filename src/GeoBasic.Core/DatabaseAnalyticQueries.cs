namespace GeoBasic.Core;

public sealed record DatabaseCommonTable(string Name, DatabaseQuery Query);
public enum DatabaseSetKind { Union, UnionAll, Intersect, Except }
public sealed record DatabaseSetOperation(DatabaseSetKind Kind, DatabaseQuery Query);

public sealed partial record DatabaseQuery
{
    public IReadOnlyList<DatabaseCommonTable> CommonTables { get; private init; } = Array.Empty<DatabaseCommonTable>();
    public IReadOnlyList<DatabaseSetOperation> SetOperations { get; private init; } = Array.Empty<DatabaseSetOperation>();

    /// <summary>The explicit projected column or alias names in result order.</summary>
    public IReadOnlyList<string> OutputColumns => Array.AsReadOnly(Projections.Select(projection =>
        projection.OutputAlias ?? Reference(projection.Column).Name).ToArray());

    /// <summary>True when this query or a subquery uses common tables, windows or set operations.</summary>
    public bool RequiresAnalyticQuerySupport
    {
        get
        {
            // Walk the immutable query graph, including subqueries. Keep the
            // capability check iterative so it does not pre-empt depth validation.
            var queries = new Stack<DatabaseQuery>();
            var seenQueries = new HashSet<DatabaseQuery>(ReferenceEqualityComparer.Instance);
            var seenExpressions = new HashSet<DatabaseExpression>(ReferenceEqualityComparer.Instance);
            queries.Push(this);
            while (queries.TryPop(out var query))
            {
                if (!seenQueries.Add(query)) continue;
                if (query.CommonTables.Count > 0 || query.SetOperations.Count > 0) return true;
                var expressions = new Stack<DatabaseExpression>(query.Expressions());
                while (expressions.TryPop(out var expression))
                {
                    if (!seenExpressions.Add(expression)) continue;
                    if (expression is DatabaseWindowExpression) return true;
                    switch (expression)
                    {
                        case DatabaseSubqueryExpression subquery: queries.Push(subquery.Query); break;
                        case DatabaseExistsExpression exists: queries.Push(exists.Query); break;
                        case DatabaseInExpression { Query: not null } membership: queries.Push(membership.Query); break;
                    }
                    foreach (var child in expression.Children()) expressions.Push(child);
                }
            }
            return false;
        }
    }

    private IEnumerable<DatabaseExpression> Expressions() => ExpressionFilters.Concat(HavingFilters)
        .Concat(Projections.Select(projection => projection.Expression).OfType<DatabaseExpression>())
        .Concat(Orders.Select(order => order.Expression).OfType<DatabaseExpression>());

    public DatabaseQuery With(string name, DatabaseQuery definition)
    {
        ValidateIdentifier(name);
        ArgumentNullException.ThrowIfNull(definition);
        if (CommonTables.Any(table => table.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Common table '{name}' is already defined.");
        return this with { CommonTables = Append(CommonTables, new DatabaseCommonTable(name, definition)) };
    }

    public DatabaseQuery Union(DatabaseQuery other) => Set(DatabaseSetKind.Union, other);
    public DatabaseQuery UnionAll(DatabaseQuery other) => Set(DatabaseSetKind.UnionAll, other);
    public DatabaseQuery Intersect(DatabaseQuery other) => Set(DatabaseSetKind.Intersect, other);
    public DatabaseQuery Except(DatabaseQuery other) => Set(DatabaseSetKind.Except, other);

    private DatabaseQuery Set(DatabaseSetKind kind, DatabaseQuery other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return this with { SetOperations = Append(SetOperations, new DatabaseSetOperation(kind, other)) };
    }

    public DatabaseQuery Window(string function, string column, string alias, DatabaseWindow window,
        long? offset = null, DatabaseValue? defaultValue = null) =>
        ProjectAs(DatabaseExpression.Column(column).Window(function, window, offset, defaultValue), alias);

    internal DatabaseProjection? WindowOrderProjection(string column) =>
        column is not null && !column.Contains('.') ? Projections.FirstOrDefault(projection =>
            projection.Expression is DatabaseWindowExpression &&
            string.Equals(projection.OutputAlias, column, StringComparison.OrdinalIgnoreCase)) : null;

    // The initial branch of a compound statement has its own predicates and
    // projection but shares the statement's global CTEs, ordering and limit.
    internal DatabaseQuery WithoutGlobalClauses() => this with
    {
        CommonTables = Array.Empty<DatabaseCommonTable>(),
        SetOperations = Array.Empty<DatabaseSetOperation>(),
        Orders = Array.Empty<DatabaseOrder>(),
        LimitCount = null,
        Offset = 0
    };
}
