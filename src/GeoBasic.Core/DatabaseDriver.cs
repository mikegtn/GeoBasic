using System.Collections.Concurrent;

namespace GeoBasic.Core;

/// <summary>A provider-neutral scalar, including SQL NULL and binary values.</summary>
public sealed class DatabaseValue
{
    private readonly object? value;

    public DatabaseValue(object? value) => this.value = Normalize(value);

    // Validate and detach a scalar when reading it from a provider, even when
    // the typed projection does not need to allocate a DatabaseValue wrapper.
    internal static object? Normalize(object? value) => value switch
    {
        null => null,
        long or string or bool or TimeSpan => value,
        double number when double.IsFinite(number) => value,
        DateTimeOffset date => date.ToUniversalTime(),
        byte[] bytes => (byte[])bytes.Clone(),
        _ => throw new InvalidOperationException("Unsupported database value.")
    };

    public object? Value => CopyForRead(value);

    internal static object? CopyForRead(object? value) => value is byte[] bytes ? (byte[])bytes.Clone() : value;

    public string Kind => KindOf(value);

    internal static string KindOf(object? value) => value switch
    {
        null => "Null",
        long => "Integer",
        double => "Double",
        string => "String",
        bool => "Boolean",
        DateTimeOffset => "DateTime",
        TimeSpan => "Duration",
        byte[] => "Blob",
        _ => throw new InvalidOperationException("Unsupported database value.")
    };
}

public sealed record DatabasePredicate(string Column, string Operation, DatabaseValue Value);
public sealed record DatabaseOrder(string Column, bool Descending)
{
    public DatabaseExpression? Expression { get; internal init; }
}
public sealed record DatabaseProjection(string Column, string? OutputAlias)
{
    public DatabaseExpression? Expression { get; internal init; }
}
public enum DatabaseJoinKind { Inner, Left }
public sealed record DatabaseJoin(DatabaseJoinKind Kind, string Table, string Alias, string LeftColumn, string RightColumn);

/// <summary>Immutable, provider-neutral table selection. Predicates are combined with AND.</summary>
public sealed partial record DatabaseQuery
{
    public DatabaseQuery(string table)
    {
        ValidateIdentifier(table);
        Table = table;
    }

    public string Table { get; private init; }
    public string? BaseAlias { get; private init; }
    public IReadOnlyList<DatabaseJoin> Joins { get; private init; } = Array.Empty<DatabaseJoin>();
    public IReadOnlyList<DatabasePredicate> Predicates { get; private init; } = Array.Empty<DatabasePredicate>();
    public IReadOnlyList<string> Columns { get; private init; } = Array.Empty<string>();
    public IReadOnlyList<DatabaseProjection> Projections { get; private init; } = Array.Empty<DatabaseProjection>();
    /// <summary>True when the query uses table aliases, joins or explicit result aliases.</summary>
    public bool RequiresJoinedQuerySupport => BaseAlias is not null || Joins.Count > 0 ||
        Projections.Any(projection => projection.Expression is null && projection.OutputAlias is not null);
    public IReadOnlyList<DatabaseOrder> Orders { get; private init; } = Array.Empty<DatabaseOrder>();
    public long? LimitCount { get; private init; }
    public long Offset { get; private init; }
    public bool AllowAllRows { get; private init; }

    public DatabaseQuery Where(string column, string operation, DatabaseValue value)
    {
        Reference(column);
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(value);
        string normalized = operation.Trim().ToUpperInvariant();
        normalized = normalized == "!=" ? "<>" : normalized;
        if (normalized is not ("=" or "<>" or "<" or "<=" or ">" or ">=" or "LIKE" or "NOT LIKE"))
            throw new InvalidOperationException($"Unsupported database predicate operator '{operation}'.");

        if (value.Kind == "Null")
        {
            normalized = normalized switch
            {
                "=" => "IS NULL",
                "<>" => "IS NOT NULL",
                _ => throw new InvalidOperationException("Only equality and inequality can compare with a database NULL.")
            };
        }
        return this with { Predicates = Append(Predicates, new DatabasePredicate(column, normalized, value)) };
    }

