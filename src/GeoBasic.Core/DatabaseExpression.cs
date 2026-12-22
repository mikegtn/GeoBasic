namespace GeoBasic.Core;

/// <summary>An immutable SQL expression, built from identifiers and parameterised values.</summary>
public abstract record DatabaseExpression
{
    private protected DatabaseExpression() { }

    public static DatabaseExpression Column(string column)
    {
        DatabaseQuery.ValidateIdentifier(column);
        return new DatabaseColumnExpression(column, false);
    }

    public static DatabaseExpression Value(DatabaseValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new DatabaseLiteralExpression(value);
    }

    public static DatabaseExpression Scalar(DatabaseQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return new DatabaseSubqueryExpression(query);
    }

    public string Kind => this switch
    {
        DatabaseColumnExpression => "Column",
        DatabaseLiteralExpression => "Literal",
        DatabaseAggregateExpression => "Aggregate",
        DatabaseWindowExpression => "Window",
        DatabaseComparisonExpression => "Comparison",
        DatabaseLogicalExpression => "Logical",
        DatabaseNotExpression => "Not",
        DatabaseNullTestExpression => "NullTest",
        DatabaseInExpression => "In",
        DatabaseBetweenExpression => "Between",
        DatabaseSubqueryExpression => "Subquery",
        DatabaseExistsExpression => "Exists",
        _ => throw new InvalidOperationException("Unknown database expression.")
    };

    public DatabaseExpression Compare(string operation, DatabaseValue other) => Compare(operation, Value(other));

    public DatabaseExpression Compare(string operation, DatabaseExpression other)
    {
        RequireScalar(this);
        RequireScalar(other);
        ArgumentNullException.ThrowIfNull(operation);
        string normalized = operation.Trim().ToUpperInvariant();
        normalized = normalized == "!=" ? "<>" : normalized;
        if (normalized is not ("=" or "<>" or "<" or "<=" or ">" or ">=" or "LIKE" or "NOT LIKE"))
            throw new InvalidOperationException($"Unsupported database comparison operator '{operation}'.");

        if (IsNullLiteral(this) || IsNullLiteral(other))
        {
            if (normalized is not ("=" or "<>"))
                throw new InvalidOperationException("Only equality and inequality can compare with a database NULL.");
            var operand = IsNullLiteral(other) ? this : other;
            return new DatabaseNullTestExpression(operand, normalized == "<>");
        }
        return new DatabaseComparisonExpression(this, normalized, other);
    }

    public DatabaseExpression And(DatabaseExpression other) => Logical("AND", other);
    public DatabaseExpression Or(DatabaseExpression other) => Logical("OR", other);

    private DatabaseExpression Logical(string operation, DatabaseExpression other)
    {
        RequirePredicate(this);
        RequirePredicate(other);
        return new DatabaseLogicalExpression(operation, this, other);
    }

    public DatabaseExpression Not()
    {
        RequirePredicate(this);
        return new DatabaseNotExpression(this);
    }

    public DatabaseExpression IsNull() => NullTest(false);
    public DatabaseExpression IsNotNull() => NullTest(true);

    private DatabaseExpression NullTest(bool negated)
    {
        RequireScalar(this);
        return new DatabaseNullTestExpression(this, negated);
    }

    public DatabaseExpression In(IReadOnlyList<DatabaseValue> values) => Membership(values, false);
    public DatabaseExpression NotIn(IReadOnlyList<DatabaseValue> values) => Membership(values, true);
    public DatabaseExpression In(DatabaseQuery query) => Membership(query, false);
    public DatabaseExpression NotIn(DatabaseQuery query) => Membership(query, true);

    private DatabaseExpression Membership(IReadOnlyList<DatabaseValue> values, bool negated)
    {
        RequireScalar(this);
        ArgumentNullException.ThrowIfNull(values);
        return new DatabaseInExpression(this, Array.AsReadOnly(values.Select(Value).ToArray()), null, negated);
    }

