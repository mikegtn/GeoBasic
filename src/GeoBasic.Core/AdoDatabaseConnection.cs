using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text;

namespace GeoBasic.Core;

// Shared server-provider CRUD, parameters and materialisation. Dialect and
// native transaction-state handling remain the responsibility of each adapter.
internal abstract class AdoDatabaseConnection(DbConnection connection, int commandTimeout = 30) : IDatabaseConnection
{
    protected DbConnection Connection { get; } = connection;
    protected DbTransaction? Transaction { get; set; }
    protected bool IsDisposed { get; private set; }
    internal bool IsConnectionOpen => !IsDisposed && Connection.State == ConnectionState.Open;

    public virtual bool SupportsTransactions => true;
    public virtual bool SupportsSavepoints => true;
    public virtual bool SupportsReturning => true;
    public virtual DatabaseTransactionState TransactionState =>
        IsDisposed || Connection.State != ConnectionState.Open ? DatabaseTransactionState.Unknown :
        Transaction?.Connection is not null ? DatabaseTransactionState.Active : DatabaseTransactionState.Inactive;

    public virtual void BeginTransaction()
    {
        if (TransactionState != DatabaseTransactionState.Inactive)
            throw new InvalidOperationException("A database transaction cannot begin in the current connection state.");
        ClearTransaction();
        Transaction = Connection.BeginTransaction();
    }

    public virtual void CommitTransaction()
    {
        RequireTransaction().Commit();
        ClearTransaction();
    }

    public virtual void RollbackTransaction()
    {
        if (TransactionState != DatabaseTransactionState.Inactive)
            RequireTransaction().Rollback();
        ClearTransaction();
    }

    public virtual void Savepoint(string name) => RequireTransaction().Save(name);
    public virtual void RollbackToSavepoint(string name) => RequireTransaction().Rollback(name);
    public virtual void ReleaseSavepoint(string name) => RequireTransaction().Release(name);

    protected DbTransaction RequireTransaction() => Transaction is { Connection: not null } active
        ? active : throw new InvalidOperationException("No active database transaction.");

    protected void ClearTransaction()
    {
        var completed = Transaction;
        Transaction = null;
        completed?.Dispose();
    }

    protected abstract string QuoteIdentifier(string name);
    protected virtual string ResolveTable(string table) => table;
    protected virtual bool ResolveColumnNames => false;
    protected virtual void VerifyPortableTable(string table) { }
    protected virtual string DefaultValuesSql => "DEFAULT VALUES";

    public abstract IReadOnlyList<string> Tables();
    public abstract IReadOnlyList<string> Columns(string table);

    public IReadOnlyList<DatabaseRow> Select(DatabaseQuery query)
    {
        query = ResolveQuery(query);
        var parameters = new List<DatabaseValue>();
        string projection = query.Columns.Count == 0 ? "*" : JoinIdentifiers(query.Columns);
        using var command = CreateCommand(SelectSql(query, projection, parameters), parameters);
        return ExecuteCommand(command, ReadRows);
    }