    public DatabaseQuery WhereNull(string column) => Where(column, "=", new DatabaseValue(null));

    public DatabaseQuery OrderBy(string column, bool descending = false)
    {
        if (SetOperations.Count > 0 || WindowOrderProjection(column) is not null)
            ValidateIdentifier(column);
        else
            Reference(column);
        return this with { Orders = Append(Orders, new DatabaseOrder(column, descending)) };
    }

    public DatabaseQuery Project(IReadOnlyList<string> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        return WithProjections(columns.Select(column => new DatabaseProjection(column, null)).ToArray());
    }

    public DatabaseQuery ProjectAs(string column, string alias)
    {
        ValidateIdentifier(alias);
        return WithProjections(Projections.Append(new DatabaseProjection(column, alias)).ToArray());
    }

    public DatabaseQuery Alias(string alias)
    {
        ValidateAlias(alias);
        if (BaseAlias is not null)
            throw new InvalidOperationException("The base table already has an alias.");
        var result = this with { BaseAlias = alias };
        result.ValidateReferences();
        return result;
    }

    public DatabaseQuery InnerJoin(string table, string alias, string leftColumn, string rightColumn) =>
        Join(DatabaseJoinKind.Inner, table, alias, leftColumn, rightColumn);

    public DatabaseQuery LeftJoin(string table, string alias, string leftColumn, string rightColumn) =>
        Join(DatabaseJoinKind.Left, table, alias, leftColumn, rightColumn);