    private DatabaseExpression Membership(DatabaseQuery query, bool negated)
    {
        RequireScalar(this);
        ArgumentNullException.ThrowIfNull(query);
        return new DatabaseInExpression(this, Array.Empty<DatabaseExpression>(), query, negated);
    }

    public DatabaseExpression Between(DatabaseValue lower, DatabaseValue upper) => Between(Value(lower), Value(upper));
    public DatabaseExpression Between(DatabaseExpression lower, DatabaseValue upper) => Between(lower, Value(upper));
    public DatabaseExpression Between(DatabaseValue lower, DatabaseExpression upper) => Between(Value(lower), upper);

    public DatabaseExpression Between(DatabaseExpression lower, DatabaseExpression upper)
    {
        RequireScalar(this);
        RequireScalar(lower);
        RequireScalar(upper);
        return new DatabaseBetweenExpression(this, lower, upper);
    }

    public DatabaseExpression Aggregate(string function, bool distinct = false)
    {
        RequireScalar(this);
        ArgumentNullException.ThrowIfNull(function);
        string normalized = function.Trim().ToUpperInvariant();
        if (normalized is not ("COUNT" or "SUM" or "AVG" or "MIN" or "MAX"))
            throw new InvalidOperationException($"Unsupported database aggregate function '{function}'.");
        if (ContainsAggregate || ContainsSubquery || ContainsWindow || this is DatabaseColumnExpression { IsOuter: true })
            throw new InvalidOperationException("Aggregate operands cannot contain aggregates, windows, subqueries or outer references.");
        if (this is DatabaseColumnExpression { Column: "*", IsOuter: false })
        {
            if (normalized != "COUNT" || distinct)
                throw new InvalidOperationException("Only non-distinct COUNT accepts the '*' aggregate operand.");
            return new DatabaseAggregateExpression(normalized, null, false);
        }
        return new DatabaseAggregateExpression(normalized, this, distinct);
    }

    public DatabaseExpression Over(DatabaseWindow window)
    {
        if (this is not DatabaseAggregateExpression aggregate || aggregate.Distinct)
            throw new InvalidOperationException("Over requires a non-distinct aggregate expression.");
        return CreateWindow(aggregate.Function, aggregate.Operand, window, null, null);
    }

    public DatabaseExpression Window(string function, DatabaseWindow window, long? offset = null, DatabaseValue? defaultValue = null)
    {
        ArgumentNullException.ThrowIfNull(function);
        if (this is not (DatabaseColumnExpression { IsOuter: false } or DatabaseLiteralExpression))
            throw new InvalidOperationException("Window operands must be local column references or literal values.");
        var operand = this is DatabaseColumnExpression { Column: "*" } ? null : this;
        return CreateWindow(function.Trim().ToUpperInvariant(), operand, window, offset, defaultValue);
    }

    private static DatabaseExpression CreateWindow(string function, DatabaseExpression? operand, DatabaseWindow window,
        long? offset, DatabaseValue? defaultValue)
    {
        ArgumentNullException.ThrowIfNull(window);
        bool ranking = function is "ROW_NUMBER" or "RANK" or "DENSE_RANK";
        bool offsetFunction = function is "LAG" or "LEAD";
        bool valueFunction = function is "FIRST_VALUE" or "LAST_VALUE";
        bool aggregate = function is "COUNT" or "SUM" or "AVG" or "MIN" or "MAX";
        if (!ranking && !offsetFunction && !valueFunction && !aggregate)
            throw new InvalidOperationException($"Unsupported database window function '{function}'.");
        if (ranking && operand is not null || !ranking && function != "COUNT" && operand is null)
            throw new InvalidOperationException("Ranking functions require '*' and value functions require a scalar column.");
        if (!offsetFunction && (offset is not null || defaultValue is not null))
            throw new InvalidOperationException("Only LAG and LEAD accept an offset or a default value.");
        if (offset is < 1 or > int.MaxValue)
            throw new InvalidOperationException("A window offset must be a positive 32-bit integer.");
        if ((ranking || offsetFunction || valueFunction || window.HasFrame) && window.Orders.Count == 0)
            throw new InvalidOperationException("This window function or frame requires an OrderBy column.");
        if ((ranking || offsetFunction) && window.HasFrame)
            throw new InvalidOperationException("Ranking functions, LAG and LEAD do not accept a window frame.");
        return new DatabaseWindowExpression(function, operand, window, offsetFunction ? offset ?? 1 : null, defaultValue);
    }

