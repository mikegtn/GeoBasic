using System.Data;
using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace GeoBasic.Core;

internal sealed class SqliteDatabaseDriver : IDatabaseDriver
{
    public IDatabaseConnection Open(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        // Recognize documented SQLite connection string keys. Plain paths and
        // file URIs may themselves contain an equals sign.
        var options = new SqliteConnectionStringBuilder();
        int equals = source.IndexOf('=');
        if (equals > 0 && options.ContainsKey(source[..equals].Trim()))
            options.ConnectionString = source;
        else
            options.DataSource = source;
        options.ForeignKeys = true;
        options.Pooling = false;
        if (options.DefaultTimeout <= 0)
            options.DefaultTimeout = 30;
        var connection = new SqliteConnection(options.ToString());
        try
        {
            connection.Open();
            // SQLite's legacy double-quoted string mode can silently convert a
            // misspelled column into a string literal, including in WHERE clauses.
            // Require strict identifier handling for generated and raw SQL.
            foreach (int option in new[] { raw.SQLITE_DBCONFIG_DQS_DML, raw.SQLITE_DBCONFIG_DQS_DDL })
            {
                int result = raw.sqlite3_db_config(connection.Handle!, option, 0, out int enabled);
                if (result != raw.SQLITE_OK || enabled != 0)
                    throw new InvalidOperationException("Could not disable SQLite double-quoted string fallback.");
            }
            return new SqliteDatabaseConnection(connection);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}

internal sealed class SqliteDatabaseConnection(SqliteConnection connection) :
    IDatabaseConnection, IDatabaseSchemaConnection, IDatabaseUiEditConnection, IDatabaseBatchInsertConnection
{
    private SqliteTransaction? transaction;
    private bool disposed;

    public bool SupportsTransactions => true;
    public bool SupportsSavepoints => true;
    public bool SupportsReturning => raw.sqlite3_libversion_number() >= 3035000;
    public bool SupportsJoinedQueries => true;
    public bool SupportsAdvancedQueries => true;
    public bool SupportsAnalyticQueries => true;
    public bool SupportsTransactionalDdl => true;

    public bool TableExists(string table)
    {
        DatabaseSchemaNames.Validate(table);
        if (table.Equals("__geobasic_migrations", StringComparison.OrdinalIgnoreCase))
        {
            using var shadow = CreateCommand("SELECT name FROM sqlite_temp_schema WHERE name = @p0 COLLATE NOCASE AND type IN ('table', 'view')",
                [new DatabaseValue(table)]);
            if (shadow.ExecuteScalar() is not null)
                throw new InvalidOperationException("A temporary SQLite object cannot shadow the migration journal.");
        }
        using var command = CreateCommand("SELECT name FROM sqlite_schema WHERE name = @p0 COLLATE NOCASE AND type = 'table'",
            [new DatabaseValue(table)]);
        return command.ExecuteScalar() is not null;
    }

    public void ValidateSchema(DatabaseSchemaOperation operation) => DatabaseSchemaDialect.Render(DatabaseSchemaProvider.SQLite, operation);

    public void ApplySchema(DatabaseSchemaOperation operation)
    {
        var statement = DatabaseSchemaDialect.Render(DatabaseSchemaProvider.SQLite, operation);
        if (TransactionState == DatabaseTransactionState.Unknown)
            throw new InvalidOperationException("Schema changes cannot run in the current database transaction state.");
        using var command = CreateCommand(statement.Sql, statement.Parameters);
        command.ExecuteNonQuery();
    }

    public void AcquireMigrationLock()
    {
        if (TransactionState != DatabaseTransactionState.Inactive)
            throw new InvalidOperationException("A migration requires an inactive SQLite connection.");
        // BEGIN IMMEDIATE is the database-wide writer lock; the migration
        // coordinator begins before inspecting or creating journal state.
    }

    public void ReleaseMigrationLock() { }

    public DatabaseTransactionState TransactionState
    {
        get
        {
            if (disposed || connection.State != ConnectionState.Open || connection.Handle is null)
                return DatabaseTransactionState.Unknown;
            return raw.sqlite3_get_autocommit(connection.Handle) == 0
                ? DatabaseTransactionState.Active : DatabaseTransactionState.Inactive;
        }
    }

    public void BeginTransaction()
    {
        if (TransactionState != DatabaseTransactionState.Inactive)
            throw new InvalidOperationException("A SQLite transaction cannot begin in the current connection state.");
        ClearCompletedTransaction();
        transaction = connection.BeginTransaction(deferred: false);
    }

    public void CommitTransaction()
    {
        RequireTransaction().Commit();
        ClearCompletedTransaction();
    }

    public void RollbackTransaction()
    {
        // SQLite can have rolled back itself after certain statement failures.
        if (TransactionState == DatabaseTransactionState.Inactive)
        {
            ClearCompletedTransaction();
            return;
        }
        RequireTransaction().Rollback();
        ClearCompletedTransaction();
    }

    public void Savepoint(string name)
    {
        DatabaseQuery.ValidateIdentifier(name);
        RequireTransaction().Save(name);
    }

    public void RollbackToSavepoint(string name)
    {
        DatabaseQuery.ValidateIdentifier(name);
        RequireTransaction().Rollback(name);
    }

    public void ReleaseSavepoint(string name)
    {
        DatabaseQuery.ValidateIdentifier(name);
        RequireTransaction().Release(name);
    }

    public IReadOnlyList<DatabaseRow> Select(DatabaseQuery query) => Select(query, false);

    internal IReadOnlyList<DatabaseRow> SelectForProjection(DatabaseQuery query) => Select(query, true);

    private IReadOnlyList<DatabaseRow> Select(DatabaseQuery query, bool forProjection)
    {
        query = ResolveQuery(query);
        var parameters = new List<DatabaseValue>();
        string sql = DatabaseQuerySql.Read(query, DatabaseSchemaProvider.SQLite, Identifier, parameters);
        using var command = CreateCommand(sql, parameters);
        return ReadRows(command, forProjection);
    }

    public long Count(DatabaseQuery query)
    {
        query = ResolveQuery(query, projectionRequired: false);
        var parameters = new List<DatabaseValue>();
        string sql = DatabaseQuerySql.Read(query, DatabaseSchemaProvider.SQLite, Identifier, parameters,
            inner => $"SELECT COUNT(*) FROM ({inner})");
        using var command = CreateCommand(sql, parameters);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public bool Exists(DatabaseQuery query)
    {
        query = ResolveQuery(query, projectionRequired: false);
        var parameters = new List<DatabaseValue>();
        string sql = DatabaseQuerySql.Read(query, DatabaseSchemaProvider.SQLite, Identifier, parameters,
            inner => $"SELECT EXISTS({inner})");
        using var command = CreateCommand(sql, parameters);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 0;
    }

    public long Insert(string table, IReadOnlyDictionary<string, DatabaseValue> values)
    {
        var parameters = new List<DatabaseValue>();
        using var command = CreateCommand(InsertSql(table, values, parameters), parameters);
        return command.ExecuteNonQuery();
    }

    public long InsertMany(string table, IReadOnlyList<IReadOnlyDictionary<string, DatabaseValue>> rows,
        CancellationToken cancellationToken)
    {
        SqliteCommand? command = null;
        string[] kinds = [];
        string[]? columns = null;
        DatabaseValue[] captured = [];
        long affected = 0;
        try
        {
            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // For ordinary dictionaries, Keys, Values and pair enumeration
                // use the same order. Reuse only the exact validated column and
                // value-kind sequence of the previous row. Other providers of
                // IReadOnlyDictionary retain their original enumeration path.
                bool ordinaryDictionary = row?.GetType() == typeof(Dictionary<string, DatabaseValue>);
                if (ordinaryDictionary && command is not null && columns is not null &&
                    TryRebindBatchRow(command, (Dictionary<string, DatabaseValue>)row!, columns, kinds, captured))
                {
                    affected = checked(affected + command.ExecuteNonQuery());
                    continue;
                }
                var parameters = new List<DatabaseValue>();
                // Build the command and its signature from the same local
                // snapshot. Later mutations of a caller-owned dictionary cannot
                // leave a partially updated or mismatched parameter shape.
                var current = ordinaryDictionary ? SnapshotBatchRow((Dictionary<string, DatabaseValue>)row!) : row!;
                string sql = InsertSql(table, current, parameters);
                if (command is null || command.CommandText != sql || !kinds.SequenceEqual(parameters.Select(value => value.Kind)))
                {
                    command?.Dispose();
                    command = CreateCommand(sql, parameters);
                    kinds = parameters.Select(value => value.Kind).ToArray();
                }
                else
                {
                    for (int i = 0; i < parameters.Count; i++)
                        command.Parameters[i].Value = ParameterValue(parameters[i]);
                }
                columns = ordinaryDictionary ? current.Keys.ToArray() : null;
                if (columns is not null && captured.Length != columns.Length)
                    captured = new DatabaseValue[columns.Length];
                affected = checked(affected + command.ExecuteNonQuery());
            }
            return affected;
        }
        finally { command?.Dispose(); }
    }

    private static Dictionary<string, DatabaseValue> SnapshotBatchRow(Dictionary<string, DatabaseValue> row)
    {
        var snapshot = new Dictionary<string, DatabaseValue>(row.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (column, value) in row)
            if (!snapshot.TryAdd(column, value))
                throw new InvalidOperationException("Database writes cannot contain duplicate column names.");
        return snapshot;
    }

    private static bool TryRebindBatchRow(SqliteCommand command, Dictionary<string, DatabaseValue> row,
        string[] columns, string[] kinds, DatabaseValue[] captured)
    {
        if (row.Count != columns.Length)
            return false;
        int index = 0;
        foreach (var (column, value) in row)
        {
            if (index >= columns.Length || !string.Equals(columns[index], column, StringComparison.Ordinal) || value is null ||
                kinds[index] != value.Kind)
                return false;
            captured[index++] = value;
        }
        if (index != columns.Length)
            return false;
        // Only set provider parameters after proving the complete shape, so
        // every value comes from the validated key/value enumeration.
        for (int i = 0; i < captured.Length; i++)
            command.Parameters[i].Value = ParameterValue(captured[i]);
        return true;
    }

    public IReadOnlyList<DatabaseRow> InsertReturning(string table, IReadOnlyDictionary<string, DatabaseValue> values,
        IReadOnlyList<string> columns)
    {
        if (!SupportsReturning)
            throw new InvalidOperationException("This SQLite library does not support INSERT RETURNING.");
        if (columns.Count == 0)
            throw new InvalidOperationException("InsertReturning requires at least one return column.");
        var parameters = new List<DatabaseValue>();
        string sql = InsertSql(table, values, parameters) + " RETURNING " + JoinIdentifiers(columns);
        using var command = CreateCommand(sql, parameters);
        return ReadRows(command);
    }

    public long Update(DatabaseQuery query, IReadOnlyDictionary<string, DatabaseValue> values)
    {
        ValidateWrite(query);
        query = ResolveQuery(query, projectionRequired: false);
        ValidateColumns(values);
        if (values.Count == 0)
            throw new InvalidOperationException("Update requires at least one value.");
        var parameters = new List<DatabaseValue>();
        string assignments = string.Join(", ", values.Select(entry => $"{Identifier(entry.Key)} = {Bind(parameters, entry.Value)}"));
        var sql = new StringBuilder($"UPDATE {Identifier(query.Table)} SET {assignments}");
        AppendPredicates(sql, query, parameters);
        using var command = CreateCommand(sql.ToString(), parameters);
        return command.ExecuteNonQuery();
    }

    public long Delete(DatabaseQuery query)
    {
        ValidateWrite(query);
        query = ResolveQuery(query, projectionRequired: false);
        var parameters = new List<DatabaseValue>();
        var sql = new StringBuilder($"DELETE FROM {Identifier(query.Table)}");
        AppendPredicates(sql, query, parameters);
        using var command = CreateCommand(sql.ToString(), parameters);
        return command.ExecuteNonQuery();
    }

    public IReadOnlyList<DatabaseRow> QuerySql(string sql, IReadOnlyDictionary<string, DatabaseValue> parameters) =>
        ExecuteRaw(sql, parameters, ReadRows);

    internal IReadOnlyList<DatabaseRow> QuerySqlForProjection(string sql, IReadOnlyDictionary<string, DatabaseValue> parameters) =>
        ExecuteRaw(sql, parameters, static command => ReadRows(command, true));

    public long ExecuteSql(string sql, IReadOnlyDictionary<string, DatabaseValue> parameters) =>
        ExecuteRaw(sql, parameters, command => Math.Max(0L, command.ExecuteNonQuery()));

    public IReadOnlyList<string> Tables()
    {
        using var command = CreateCommand("""
            SELECT name FROM sqlite_schema
            WHERE type = 'table' AND lower(substr(name, 1, 7)) <> 'sqlite_'
            ORDER BY name
            """, []);
        return ReadNames(command);
    }

    public IReadOnlyList<string> Columns(string table)
    {
        DatabaseQuery.ValidateIdentifier(table);
        using var command = CreateCommand("""
            SELECT name FROM pragma_table_xinfo(@p0)
            WHERE hidden <> 1 ORDER BY cid
            """, [new DatabaseValue(table)]);
        return ReadNames(command);
    }

    public IReadOnlyList<string> EditablePrimaryKey(string table)
    {
        DatabaseQuery.ValidateIdentifier(table);
        using var command = CreateCommand("""
            SELECT name FROM pragma_table_xinfo(@p0)
            WHERE pk > 0 ORDER BY pk
            """, [new DatabaseValue(table)]);
        return ReadNames(command);
    }

    public IReadOnlyList<DatabaseRow> SelectForEdit(DatabaseQuery query)
    {
        // BeginTransaction uses SQLite's IMMEDIATE mode, which reserves a
        // write transaction before reading the editable row.
        if (TransactionState != DatabaseTransactionState.Active)
            throw new InvalidOperationException("An editable row requires an active transaction.");
        return Select(query);
    }

    private static DatabaseQuery ResolveQuery(DatabaseQuery query, bool projectionRequired = true)
    {
        query.ValidateRead(projectionRequired);
        var resolved = query.Resolve(table => table, _ => { }, null);
        resolved.ValidateRead(projectionRequired);
        return resolved;
    }

    private static string InsertSql(string table, IReadOnlyDictionary<string, DatabaseValue> values,
        List<DatabaseValue> parameters)
    {
        ValidateColumns(values);
        string quotedTable = Identifier(table);
        if (values.Count == 0)
            return $"INSERT INTO {quotedTable} DEFAULT VALUES";
        return $"INSERT INTO {quotedTable} ({JoinIdentifiers(values.Keys)}) VALUES " +
            $"({string.Join(", ", values.Values.Select(value => Bind(parameters, value)))})";
    }

    private static void AppendPredicates(StringBuilder sql, DatabaseQuery query, List<DatabaseValue> parameters) =>
        DatabaseQuerySql.AppendPredicates(sql, query, DatabaseSchemaProvider.SQLite, Identifier, parameters);

    private static void ValidateWrite(DatabaseQuery query)
    {
        if (query.RequiresJoinedQuerySupport)
            throw new InvalidOperationException("Update and Delete do not accept table aliases, joins or named projections.");
        if (!query.HasFilters && !query.AllowAllRows)
            throw new InvalidOperationException("Update and Delete require a predicate or an explicit AllRows selection.");
        if (query.Columns.Count != 0 || query.LimitCount.HasValue || query.Orders.Count != 0)
            throw new InvalidOperationException("Update and Delete do not accept projection, ordering or pagination.");
        if (query.HasWriteIncompatibleShape)
            throw new InvalidOperationException("Update and Delete do not accept grouped queries, aggregates, subqueries or analytic queries.");
    }

    private static void ValidateColumns(IReadOnlyDictionary<string, DatabaseValue> values)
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

    private static string Identifier(string name)
    {
        DatabaseQuery.ValidateIdentifier(name);
        return "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private static string JoinIdentifiers(IEnumerable<string> names) =>
        string.Join(", ", names.Select(Identifier));

    private static string Bind(List<DatabaseValue> parameters, DatabaseValue value)
    {
        string name = ParameterName(parameters.Count);
        parameters.Add(value);
        return name;
    }

    private static string ParameterName(int index) => "@p" + index.ToString(CultureInfo.InvariantCulture);

    private static object ParameterValue(DatabaseValue value) => value.Value switch
    {
        null => DBNull.Value,
        bool boolean => boolean ? 1L : 0L,
        DateTimeOffset date => date.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        TimeSpan duration => duration.ToString("c", CultureInfo.InvariantCulture),
        object scalar => scalar
    };

    private SqliteCommand CreateCommand(string sql, IReadOnlyList<DatabaseValue> parameters)
    {
        var command = CreateCommand(sql);
        try
        {
            for (int i = 0; i < parameters.Count; i++)
                command.Parameters.AddWithValue(ParameterName(i), ParameterValue(parameters[i]));
            return command;
        }
        catch
        {
            command.Dispose();
            throw;
        }
    }

    private SqliteCommand CreateCommand(string sql)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (transaction is not null && TransactionState != DatabaseTransactionState.Active)
            throw new InvalidOperationException("The SQLite transaction ended unexpectedly.");
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        return command;
    }

    private static IReadOnlyList<DatabaseRow> ReadRows(SqliteCommand command) => ReadRows(command, false);

    private static IReadOnlyList<DatabaseRow> ReadRows(SqliteCommand command, bool forProjection)
    {
        using var reader = command.ExecuteReader();
        var names = new string[reader.FieldCount];
        for (int i = 0; i < names.Length; i++)
            names[i] = reader.GetName(i);
        var columns = Array.AsReadOnly(names);
        var rows = new List<DatabaseRow>();
        while (reader.Read())
        {
            if (forProjection)
            {
                var scalars = new object?[names.Length];
                for (int i = 0; i < scalars.Length; i++)
                    scalars[i] = DatabaseValue.Normalize(ReadValue(reader, i));
                rows.Add(DatabaseRow.FromOwnedScalars(columns, scalars));
            }
            else
            {
                var values = new DatabaseValue[names.Length];
                for (int i = 0; i < values.Length; i++)
                    values[i] = new DatabaseValue(ReadValue(reader, i));
                rows.Add(DatabaseRow.FromOwnedValues(columns, values));
            }
        }
        return rows.AsReadOnly();
    }

    private static object? ReadValue(SqliteDataReader reader, int index)
    {
        // GetValue preserves each row's native SQLite storage class and
        // returns DBNull for NULL, avoiding a separate native null check.
        var value = reader.GetValue(index);
        return value is DBNull ? null : value;
    }

    private static IReadOnlyList<string> ReadNames(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        var names = new List<string>();
        while (reader.Read())
            names.Add(reader.GetString(0));
        return names.AsReadOnly();
    }

    // Raw SQL is a driver-specific escape hatch outside a GeoBasic Transaction.
    // Authorize at prepare time to keep transaction control and connection-wide
    // configuration changes in the adapter, avoiding brittle SQL text inspection.
    private static readonly strdelegate_authorizer AuthorizeRaw = (_, operation, first, second, _, _) =>
    {
        if (operation is raw.SQLITE_TRANSACTION or raw.SQLITE_SAVEPOINT or raw.SQLITE_ATTACH or raw.SQLITE_DETACH)
            return raw.SQLITE_DENY;
        if (operation == raw.SQLITE_PRAGMA && second is not null &&
            first?.ToLowerInvariant() is not ("table_info" or "table_xinfo" or "table_list" or "foreign_key_list" or
                "index_list" or "index_info" or "index_xinfo"))
            return raw.SQLITE_DENY;
        if (operation == raw.SQLITE_FUNCTION && string.Equals(second, "load_extension", StringComparison.OrdinalIgnoreCase))
            return raw.SQLITE_DENY;
        return raw.SQLITE_OK;
    };

    private T ExecuteRaw<T>(string sql, IReadOnlyDictionary<string, DatabaseValue> parameters, Func<SqliteCommand, T> execute)
    {
        if (TransactionState != DatabaseTransactionState.Inactive)
            throw new InvalidOperationException("Raw SQL is only available outside a managed database transaction.");
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        ArgumentNullException.ThrowIfNull(parameters);
        var handle = connection.Handle!;
        if (raw.sqlite3_set_authorizer(handle, AuthorizeRaw, null) != raw.SQLITE_OK)
            throw new InvalidOperationException("Could not configure the SQLite raw SQL authorizer.");
        try
        {
            using var command = CreateCommand(sql);
            foreach (var entry in parameters)
            {
                ValidateParameterName(entry.Key);
                command.Parameters.AddWithValue(entry.Key, ParameterValue(entry.Value));
            }
            return execute(command);
        }
        finally
        {
            raw.sqlite3_set_authorizer(handle, (strdelegate_authorizer)null!, null);
        }
    }

    private static void ValidateParameterName(string name)
    {
        string bare = name.Length > 0 && name[0] is '@' or ':' or '$' ? name[1..] : name;
        if (bare.Length == 0 || !(char.IsLetter(bare[0]) || bare[0] == '_') ||
            bare.Any(character => !char.IsLetterOrDigit(character) && character != '_'))
            throw new InvalidOperationException("Raw SQLite SQL requires named parameters.");
    }

    private SqliteTransaction RequireTransaction() =>
        TransactionState == DatabaseTransactionState.Active && transaction is not null
            ? transaction
            : throw new InvalidOperationException("No active SQLite transaction.");

    private void ClearCompletedTransaction()
    {
        var completed = transaction;
        transaction = null;
        // A native rollback may already have completed the provider transaction.
        try { completed?.Dispose(); }
        catch (SqliteException) when (TransactionState == DatabaseTransactionState.Inactive) { }
        catch (InvalidOperationException) when (TransactionState == DatabaseTransactionState.Inactive) { }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { transaction?.Dispose(); }
        finally { connection.Dispose(); }
    }
}