    private DatabaseQuery Join(DatabaseJoinKind kind, string table, string alias, string leftColumn, string rightColumn)
    {
        ValidateIdentifier(table);
        ValidateAlias(alias);
        if (BaseAlias is null)
            throw new InvalidOperationException("Assign the base table an Alias before adding a join.");
        if (Aliases().Contains(alias, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Database query alias '{alias}' is already in use.");

        var left = QualifiedReference(leftColumn);
        ResolveAlias(left.Alias);
        var right = QualifiedReference(rightColumn);
        if (!right.Alias.Equals(alias, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The right join column must refer to the newly joined table alias.");

        var result = this with { Joins = Append(Joins, new DatabaseJoin(kind, table, alias, leftColumn, rightColumn)) };
        result.ValidateReferences();
        return result;
    }

    private DatabaseQuery WithProjections(IReadOnlyList<DatabaseProjection> projections)
    {
        ValidateProjectionNames(projections);
        return this with
        {
            Columns = Array.AsReadOnly(projections.Select(projection => projection.Expression is null ? projection.Column : projection.OutputAlias!).ToArray()),
            Projections = Array.AsReadOnly(projections.ToArray())
        };
    }

    private void ValidateProjectionNames(IReadOnlyList<DatabaseProjection> projections)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var projection in projections)
        {
            string name;
            if (projection.Expression is null)
            {
                var reference = Reference(projection.Column);
                name = projection.OutputAlias ?? reference.Name;
            }
            else
                name = projection.OutputAlias ?? throw new InvalidOperationException("An expression projection requires an output alias.");
            if (!names.Add(name))
                throw new InvalidOperationException("A database projection cannot contain duplicate column names. Use ProjectAs with distinct result aliases.");
        }
    }

    private void ValidateReferences()
    {
        foreach (var predicate in Predicates)
            Reference(predicate.Column);
        foreach (var order in Orders)
            if (order.Expression is null && SetOperations.Count == 0 && WindowOrderProjection(order.Column) is null)
                Reference(order.Column);
        foreach (var group in GroupColumns)
            Reference(group);
        ValidateProjectionNames(Projections);
    }

    private static void ValidateAlias(string alias)
    {
        ValidateIdentifier(alias);
        if (alias.Contains('.'))
            throw new InvalidOperationException("Database table aliases cannot contain a period.");
    }

    private IEnumerable<string> Aliases() =>
        BaseAlias is null ? [] : new[] { BaseAlias }.Concat(Joins.Select(join => join.Alias));

    private string ResolveAlias(string alias) => Aliases().FirstOrDefault(candidate => candidate.Equals(alias, StringComparison.OrdinalIgnoreCase)) ??
        throw new InvalidOperationException($"Database query alias '{alias}' was not found.");

    private static (string Alias, string Name) QualifiedReference(string column)
    {
        ValidateIdentifier(column);
        int separator = column.IndexOf('.');
        if (separator <= 0 || separator == column.Length - 1)
            throw new InvalidOperationException("Join columns require a qualified alias.column reference.");
        string alias = column[..separator];
        string name = column[(separator + 1)..];
        ValidateAlias(alias);
        ValidateIdentifier(name);
        return (alias, name);
    }

    internal static (string Alias, string Name) SplitQualifiedReference(string column) => QualifiedReference(column);

    internal (string? Alias, string Name) Reference(string column)
    {
        ValidateIdentifier(column);
        if (BaseAlias is null)
            return (null, column);
        if (column.Contains('.'))
        {
            var reference = QualifiedReference(column);
            return (ResolveAlias(reference.Alias), reference.Name);
        }
        if (Joins.Count > 0)
            throw new InvalidOperationException("Joined queries require qualified alias.column references.");
        return (BaseAlias, column);
    }

    // Resolve table and column names before emitting SQL. Each joined table is
    // verified by the provider, including tables on the optional side of a join.
    internal DatabaseQuery Resolve(Func<string, string> resolveTable, Action<string> verifyTable,
        Func<string, IReadOnlyList<string>>? getColumns, Func<string, string>? resolveOuter = null) =>
        Resolve(resolveTable, verifyTable, getColumns, resolveOuter, null);

    private sealed record ResolvedCommonScope(IReadOnlySet<string> AllNames, IReadOnlyDictionary<string, DatabaseCommonTable> Tables);

    private DatabaseQuery Resolve(Func<string, string> resolveTable, Action<string> verifyTable,
        Func<string, IReadOnlyList<string>>? getColumns, Func<string, string>? resolveOuter, ResolvedCommonScope? scope)
    {
        IReadOnlyList<DatabaseCommonTable> commonTables = CommonTables;
        if (CommonTables.Count > 0)
        {
            var declared = CommonTables.Select(table => table.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var resolved = new Dictionary<string, DatabaseCommonTable>(StringComparer.OrdinalIgnoreCase);
            scope = new ResolvedCommonScope(declared, resolved);
            foreach (var definition in CommonTables)
            {
                var query = definition.Query.Resolve(resolveTable, verifyTable, getColumns, null, scope);
                resolved.Add(definition.Name, definition with { Query = query });
            }
            commonTables = Array.AsReadOnly(CommonTables.Select(table => resolved[table.Name]).ToArray());
        }

        var knownColumns = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        string ResolveSource(string name)
        {
            if (scope?.Tables.TryGetValue(name, out var common) == true)
            {
                knownColumns.TryAdd(common.Name, common.Query.OutputColumns);
                return common.Name;
            }
            if (scope?.AllNames.Contains(name) == true)
                throw new InvalidOperationException($"Common table '{name}' cannot be referenced before its definition.");
            string result = resolveTable(name);
            verifyTable(result);
            return result;
        }
        string table = ResolveSource(Table);
        var joins = Joins.Select(join =>
        {
            string joinedTable = ResolveSource(join.Table);
            return join with { Table = joinedTable };
        }).ToArray();
        if (getColumns is null && BaseAlias is null && table == Table && !RequiresAdvancedQuerySupport && knownColumns.Count == 0)
            return this;

        var aliases = joins.ToDictionary(join => join.Alias, join => join.Table, StringComparer.OrdinalIgnoreCase);
        if (BaseAlias is not null)
            aliases.Add(BaseAlias, table);
        string ResolveColumn(string column)
        {
            var reference = Reference(column);
            string source = reference.Alias is null ? table : aliases[reference.Alias];
            string name = reference.Name;
            if (knownColumns.TryGetValue(source, out var columns))
                name = ResolveIdentifier(name, columns);
            else if (getColumns is not null)
            {
                columns = getColumns(source);
                knownColumns.Add(source, columns);
                name = ResolveIdentifier(name, columns);
            }
            return reference.Alias is null ? name : reference.Alias + "." + name;
        }

        string ResolveOuterColumn(string column)
        {
            var reference = QualifiedReference(column);
            ResolveAlias(reference.Alias);
            return ResolveColumn(column);
        }

        DatabaseExpression Rewrite(DatabaseExpression expression) => expression.Rewrite(column => column with
        {
            Column = column.IsOuter
                ? (resolveOuter ?? throw new InvalidOperationException("An outer reference requires an enclosing query."))(column.Column)
                : ResolveColumn(column.Column)
        }, subquery => subquery.Resolve(resolveTable, verifyTable, getColumns, ResolveOuterColumn, scope));

        var result = this with
        {
            Table = table,
            CommonTables = commonTables,
            SetOperations = Array.AsReadOnly(SetOperations.Select(operation => operation with
            {
                Query = operation.Query.Resolve(resolveTable, verifyTable, getColumns, resolveOuter, scope)
            }).ToArray()),
            Joins = Array.AsReadOnly(joins.Select(join => join with
            {
                LeftColumn = ResolveColumn(join.LeftColumn),
                RightColumn = ResolveColumn(join.RightColumn)
            }).ToArray()),
            Predicates = Array.AsReadOnly(Predicates.Select(predicate => predicate with { Column = ResolveColumn(predicate.Column) }).ToArray()),
            Orders = SetOperations.Count > 0 ? Orders : Array.AsReadOnly(Orders.Select(order => order.Expression is null
                ? order with { Column = WindowOrderProjection(order.Column)?.OutputAlias ?? ResolveColumn(order.Column) }
                : order with { Expression = Rewrite(order.Expression) }).ToArray()),
            ExpressionFilters = Array.AsReadOnly(ExpressionFilters.Select(Rewrite).ToArray()),
            GroupColumns = Array.AsReadOnly(GroupColumns.Select(ResolveColumn).ToArray()),
            HavingFilters = Array.AsReadOnly(HavingFilters.Select(Rewrite).ToArray())
        };
        result = result.WithProjections(Projections.Select(projection => projection.Expression is null
            ? projection with { Column = ResolveColumn(projection.Column) }
            : projection with { Expression = Rewrite(projection.Expression) }).ToArray());
        if (SetOperations.Count > 0)
        {
            var outputColumns = result.OutputColumns;
            result = result with { Orders = Array.AsReadOnly(Orders.Select(order => order with
            {
                Column = ResolveIdentifier(order.Column, outputColumns)
            }).ToArray()) };
        }
        return result;
    }

    internal static string ResolveIdentifier(string name, IReadOnlyList<string> available)
    {
        ValidateIdentifier(name);
        if (available.Contains(name, StringComparer.Ordinal))
            return name;
        var matches = available.Where(candidate => candidate.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches.Length switch
        {
            1 => matches[0],
            0 => throw new InvalidOperationException($"Database identifier '{name}' was not found."),
            _ => throw new InvalidOperationException($"Database identifier '{name}' is ambiguous.")
        };
    }

    public DatabaseQuery Limit(long count, long offset = 0)
    {
        if (count < 0 || offset < 0)
            throw new InvalidOperationException("Database limit and offset must be non-negative.");
        return this with { LimitCount = count, Offset = offset };
    }

    public DatabaseQuery AllRows() => this with { AllowAllRows = true };

    internal static void ValidateIdentifier(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
            throw new InvalidOperationException("Database identifiers must be non-empty and contain no control characters.");
    }

    private static IReadOnlyList<T> Append<T>(IReadOnlyList<T> existing, T value) =>
        Array.AsReadOnly(existing.Append(value).ToArray());
}

/// <summary>A detached result row in the order returned by the database.</summary>
public sealed record DatabaseRow
{
    // A regular row owns a read-only DatabaseValue list. Native typed
    // projection may instead retain validated, detached scalars until a
    // DatabaseValue is actually requested.
    private readonly object storage;

    public DatabaseRow(IReadOnlyList<string> Columns, IReadOnlyList<DatabaseValue> Values)
    {
        ArgumentNullException.ThrowIfNull(Columns);
        ArgumentNullException.ThrowIfNull(Values);
        if (Columns.Count != Values.Count)
            throw new InvalidOperationException("Database row columns and values must have equal lengths.");
        this.Columns = Array.AsReadOnly(Columns.ToArray());
        storage = Array.AsReadOnly(Values.ToArray());
    }

    // Native readers own these newly allocated values and may share the same
    // read-only column names throughout a result. External callers continue to
    // use the defensive copying constructor above.
    internal static DatabaseRow FromOwnedValues(System.Collections.ObjectModel.ReadOnlyCollection<string> columns,
        DatabaseValue[] values)
    {
        if (columns.Count != values.Length)
            throw new InvalidOperationException("Database row columns and values must have equal lengths.");
        return new((columns, Array.AsReadOnly(values)));
    }

    // The native reader has already validated these scalars and copied all
    // binary values. Only the new row owns the supplied array.
    internal static DatabaseRow FromOwnedScalars(System.Collections.ObjectModel.ReadOnlyCollection<string> columns,
        object?[] scalars)
    {
        if (columns.Count != scalars.Length)
            throw new InvalidOperationException("Database row columns and values must have equal lengths.");
        return new((columns, new DeferredValues(scalars)));
    }

    private DatabaseRow((IReadOnlyList<string> Columns, object Storage) owned)
    {
        Columns = owned.Columns;
        storage = owned.Storage;
    }

    public IReadOnlyList<string> Columns { get; }
    public IReadOnlyList<DatabaseValue> Values => storage is DeferredValues deferred
        ? deferred.Values
        : (IReadOnlyList<DatabaseValue>)storage;

    internal object? ReadScalar(int index) => storage is DeferredValues deferred
        ? deferred.Read(index)
        : ((IReadOnlyList<DatabaseValue>)storage)[index].Value;

    private sealed class DeferredValues(object?[] scalars)
    {
        private IReadOnlyList<DatabaseValue>? materialized;

        internal object? Read(int index) => DatabaseValue.CopyForRead(scalars[index]);

        internal IReadOnlyList<DatabaseValue> Values
        {
            get
            {
                var existing = Volatile.Read(ref materialized);
                if (existing is not null)
                    return existing;
                var values = new DatabaseValue[scalars.Length];
                for (int i = 0; i < values.Length; i++)
                    values[i] = new DatabaseValue(scalars[i]);
                var result = Array.AsReadOnly(values);
                return Interlocked.CompareExchange(ref materialized, result, null) ?? result;
            }
        }
    }
}

public enum DatabaseTransactionState
{
    Inactive,
    Active,
    Unknown
}

/// <summary>A failed commit for which the provider confirmed a native rollback.</summary>
public sealed class DatabaseCommitRolledBackException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>A factory for a database-provider connection.</summary>
public interface IDatabaseDriver
{
    IDatabaseConnection Open(string source);
}

/// <summary>
/// Synchronous connection contract for a database adapter. Query results are
/// materialized and do not retain provider readers. The execution coordinates
/// transaction participation and serializes access to each connection.
/// </summary>
public interface IDatabaseConnection : IDisposable
{
    bool SupportsTransactions { get; }
    bool SupportsSavepoints { get; }
    bool SupportsReturning { get; }
    /// <summary>Opt in when the adapter handles the extended read-query shape represented by DatabaseQuery.</summary>
    bool SupportsJoinedQueries => false;
    /// <summary>Opt in when the adapter handles expression predicates, grouping, aggregates and subqueries.</summary>
    bool SupportsAdvancedQueries => false;
    /// <summary>Opt in when the adapter handles common tables, set operations and window functions.</summary>
    bool SupportsAnalyticQueries => false;
    DatabaseTransactionState TransactionState { get; }

    void BeginTransaction();
    void CommitTransaction();
    void RollbackTransaction();
    void Savepoint(string name);
    void RollbackToSavepoint(string name);
    void ReleaseSavepoint(string name);

    IReadOnlyList<DatabaseRow> Select(DatabaseQuery query);
    long Count(DatabaseQuery query);
    bool Exists(DatabaseQuery query);
    long Insert(string table, IReadOnlyDictionary<string, DatabaseValue> values);
    IReadOnlyList<DatabaseRow> InsertReturning(string table, IReadOnlyDictionary<string, DatabaseValue> values,
        IReadOnlyList<string> columns);
    long Update(DatabaseQuery query, IReadOnlyDictionary<string, DatabaseValue> values);
    long Delete(DatabaseQuery query);
    IReadOnlyList<DatabaseRow> QuerySql(string sql, IReadOnlyDictionary<string, DatabaseValue> parameters);
    long ExecuteSql(string sql, IReadOnlyDictionary<string, DatabaseValue> parameters);
    IReadOnlyList<string> Tables();
    IReadOnlyList<string> Columns(string table);
}

/// <summary>
/// Optional provider-level bulk insertion. The caller supplies the enclosing
/// transaction or savepoint that makes the batch atomic.
/// </summary>
public interface IDatabaseBatchInsertConnection
{
    long InsertMany(string table, IReadOnlyList<IReadOnlyDictionary<string, DatabaseValue>> rows,
        CancellationToken cancellationToken);
}

/// <summary>Register additional database drivers by case-insensitive name.</summary>
public static class DatabaseDrivers
{
    private static readonly ConcurrentDictionary<string, Func<IDatabaseDriver>> Factories =
        new(StringComparer.OrdinalIgnoreCase);

    static DatabaseDrivers()
    {
        Factories["SQLite"] = () => new SqliteDatabaseDriver();
        Factories["PostgreSQL"] = () => new PostgreSqlDatabaseDriver();
        Factories["MySQL"] = () => new MySqlDatabaseDriver();
        Factories["SQLServer"] = () => new SqlServerDatabaseDriver();
        Factories["Spreadsheet"] = () => new SpreadsheetDatabaseDriver();
    }

    public static IReadOnlyList<string> Names => Factories.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray();

    public static void Register(string name, Func<IDatabaseDriver> factory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(factory);
        if (!Factories.TryAdd(name, factory))
            throw new ArgumentException($"A database driver named '{name}' is already registered.", nameof(name));
    }

    internal static string Resolve(string name)
    {
        var registered = Factories.Keys.FirstOrDefault(candidate => candidate.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (registered is not null) return registered;
        if (name.Equals("SQL Server", StringComparison.OrdinalIgnoreCase)) return "SQLServer";
        if (name.Equals("Postgres", StringComparison.OrdinalIgnoreCase)) return "PostgreSQL";
        if (name.Equals("XLSX", StringComparison.OrdinalIgnoreCase) || name.Equals("ODS", StringComparison.OrdinalIgnoreCase)) return "Spreadsheet";
        throw new InvalidOperationException($"Database driver '{name}' is not registered.");
    }

    internal static IDatabaseConnection Open(string name, string source) =>
        Factories[Resolve(name)]().Open(source);
}