    public DatabaseExpression Exists() => this is DatabaseSubqueryExpression subquery
        ? new DatabaseExistsExpression(subquery.Query)
        : throw new InvalidOperationException("Exists requires a DBExpr constructed from a DBQuery.");

    public DatabaseExpression Outer()
    {
        if (this is not DatabaseColumnExpression column || column.IsOuter)
            throw new InvalidOperationException("Outer can be applied once to a column reference.");
        DatabaseQuery.SplitQualifiedReference(column.Column);
        return column with { IsOuter = true };
    }

    internal bool IsPredicate => this is DatabaseComparisonExpression or DatabaseLogicalExpression or
        DatabaseNotExpression or DatabaseNullTestExpression or DatabaseInExpression or DatabaseBetweenExpression or DatabaseExistsExpression;

    internal bool ContainsAggregate => Contains(expression => expression is DatabaseAggregateExpression);
    internal bool ContainsWindow => Contains(expression => expression is DatabaseWindowExpression);
    internal bool ContainsSubquery => Contains(expression => expression is DatabaseSubqueryExpression or DatabaseExistsExpression or DatabaseInExpression { Query: not null });

    private bool Contains(Func<DatabaseExpression, bool> matches)
    {
        var pending = new Stack<DatabaseExpression>();
        pending.Push(this);
        while (pending.TryPop(out var expression))
        {
            if (matches(expression)) return true;
            foreach (var child in expression.Children()) pending.Push(child);
        }
        return false;
    }

    internal static void RequirePredicate(DatabaseExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        if (!expression.IsPredicate)
            throw new InvalidOperationException("This operation requires a database predicate expression.");
    }

    internal static void RequireScalar(DatabaseExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        if (expression.IsPredicate)
            throw new InvalidOperationException("This operation requires a scalar database expression.");
    }

    internal static bool IsNullLiteral(DatabaseExpression expression) => expression is DatabaseLiteralExpression { Value.Kind: "Null" };

    internal IEnumerable<DatabaseExpression> Children() => this switch
    {
        DatabaseAggregateExpression { Operand: not null } aggregate => [aggregate.Operand],
        DatabaseWindowExpression { Operand: not null } window => [window.Operand],
        DatabaseComparisonExpression comparison => [comparison.Left, comparison.Right],
        DatabaseLogicalExpression logical => [logical.Left, logical.Right],
        DatabaseNotExpression not => [not.Operand],
        DatabaseNullTestExpression test => [test.Operand],
        DatabaseInExpression membership => new[] { membership.Operand }.Concat(membership.Values),
        DatabaseBetweenExpression between => [between.Operand, between.Lower, between.Upper],
        _ => []
    };

    internal DatabaseExpression Rewrite(Func<DatabaseColumnExpression, DatabaseColumnExpression> column, Func<DatabaseQuery, DatabaseQuery> subquery)
    {
        DatabaseExpression Map(DatabaseExpression expression) => expression.Rewrite(column, subquery);
        return this switch
        {
            DatabaseColumnExpression value => column(value),
            DatabaseAggregateExpression { Operand: not null } a => a with { Operand = Map(a.Operand) },
            DatabaseWindowExpression w => w with
            {
                Operand = w.Operand is null ? null : Map(w.Operand),
                Window = w.Window.Resolve(name => column(new DatabaseColumnExpression(name, false)).Column)
            },
            DatabaseComparisonExpression c => c with { Left = Map(c.Left), Right = Map(c.Right) },
            DatabaseLogicalExpression l => l with { Left = Map(l.Left), Right = Map(l.Right) },
            DatabaseNotExpression n => n with { Operand = Map(n.Operand) },
            DatabaseNullTestExpression n => n with { Operand = Map(n.Operand) },
            DatabaseInExpression i => i with { Operand = Map(i.Operand), Values = Array.AsReadOnly(i.Values.Select(Map).ToArray()), Query = i.Query is null ? null : subquery(i.Query) },
            DatabaseBetweenExpression b => b with { Operand = Map(b.Operand), Lower = Map(b.Lower), Upper = Map(b.Upper) },
            DatabaseSubqueryExpression s => s with { Query = subquery(s.Query) },
            DatabaseExistsExpression e => e with { Query = subquery(e.Query) },
            _ => this
        };
    }
}

