using System.Collections.Concurrent;

namespace GeoBasic.Core;

/// <summary>A provider-neutral scalar, including SQL NULL and binary values.</summary>
public sealed class DatabaseValue
{
    private readonly object? value;

    public DatabaseValue(object? value)
    {
        this.value = value switch
        {
            null => null,
            long or string or bool or TimeSpan => value,
            double number when double.IsFinite(number) => number,
            DateTimeOffset date => date.ToUniversalTime(),
            byte[] bytes => (byte[])bytes.Clone(),
            _ => throw new InvalidOperationException("Unsupported database value.")
        };
    }

    public object? Value => value is byte[] bytes ? (byte[])bytes.Clone() : value;

    public string Kind => value switch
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
public sealed record DatabaseOrder(string Column, bool Descending);

/// <summary>Immutable, provider-neutral table selection. Predicates are combined with AND.</summary>
public sealed record DatabaseQuery
{
    public DatabaseQuery(string table)
    {
        ValidateIdentifier(table);
        Table = table;
    }

    public string Table { get; }
    public IReadOnlyList<DatabasePredicate> Predicates { get; private init; } = Array.Empty<DatabasePredicate>();
    public IReadOnlyList<string> Columns { get; private init; } = Array.Empty<string>();
    public IReadOnlyList<DatabaseOrder> Orders { get; private init; } = Array.Empty<DatabaseOrder>();
    public long? LimitCount { get; private init; }
    public long Offset { get; private init; }
    public bool AllowAllRows { get; private init; }

    public DatabaseQuery Where(string column, string operation, DatabaseValue value)
    {
        ValidateIdentifier(column);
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
        ValidateIdentifier(column);
        return this with { Orders = Append(Orders, new DatabaseOrder(column, descending)) };
    }

    public DatabaseQuery Project(IReadOnlyList<string> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        foreach (string column in columns)
            ValidateIdentifier(column);
        if (columns.Distinct(StringComparer.OrdinalIgnoreCase).Count() != columns.Count)
            throw new InvalidOperationException("A database projection cannot contain duplicate column names.");
        return this with { Columns = Array.AsReadOnly(columns.ToArray()) };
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
    public DatabaseRow(IReadOnlyList<string> Columns, IReadOnlyList<DatabaseValue> Values)
    {
        ArgumentNullException.ThrowIfNull(Columns);
        ArgumentNullException.ThrowIfNull(Values);
        if (Columns.Count != Values.Count)
            throw new InvalidOperationException("Database row columns and values must have equal lengths.");
        this.Columns = Array.AsReadOnly(Columns.ToArray());
        this.Values = Array.AsReadOnly(Values.ToArray());
    }

    public IReadOnlyList<string> Columns { get; }
    public IReadOnlyList<DatabaseValue> Values { get; }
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
        throw new InvalidOperationException($"Database driver '{name}' is not registered.");
    }

    internal static IDatabaseConnection Open(string name, string source) =>
        Factories[Resolve(name)]().Open(source);
}