    public virtual long Count(DatabaseQuery query)
    {
        query = ResolveQuery(query);
        var parameters = new List<DatabaseValue>();
        using var command = CreateCommand(CountSql(SelectSql(query, "1", parameters)), parameters);
        return ExecuteCommand(command, command => Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture));
    }

    public virtual bool Exists(DatabaseQuery query)
    {
        query = ResolveQuery(query);
        var parameters = new List<DatabaseValue>();
        using var command = CreateCommand(ExistsSql(SelectSql(query, "1", parameters)), parameters);
        return ExecuteCommand(command, command => Convert.ToBoolean(command.ExecuteScalar(), CultureInfo.InvariantCulture));
    }

    protected virtual string CountSql(string inner) => $"SELECT COUNT(*) FROM ({inner}) AS geobasic_count";
    protected virtual string ExistsSql(string inner) => $"SELECT EXISTS({inner})";

    public long Insert(string table, IReadOnlyDictionary<string, DatabaseValue> values)
    {
        table = ResolveTable(table);
        VerifyPortableTable(table);
        values = ResolveWriteValues(table, values);
        var parameters = new List<DatabaseValue>();
        using var command = CreateCommand(InsertSql(table, values, parameters), parameters);
        return ExecuteCommand(command, ExecuteNonQuery);
    }

    public IReadOnlyList<DatabaseRow> InsertReturning(string table, IReadOnlyDictionary<string, DatabaseValue> values,
        IReadOnlyList<string> columns)
    {
        if (!SupportsReturning)
            throw new InvalidOperationException("This database driver does not support returning rows from an insert.");
        if (columns.Count == 0 || columns.Distinct(StringComparer.OrdinalIgnoreCase).Count() != columns.Count)
            throw new InvalidOperationException("InsertReturning requires distinct return columns.");
        table = ResolveTable(table);
        VerifyPortableTable(table);
        values = ResolveWriteValues(table, values);
        columns = ResolveNames(table, columns);
        var parameters = new List<DatabaseValue>();
        using var command = CreateCommand(InsertSql(table, values, parameters, columns), parameters);
        return ExecuteCommand(command, ReadRows);
    }

    public long Update(DatabaseQuery query, IReadOnlyDictionary<string, DatabaseValue> values)
    {
        ValidateWrite(query);
        query = ResolveQuery(query);
        values = ResolveWriteValues(query.Table, values);
        if (values.Count == 0)
            throw new InvalidOperationException("Update requires at least one value.");
        var parameters = new List<DatabaseValue>();
        string assignments = string.Join(", ", values.Select(entry => $"{QuoteIdentifier(entry.Key)} = {Bind(parameters, entry.Value)}"));
        var sql = new StringBuilder($"UPDATE {QuoteIdentifier(query.Table)} SET {assignments}");
        AppendPredicates(sql, query, parameters);
        using var command = CreateCommand(sql.ToString(), parameters);
        return ExecuteCommand(command, ExecuteNonQuery);
    }

    public long Delete(DatabaseQuery query)
    {
        ValidateWrite(query);
        query = ResolveQuery(query);
        var parameters = new List<DatabaseValue>();
        var sql = new StringBuilder($"DELETE FROM {QuoteIdentifier(query.Table)}");
        AppendPredicates(sql, query, parameters);
        using var command = CreateCommand(sql.ToString(), parameters);
        return ExecuteCommand(command, ExecuteNonQuery);
    }

    protected virtual string SelectSql(DatabaseQuery query, string projection, List<DatabaseValue> parameters)
    {
        var sql = new StringBuilder($"SELECT {projection} FROM {QuoteIdentifier(query.Table)}");
        AppendPredicates(sql, query, parameters);
        if (query.Orders.Count > 0)
        {
            sql.Append(" ORDER BY ");
            sql.AppendJoin(", ", query.Orders.Select(order => QuoteIdentifier(order.Column) + (order.Descending ? " DESC" : " ASC")));
        }
        if (query.LimitCount is long limit)
        {
            sql.Append(" LIMIT ").Append(Bind(parameters, new DatabaseValue(limit)));
            if (query.Offset > 0)
                sql.Append(" OFFSET ").Append(Bind(parameters, new DatabaseValue(query.Offset)));
        }
        return sql.ToString();
    }

    protected virtual string InsertSql(string table, IReadOnlyDictionary<string, DatabaseValue> values,
        List<DatabaseValue> parameters, IReadOnlyList<string>? returning = null)
    {
        string body = values.Count == 0 ? DefaultValuesSql :
            $"({JoinIdentifiers(values.Keys)}) VALUES ({string.Join(", ", values.Values.Select(value => Bind(parameters, value)))})";
        string sql = $"INSERT INTO {QuoteIdentifier(table)} {body}";
        return returning is null ? sql : sql + " RETURNING " + JoinIdentifiers(returning);
    }

    protected void AppendPredicates(StringBuilder sql, DatabaseQuery query, List<DatabaseValue> parameters)
    {
        if (query.Predicates.Count == 0)
            return;
        sql.Append(" WHERE ");
        sql.AppendJoin(" AND ", query.Predicates.Select(predicate =>
        {
            string column = QuoteIdentifier(predicate.Column);
            return predicate.Operation is "IS NULL" or "IS NOT NULL" ? $"{column} {predicate.Operation}" :
                $"{column} {predicate.Operation} {Bind(parameters, predicate.Value)}";
        }));
    }

    protected string JoinIdentifiers(IEnumerable<string> names) => string.Join(", ", names.Select(QuoteIdentifier));

    protected static string Bind(List<DatabaseValue> parameters, DatabaseValue value)
    {
        string name = ParameterName(parameters.Count);
        parameters.Add(value);
        return name;
    }

    protected static void ValidateColumns(IReadOnlyDictionary<string, DatabaseValue> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != values.Count)
            throw new InvalidOperationException("Database writes cannot contain duplicate column names.");
        foreach (var entry in values)
        {
            DatabaseQuery.ValidateIdentifier(entry.Key);
            ArgumentNullException.ThrowIfNull(entry.Value);
        }
    }

    private static void ValidateWrite(DatabaseQuery query)
    {
        if (query.Predicates.Count == 0 && !query.AllowAllRows)
            throw new InvalidOperationException("Update and Delete require a predicate or an explicit AllRows selection.");
        if (query.Columns.Count != 0 || query.LimitCount.HasValue || query.Orders.Count != 0)
            throw new InvalidOperationException("Update and Delete do not accept projection, ordering or pagination.");
    }

    private DatabaseQuery ResolveQuery(DatabaseQuery query)
    {
        string table = ResolveTable(query.Table);
        VerifyPortableTable(table);
        if (table == query.Table && !ResolveColumnNames)
            return query;
        var references = query.Columns.Concat(query.Predicates.Select(predicate => predicate.Column))
            .Concat(query.Orders.Select(order => order.Column)).Distinct(StringComparer.Ordinal).ToArray();
        var resolved = ResolveNames(table, references);
        var names = references.Zip(resolved).ToDictionary(pair => pair.First, pair => pair.Second, StringComparer.Ordinal);
        var result = new DatabaseQuery(table);
        foreach (var predicate in query.Predicates)
        {
            string operation = predicate.Operation switch { "IS NULL" => "=", "IS NOT NULL" => "<>", _ => predicate.Operation };
            result = result.Where(names[predicate.Column], operation, predicate.Value);
        }
        foreach (var order in query.Orders)
            result = result.OrderBy(names[order.Column], order.Descending);
        if (query.Columns.Count > 0) result = result.Project(query.Columns.Select(column => names[column]).ToArray());
        if (query.LimitCount is long count) result = result.Limit(count, query.Offset);
        return query.AllowAllRows ? result.AllRows() : result;
    }

    private IReadOnlyDictionary<string, DatabaseValue> ResolveWriteValues(string table, IReadOnlyDictionary<string, DatabaseValue> values)
    {
        ValidateColumns(values);
        if (!ResolveColumnNames || values.Count == 0)
            return values;
        var names = ResolveNames(table, values.Keys.ToArray());
        return names.Zip(values.Values).ToDictionary(pair => pair.First, pair => pair.Second, StringComparer.OrdinalIgnoreCase);
    }

    private IReadOnlyList<string> ResolveNames(string table, IReadOnlyList<string> names)
    {
        if (!ResolveColumnNames || names.Count == 0)
            return names;
        var columns = Columns(table);
        return names.Select(name => ResolveName(name, columns)).ToArray();
    }

    protected static string ResolveName(string name, IReadOnlyList<string> available)
    {
        DatabaseQuery.ValidateIdentifier(name);
        if (available.Contains(name, StringComparer.Ordinal)) return name;
        var matches = available.Where(candidate => candidate.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches.Length switch
        {
            1 => matches[0],
            0 => throw new InvalidOperationException($"Database identifier '{name}' was not found."),
            _ => throw new InvalidOperationException($"Database identifier '{name}' is ambiguous.")
        };
    }

    private static string ParameterName(int index) => "@p" + index.ToString(CultureInfo.InvariantCulture);

    protected DbCommand CreateCommand(string sql, IReadOnlyList<DatabaseValue>? values = null)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        var command = Connection.CreateCommand();
        try
        {
            command.CommandText = sql;
            command.CommandTimeout = commandTimeout > 0 ? commandTimeout : 30;
            command.Transaction = Transaction;
            if (values is not null)
                for (int i = 0; i < values.Count; i++) AddParameter(command, ParameterName(i), values[i]);
            return command;
        }
        catch
        {
            command.Dispose();
            throw;
        }
    }

    private void AddParameter(DbCommand command, string name, DatabaseValue value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        BindParameter(parameter, value);
        command.Parameters.Add(parameter);
    }

    protected virtual void BindParameter(DbParameter parameter, DatabaseValue value) =>
        parameter.Value = value.Value ?? DBNull.Value;

    protected virtual T ExecuteCommand<T>(DbCommand command, Func<DbCommand, T> execute) => execute(command);

    protected virtual DatabaseValue ReadValue(object value)
    {
        object? scalar = value switch
        {
            DBNull => null,
            byte or sbyte or short or ushort or int or uint => Convert.ToInt64(value, CultureInfo.InvariantCulture),
            ulong unsigned => checked((long)unsigned),
            float number => (double)number,
            decimal number => DecimalToDouble(number),
            DateTime date => new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Utc)),
            DateOnly date => new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)),
            TimeOnly time => time.ToTimeSpan(),
            Guid guid => guid.ToString(),
            char character => character.ToString(),
            _ => value
        };
        return new DatabaseValue(scalar);
    }

    private static double DecimalToDouble(decimal number)
    {
        double result = (double)number;
        if ((decimal)result != number)
            throw new InvalidOperationException("Database decimal exceeds GeoBasic Double precision.");
        return result;
    }

    private IReadOnlyList<DatabaseRow> ReadRows(DbCommand command)
    {
        using var reader = command.ExecuteReader();
        var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
        var rows = new List<DatabaseRow>();
        while (reader.Read())
        {
            var values = Enumerable.Range(0, columns.Length)
                .Select(index => reader.IsDBNull(index) ? new DatabaseValue(null) : ReadValue(reader.GetValue(index))).ToArray();
            rows.Add(new DatabaseRow(columns, values));
        }
        return rows.AsReadOnly();
    }

    protected IReadOnlyList<string> ReadNames(DbCommand command) => ExecuteCommand(command, current =>
    {
        using var reader = current.ExecuteReader();
        var names = new List<string>();
        while (reader.Read()) names.Add(reader.GetString(0));
        return names.AsReadOnly();
    });

    protected virtual long ExecuteNonQuery(DbCommand command) => Math.Max(0L, command.ExecuteNonQuery());

    public IReadOnlyList<DatabaseRow> QuerySql(string sql, IReadOnlyDictionary<string, DatabaseValue> parameters) =>
        ExecuteRaw(sql, parameters, ReadRows);

    public long ExecuteSql(string sql, IReadOnlyDictionary<string, DatabaseValue> parameters) =>
        ExecuteRaw(sql, parameters, ExecuteNonQuery);

    protected virtual void EnsureRawState()
    {
        if (TransactionState != DatabaseTransactionState.Inactive)
            throw new InvalidOperationException("Raw SQL is only available outside a managed database transaction.");
    }

    private T ExecuteRaw<T>(string sql, IReadOnlyDictionary<string, DatabaseValue> parameters, Func<DbCommand, T> execute)
    {
        RawDatabaseSql.Validate(sql);
        EnsureRawState();
        try
        {
            using var command = CreateCommand(sql);
            foreach (var entry in parameters)
                AddParameter(command, RawDatabaseSql.ParameterName(entry.Key), entry.Value);
            return execute(command);
        }
        finally { EnsureRawState(); }
    }

    public virtual void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        try { ClearTransaction(); }
        finally { Connection.Dispose(); }
    }
}
