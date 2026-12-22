using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text;

namespace GeoBasic.Core;

// Shared server-provider CRUD, parameters and materialisation. Dialect and
// native transaction-state handling remain the responsibility of each adapter.
internal abstract class AdoDatabaseConnection(DbConnection connection, int commandTimeout = 30) :
    IDatabaseConnection, IDatabaseSchemaConnection, IDatabaseUiEditConnection, IDatabaseBatchInsertConnection
{
    protected DbConnection Connection { get; } = connection;
    protected DbTransaction? Transaction { get; set; }
    protected bool IsDisposed { get; private set; }
    private bool migrationLockHeld;
    internal bool IsConnectionOpen => !IsDisposed && Connection.State == ConnectionState.Open;

    public virtual bool SupportsTransactions => true;
    public virtual bool SupportsSavepoints => true;
    public virtual bool SupportsReturning => true;
    public bool SupportsJoinedQueries => true;
    public bool SupportsAdvancedQueries => true;
    public bool SupportsAnalyticQueries => true;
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
    protected virtual void VerifyEditableTable(string table) => VerifyPortableTable(table);
    protected virtual string DefaultValuesSql => "DEFAULT VALUES";

    protected abstract DatabaseSchemaProvider SchemaProvider { get; }
    public bool SupportsTransactionalDdl => SchemaProvider != DatabaseSchemaProvider.MySQL;

    public virtual bool TableExists(string table)
    {
        DatabaseSchemaNames.Validate(table);
        var names = Tables();
        if (names.Contains(table, StringComparer.Ordinal))
            return true;
        int matches = names.Count(name => name.Equals(table, StringComparison.OrdinalIgnoreCase));
        return matches switch
        {
            0 => false,
            1 => true,
            _ => throw new InvalidOperationException($"Database table name '{table}' is ambiguous.")
        };
    }

    public void ValidateSchema(DatabaseSchemaOperation operation) => DatabaseSchemaDialect.Render(SchemaProvider, operation);

    public void ApplySchema(DatabaseSchemaOperation operation)
    {
        ValidateSchema(operation);
        var state = TransactionState;
        if (state == DatabaseTransactionState.Unknown || state == DatabaseTransactionState.Active && !SupportsTransactionalDdl)
            throw new InvalidOperationException("Schema changes cannot run in the current database transaction state.");
        if (state == DatabaseTransactionState.Inactive)
            EnsureRawState();
        try
        {
            var statement = RenderResolvedSchemaOperation(ResolveSchemaOperation(operation));
            using var command = CreateCommand(statement.Sql, statement.Parameters);
            ExecuteCommand(command, current => current.ExecuteNonQuery());
        }
        finally
        {
            if (state == DatabaseTransactionState.Inactive)
                EnsureRawState();
        }
    }

    protected virtual DatabaseSchemaStatement RenderResolvedSchemaOperation(DatabaseSchemaOperation operation) =>
        DatabaseSchemaDialect.Render(SchemaProvider, operation);

    private DatabaseSchemaOperation ResolveSchemaOperation(DatabaseSchemaOperation operation)
    {
        string Column(string table, string name) => ResolveColumnNames ? ResolveName(name, Columns(table)) : name;
        return operation switch
        {
            CreateTableOperation create => new CreateTableOperation(ResolveForeignKeys(create.Table)),
            AddColumnOperation add => new AddColumnOperation(ResolveTable(add.Table), add.Column),
            DropTableOperation drop => new DropTableOperation(ResolveTable(drop.Table)),
            DropColumnOperation drop => new DropColumnOperation(ResolveTable(drop.Table), Column(drop.Table, drop.Column)),
            RenameTableOperation rename => new RenameTableOperation(ResolveTable(rename.Table), rename.NewName),
            RenameColumnOperation rename => new RenameColumnOperation(ResolveTable(rename.Table), Column(rename.Table, rename.Column), rename.NewName),
            CreateIndexOperation index => new CreateIndexOperation(ResolveTable(index.Table), index.Name,
                index.Columns.Select(name => Column(index.Table, name)).ToArray(), index.Unique),
            _ => throw new InvalidOperationException("Unknown database schema operation.")
        };
    }

    private DatabaseTable ResolveForeignKeys(DatabaseTable table)
    {
        if (!ResolveColumnNames || table.ForeignKeys.Count == 0)
            return table;
        var resolved = new DatabaseTable(table.Name);
        foreach (var column in table.Columns) resolved = resolved.Column(column);
        if (table.PrimaryKeyColumns.Count > 0) resolved = resolved.PrimaryKey(table.PrimaryKeyColumns);
        foreach (var unique in table.UniqueConstraints) resolved = resolved.Unique(unique);
        foreach (var foreign in table.ForeignKeys)
        {
            bool self = foreign.Table.Equals(table.Name, StringComparison.OrdinalIgnoreCase);
            string referencedTable = self ? table.Name : ResolveTable(foreign.Table);
            var references = self ? foreign.References :
                foreign.References.Select(name => ResolveName(name, Columns(referencedTable))).ToArray();
            resolved = resolved.ForeignKey(foreign.Columns, referencedTable, references, foreign.OnDelete);
        }
        return resolved;
    }

    public void AcquireMigrationLock()
    {
        if (migrationLockHeld)
            throw new InvalidOperationException("This connection already holds a migration lock.");
        EnsureRawState();
        object? result;
        try
        {
            using var command = CreateCommand(SchemaProvider switch
            {
                DatabaseSchemaProvider.PostgreSQL => "SELECT pg_catalog.pg_advisory_lock(783752701268613)",
                DatabaseSchemaProvider.MySQL => "SELECT GET_LOCK(CONCAT('geobasic:', LEFT(SHA2(LOWER(DATABASE()), 256), 48)), 30)",
                DatabaseSchemaProvider.SQLServer => "DECLARE @result int; EXEC @result = sys.sp_getapplock @Resource = N'GeoBasic:migrations:v1', @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 30000; SELECT @result",
                _ => throw new InvalidOperationException("This driver does not support migration locking.")
            });
            // pg_advisory_lock returns PostgreSQL's void type. Drain the
            // result without asking the provider to materialise a void value.
            result = SchemaProvider == DatabaseSchemaProvider.PostgreSQL ? command.ExecuteNonQuery() : command.ExecuteScalar();
        }
        catch
        {
            // The server may have acquired a session lock before the command
            // timed out. Closing the session is the reliable release in that case.
            Connection.Close();
            throw;
        }
        bool acquired = SchemaProvider switch
        {
            DatabaseSchemaProvider.PostgreSQL => true,
            DatabaseSchemaProvider.MySQL => result is not null and not DBNull && Convert.ToInt32(result, CultureInfo.InvariantCulture) == 1,
            DatabaseSchemaProvider.SQLServer => result is not null and not DBNull && Convert.ToInt32(result, CultureInfo.InvariantCulture) >= 0,
            _ => false
        };
        if (!acquired)
            throw new InvalidOperationException("Could not acquire the database migration lock.");
        migrationLockHeld = true;
    }

    public void ReleaseMigrationLock()
    {
        if (!migrationLockHeld)
            return;
        migrationLockHeld = false;
        if (Connection.State != ConnectionState.Open)
            return;
        try
        {
            EnsureRawState();
            using var command = CreateCommand(SchemaProvider switch
            {
                DatabaseSchemaProvider.PostgreSQL => "SELECT pg_catalog.pg_advisory_unlock(783752701268613)",
                DatabaseSchemaProvider.MySQL => "SELECT RELEASE_LOCK(CONCAT('geobasic:', LEFT(SHA2(LOWER(DATABASE()), 256), 48)))",
                DatabaseSchemaProvider.SQLServer => "DECLARE @result int; EXEC @result = sys.sp_releaseapplock @Resource = N'GeoBasic:migrations:v1', @LockOwner = 'Session'; SELECT @result",
                _ => throw new InvalidOperationException("This driver does not support migration locking.")
            });
            object? result = command.ExecuteScalar();
            bool released = SchemaProvider switch
            {
                DatabaseSchemaProvider.PostgreSQL => result is true,
                DatabaseSchemaProvider.MySQL => result is not null and not DBNull && Convert.ToInt32(result, CultureInfo.InvariantCulture) == 1,
                DatabaseSchemaProvider.SQLServer => result is not null and not DBNull && Convert.ToInt32(result, CultureInfo.InvariantCulture) >= 0,
                _ => false
            };
            if (!released)
                throw new InvalidOperationException("The database migration lock could not be released.");
        }
        catch
        {
            Connection.Close();
            throw;
        }
    }

    public abstract IReadOnlyList<string> Tables();
    public abstract IReadOnlyList<string> Columns(string table);

    public IReadOnlyList<DatabaseRow> Select(DatabaseQuery query)
    {
        query = ResolveQuery(query);
        var parameters = new List<DatabaseValue>();
        string sql = DatabaseQuerySql.Read(query, SchemaProvider, QuoteIdentifier, parameters);
        using var command = CreateCommand(sql, parameters);
        return ExecuteCommand(command, current => ReadRows(current, query));
    }

    public IReadOnlyList<string> EditablePrimaryKey(string table)
    {
        table = ResolveTable(table);
        VerifyEditableTable(table);
        using var command = CreateCommand(SchemaProvider switch
        {
            DatabaseSchemaProvider.PostgreSQL => """
                SELECT a.attname
                FROM pg_catalog.pg_constraint AS k
                JOIN pg_catalog.pg_class AS c ON c.oid = k.conrelid
                CROSS JOIN LATERAL unnest(k.conkey) WITH ORDINALITY AS pk_column(attnum, position)
                JOIN pg_catalog.pg_attribute AS a ON a.attrelid = c.oid AND a.attnum = pk_column.attnum
                WHERE pg_catalog.pg_table_is_visible(c.oid) AND c.relname = @p0
                  AND c.relkind IN ('r', 'p') AND k.contype = 'p'
                ORDER BY pk_column.position
                """,
            DatabaseSchemaProvider.MySQL => """
                SELECT COLUMN_NAME
                FROM information_schema.KEY_COLUMN_USAGE
                WHERE CAST(TABLE_SCHEMA AS BINARY) = CAST(DATABASE() AS BINARY)
                  AND (CASE WHEN @@lower_case_table_names = 0
                       THEN CAST(TABLE_NAME AS BINARY) = CAST(@p0 AS BINARY)
                       ELSE LOWER(TABLE_NAME) = LOWER(@p0) END)
                  AND CONSTRAINT_NAME = 'PRIMARY'
                ORDER BY ORDINAL_POSITION
                """,
            DatabaseSchemaProvider.SQLServer => """
                SELECT c.name
                FROM sys.indexes AS i
                JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                WHERE i.object_id = OBJECT_ID(QUOTENAME(@p0), N'U')
                  AND i.is_primary_key = 1 AND i.is_disabled = 0 AND ic.key_ordinal > 0
                ORDER BY ic.key_ordinal
                """,
            _ => throw new InvalidOperationException("This database driver does not support editable queries.")
        }, [new DatabaseValue(table)]);
        return ReadNames(command);
    }

    // This narrow read is constructed from the verified primary-key mapping, never
    // from arbitrary SQL or an arbitrary caller query. The row lock prevents
    // a concurrent writer changing the old cell between the strict-value
    // comparison and the conditional UPDATE, even with insensitive collations.
    public IReadOnlyList<DatabaseRow> SelectForEdit(DatabaseQuery query)
    {
        if (TransactionState != DatabaseTransactionState.Active)
            throw new InvalidOperationException("An editable row requires an active transaction.");
        query = ResolveQuery(query);
        var parameters = new List<DatabaseValue>();
        var sql = new StringBuilder("SELECT ").Append(JoinIdentifiers(query.Projections.Select(projection => projection.Column)))
            .Append(" FROM ").Append(QuoteIdentifier(query.Table));
        if (SchemaProvider == DatabaseSchemaProvider.SQLServer)
            sql.Append(" WITH (UPDLOCK, HOLDLOCK)");
        AppendPredicates(sql, query, parameters);
        if (SchemaProvider is DatabaseSchemaProvider.PostgreSQL or DatabaseSchemaProvider.MySQL)
            sql.Append(" FOR UPDATE");
        using var command = CreateCommand(sql.ToString(), parameters);
        return ExecuteCommand(command, current => ReadRows(current, query));
    }

    public virtual long Count(DatabaseQuery query)
    {
        query = ResolveQuery(query, projectionRequired: false);
        var parameters = new List<DatabaseValue>();
        using var command = CreateCommand(DatabaseQuerySql.Read(query, SchemaProvider, QuoteIdentifier, parameters, CountSql), parameters);
        return ExecuteCommand(command, command => Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture));
    }

    public virtual bool Exists(DatabaseQuery query)
    {
        query = ResolveQuery(query, projectionRequired: false);
        var parameters = new List<DatabaseValue>();
        using var command = CreateCommand(DatabaseQuerySql.Read(query, SchemaProvider, QuoteIdentifier, parameters, ExistsSql), parameters);
        return ExecuteCommand(command, command => Convert.ToBoolean(command.ExecuteScalar(), CultureInfo.InvariantCulture));
    }

    protected virtual string CountSql(string inner) => $"SELECT COUNT(*) FROM ({inner}) AS geobasic_count";
    protected virtual string ExistsSql(string inner) => $"SELECT EXISTS({inner})";

    public long Insert(string table, IReadOnlyDictionary<string, DatabaseValue> values)
    {
        table = ResolveTable(table);
        VerifyPortableTable(table);
        return InsertResolved(table, ResolveWriteValues(table, values));
    }

    public long InsertMany(string table, IReadOnlyList<IReadOnlyDictionary<string, DatabaseValue>> rows,
        CancellationToken cancellationToken)
    {
        if (rows.Count == 0) return 0;
        cancellationToken.ThrowIfCancellationRequested();
        table = ResolveTable(table);
        VerifyPortableTable(table);
        var columns = ResolveColumnNames && rows.Any(row => row.Count > 0) ? Columns(table) : null;
        long affected = 0;
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            affected = checked(affected + InsertResolved(table, ResolveWriteValues(table, row, columns)));
        }
        return affected;
    }

    private long InsertResolved(string table, IReadOnlyDictionary<string, DatabaseValue> values)
    {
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
        query = ResolveQuery(query, projectionRequired: false);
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
        query = ResolveQuery(query, projectionRequired: false);
        var parameters = new List<DatabaseValue>();
        var sql = new StringBuilder($"DELETE FROM {QuoteIdentifier(query.Table)}");
        AppendPredicates(sql, query, parameters);
        using var command = CreateCommand(sql.ToString(), parameters);
        return ExecuteCommand(command, ExecuteNonQuery);
    }

    protected virtual string SelectSql(DatabaseQuery query, string projection, List<DatabaseValue> parameters) =>
        DatabaseQuerySql.Select(query, projection, SchemaProvider, QuoteIdentifier, parameters);

    protected virtual string InsertSql(string table, IReadOnlyDictionary<string, DatabaseValue> values,
        List<DatabaseValue> parameters, IReadOnlyList<string>? returning = null)
    {
        string body = values.Count == 0 ? DefaultValuesSql :
            $"({JoinIdentifiers(values.Keys)}) VALUES ({string.Join(", ", values.Values.Select(value => Bind(parameters, value)))})";
        string sql = $"INSERT INTO {QuoteIdentifier(table)} {body}";
        return returning is null ? sql : sql + " RETURNING " + JoinIdentifiers(returning);
    }

    protected void AppendPredicates(StringBuilder sql, DatabaseQuery query, List<DatabaseValue> parameters) =>
        DatabaseQuerySql.AppendPredicates(sql, query, SchemaProvider, QuoteIdentifier, parameters);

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
        if (query.RequiresJoinedQuerySupport)
            throw new InvalidOperationException("Update and Delete do not accept table aliases, joins or named projections.");
        if (!query.HasFilters && !query.AllowAllRows)
            throw new InvalidOperationException("Update and Delete require a predicate or an explicit AllRows selection.");
        if (query.Columns.Count != 0 || query.LimitCount.HasValue || query.Orders.Count != 0)
            throw new InvalidOperationException("Update and Delete do not accept projection, ordering or pagination.");
        if (query.HasWriteIncompatibleShape)
            throw new InvalidOperationException("Update and Delete do not accept grouped queries, aggregates, subqueries or analytic queries.");
    }

    private DatabaseQuery ResolveQuery(DatabaseQuery query, bool projectionRequired = true)
    {
        query.ValidateRead(projectionRequired);
        var tables = new Dictionary<string, string>(StringComparer.Ordinal);
        var verified = new HashSet<string>(StringComparer.Ordinal);
        var columns = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        string ResolveCached(string name)
        {
            if (!tables.TryGetValue(name, out var physical)) tables.Add(name, physical = ResolveTable(name));
            return physical;
        }
        void VerifyCached(string name)
        {
            if (verified.Add(name)) VerifyPortableTable(name);
        }
        IReadOnlyList<string> ColumnsCached(string name)
        {
            if (!columns.TryGetValue(name, out var names)) columns.Add(name, names = Columns(name));
            return names;
        }
        var resolved = query.Resolve(ResolveCached, VerifyCached, ResolveColumnNames ? ColumnsCached : null);
        resolved.ValidateRead(projectionRequired);
        return resolved;
    }

    private IReadOnlyDictionary<string, DatabaseValue> ResolveWriteValues(string table, IReadOnlyDictionary<string, DatabaseValue> values,
        IReadOnlyList<string>? columns = null)
    {
        ValidateColumns(values);
        if (!ResolveColumnNames || values.Count == 0)
            return values;
        columns ??= Columns(table);
        var names = values.Keys.Select(name => ResolveName(name, columns));
        return names.Zip(values.Values).ToDictionary(pair => pair.First, pair => pair.Second, StringComparer.OrdinalIgnoreCase);
    }

    private IReadOnlyList<string> ResolveNames(string table, IReadOnlyList<string> names)
    {
        if (!ResolveColumnNames || names.Count == 0)
            return names;
        var columns = Columns(table);
        return names.Select(name => ResolveName(name, columns)).ToArray();
    }

    protected static string ResolveName(string name, IReadOnlyList<string> available) =>
        DatabaseQuery.ResolveIdentifier(name, available);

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

    private IReadOnlyList<DatabaseRow> ReadRows(DbCommand command) => ReadRows(command, null);

    private IReadOnlyList<DatabaseRow> ReadRows(DbCommand command, DatabaseQuery? query)
    {
        using var reader = command.ExecuteReader();
        var names = new string[reader.FieldCount];
        for (int i = 0; i < names.Length; i++)
            names[i] = reader.GetName(i);
        var columns = Array.AsReadOnly(names);
        var integralSums = query is null ? null : Enumerable.Range(0, names.Length)
            .Select(index => IsSumProjection(query, index, query.CommonTables, query.CommonTables.Count)).ToArray();
        var rows = new List<DatabaseRow>();
        while (reader.Read())
        {
            var values = new DatabaseValue[names.Length];
            for (int i = 0; i < values.Length; i++)
                values[i] = reader.IsDBNull(i) ? new DatabaseValue(null) :
                    ReadProjectedValue(reader.GetValue(i), integralSums?[i] == true);
            rows.Add(DatabaseRow.FromOwnedValues(columns, values));
        }
        return rows.AsReadOnly();
    }

    private DatabaseValue ReadProjectedValue(object value, bool integralSum)
    {
        // PostgreSQL and MySQL return decimal for SUM over integer columns.
        // Preserve integral aggregate values as the portable Integer type,
        // without changing native raw SQL decimal conversions.
        if (integralSum && value is decimal number && decimal.Truncate(number) == number)
            return new DatabaseValue(checked((long)number));
        return ReadValue(value);
    }

    // SUM over integer columns is an exact numeric on PostgreSQL and MySQL.
    // Carry that projection's origin through CTE column references, subqueries
    // and compound operand positions before reading the native result.
    private static bool IsSumProjection(DatabaseQuery query, int index, IReadOnlyList<DatabaseCommonTable> tables, int visible)
    {
        if (query.Projections.Count == 0)
        {
            if (query.Joins.Count == 0 && FindCommonTable(query.Table, tables, visible) is int position)
                return IsSumProjection(tables[position].Query, index, tables, position);
        }
        else if (index < query.Projections.Count)
        {
            var projection = query.Projections[index];
            bool sum = projection.Expression is null
                ? IsSumColumn(query, projection.Column, tables, visible)
                : IsSumExpression(query, projection.Expression, tables, visible);
            if (sum) return true;
        }
        return query.SetOperations.Any(operation => IsSumProjection(operation.Query, index, tables, visible));
    }

    private static bool IsSumExpression(DatabaseQuery query, DatabaseExpression? expression,
        IReadOnlyList<DatabaseCommonTable> tables, int visible) => expression switch
    {
        DatabaseColumnExpression { IsOuter: false } column => IsSumColumn(query, column.Column, tables, visible),
        DatabaseAggregateExpression aggregate when aggregate.Function is "MIN" or "MAX" =>
            IsSumExpression(query, aggregate.Operand, tables, visible),
        DatabaseAggregateExpression aggregate => aggregate.Function == "SUM",
        DatabaseWindowExpression window when window.Function is "MIN" or "MAX" or "LAG" or "LEAD" or "FIRST_VALUE" or "LAST_VALUE" =>
            IsSumExpression(query, window.Operand, tables, visible),
        DatabaseWindowExpression window => window.Function == "SUM",
        DatabaseSubqueryExpression subquery when subquery.Query.Projections.Count == 1 =>
            IsSumProjection(subquery.Query, 0, tables, visible),
        _ => false
    };

    private static bool IsSumColumn(DatabaseQuery query, string column, IReadOnlyList<DatabaseCommonTable> tables, int visible)
    {
        if (visible == 0) return false;
        var reference = query.Reference(column);
        string source = reference.Alias is null || StringComparer.OrdinalIgnoreCase.Equals(reference.Alias, query.BaseAlias)
            ? query.Table : query.Joins.First(join => StringComparer.OrdinalIgnoreCase.Equals(join.Alias, reference.Alias)).Table;
        if (FindCommonTable(source, tables, visible) is not int position) return false;
        var definition = tables[position].Query;
        for (int index = 0; index < definition.OutputColumns.Count; index++)
            if (StringComparer.OrdinalIgnoreCase.Equals(definition.OutputColumns[index], reference.Name))
                return IsSumProjection(definition, index, tables, position);
        return false;
    }

    private static int? FindCommonTable(string name, IReadOnlyList<DatabaseCommonTable> tables, int visible)
    {
        for (int i = visible - 1; i >= 0; i--)
            if (StringComparer.OrdinalIgnoreCase.Equals(tables[i].Name, name)) return i;
        return null;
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
