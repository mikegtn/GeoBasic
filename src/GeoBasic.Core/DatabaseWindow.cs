namespace GeoBasic.Core;

/// <summary>An immutable partition, order and optional ROWS frame for analytic functions.</summary>
public sealed record DatabaseWindow
{
    public IReadOnlyList<string> PartitionColumns { get; private init; } = Array.Empty<string>();
    public IReadOnlyList<DatabaseOrder> Orders { get; private init; } = Array.Empty<DatabaseOrder>();
    public bool HasFrame { get; private init; }
    public long? Start { get; private init; }
    public long? End { get; private init; }

    public DatabaseWindow PartitionBy(string column) => PartitionBy([column]);

    public DatabaseWindow PartitionBy(IReadOnlyList<string> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var result = PartitionColumns.ToList();
        foreach (string column in columns)
        {
            DatabaseQuery.ValidateIdentifier(column);
            if (!result.Contains(column, StringComparer.OrdinalIgnoreCase))
                result.Add(column);
        }
        return this with { PartitionColumns = Array.AsReadOnly(result.ToArray()) };
    }

    public DatabaseWindow OrderBy(string column, bool descending = false)
    {
        DatabaseQuery.ValidateIdentifier(column);
        return this with { Orders = Array.AsReadOnly(Orders.Append(new DatabaseOrder(column, descending)).ToArray()) };
    }

    /// <summary>Null endpoints mean unbounded in the corresponding direction.</summary>
    public DatabaseWindow RowsBetween(long? start, long? end)
    {
        if (start is < -int.MaxValue or > int.MaxValue || end is < -int.MaxValue or > int.MaxValue)
            throw new InvalidOperationException("Window frame offsets must be within the signed 32-bit integer range.");
        if (start is not null && end is not null && start > end)
            throw new InvalidOperationException("A window frame must start at or before its end.");
        return this with { HasFrame = true, Start = start, End = end };
    }

    internal DatabaseWindow Resolve(Func<string, string> resolve) => this with
    {
        PartitionColumns = Array.AsReadOnly(PartitionColumns.Select(resolve).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()),
        Orders = Array.AsReadOnly(Orders.Select(order => order with { Column = resolve(order.Column) }).ToArray())
    };
}

public sealed record DatabaseWindowExpression : DatabaseExpression
{
    internal DatabaseWindowExpression(string function, DatabaseExpression? operand, DatabaseWindow window, long? offset, DatabaseValue? defaultValue) =>
        (Function, Operand, Window, Offset, DefaultValue) = (function, operand, window, offset, defaultValue);

    public string Function { get; }
    public DatabaseExpression? Operand { get; internal init; }
    public new DatabaseWindow Window { get; internal init; }
    public long? Offset { get; }
    public DatabaseValue? DefaultValue { get; }
}