public sealed record DatabaseColumnExpression : DatabaseExpression
{
    internal DatabaseColumnExpression(string column, bool isOuter) => (Column, IsOuter) = (column, isOuter);
    public new string Column { get; internal init; }
    public bool IsOuter { get; internal init; }
}

public sealed record DatabaseLiteralExpression : DatabaseExpression
{
    internal DatabaseLiteralExpression(DatabaseValue value) => Value = value;
    public new DatabaseValue Value { get; }
}

public sealed record DatabaseAggregateExpression : DatabaseExpression
{
    internal DatabaseAggregateExpression(string function, DatabaseExpression? operand, bool distinct) =>
        (Function, Operand, Distinct) = (function, operand, distinct);
    public string Function { get; }
    public DatabaseExpression? Operand { get; internal init; }
    public bool Distinct { get; }
}

public sealed record DatabaseComparisonExpression : DatabaseExpression
{
    internal DatabaseComparisonExpression(DatabaseExpression left, string operation, DatabaseExpression right) =>
        (Left, Operation, Right) = (left, operation, right);
    public DatabaseExpression Left { get; internal init; }
    public string Operation { get; }
    public DatabaseExpression Right { get; internal init; }
}

public sealed record DatabaseLogicalExpression : DatabaseExpression
{
    internal DatabaseLogicalExpression(string operation, DatabaseExpression left, DatabaseExpression right) =>
        (Operation, Left, Right) = (operation, left, right);
    public string Operation { get; }
    public DatabaseExpression Left { get; internal init; }
    public DatabaseExpression Right { get; internal init; }
}

public sealed record DatabaseNotExpression : DatabaseExpression
{
    internal DatabaseNotExpression(DatabaseExpression operand) => Operand = operand;
    public DatabaseExpression Operand { get; internal init; }
}

public sealed record DatabaseNullTestExpression : DatabaseExpression
{
    internal DatabaseNullTestExpression(DatabaseExpression operand, bool negated) => (Operand, Negated) = (operand, negated);
    public DatabaseExpression Operand { get; internal init; }
    public bool Negated { get; }
}

public sealed record DatabaseInExpression : DatabaseExpression
{
    internal DatabaseInExpression(DatabaseExpression operand, IReadOnlyList<DatabaseExpression> values, DatabaseQuery? query, bool negated) =>
        (Operand, Values, Query, Negated) = (operand, values, query, negated);
    public DatabaseExpression Operand { get; internal init; }
    public IReadOnlyList<DatabaseExpression> Values { get; internal init; }
    public DatabaseQuery? Query { get; internal init; }
    public bool Negated { get; }
}

public sealed record DatabaseBetweenExpression : DatabaseExpression
{
    internal DatabaseBetweenExpression(DatabaseExpression operand, DatabaseExpression lower, DatabaseExpression upper) =>
        (Operand, Lower, Upper) = (operand, lower, upper);
    public DatabaseExpression Operand { get; internal init; }
    public DatabaseExpression Lower { get; internal init; }
    public DatabaseExpression Upper { get; internal init; }
}

public sealed record DatabaseSubqueryExpression : DatabaseExpression
{
    internal DatabaseSubqueryExpression(DatabaseQuery query) => Query = query;
    public DatabaseQuery Query { get; internal init; }
}

public sealed record DatabaseExistsExpression : DatabaseExpression
{
    internal DatabaseExistsExpression(DatabaseQuery query) => Query = query;
    public DatabaseQuery Query { get; internal init; }
}
