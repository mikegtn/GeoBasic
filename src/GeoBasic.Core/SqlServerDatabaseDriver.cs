using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text;
using Microsoft.Data.SqlClient;

namespace GeoBasic.Core;

internal sealed class SqlServerDatabaseDriver : IDatabaseDriver
{
    public IDatabaseConnection Open(string source)
    {
        // GeoBasic owns the transaction and connection lifetime. Disable ambient
        // enlistment, connection pooling and implicit connection recovery.
        var options = new SqlConnectionStringBuilder(source)
        {
            Enlist = false,
            Pooling = false,
            ConnectRetryCount = 0,
            MultipleActiveResultSets = false
        };
        if (options.ConnectTimeout <= 0)
            options.ConnectTimeout = 15;
        if (options.CommandTimeout <= 0)
            options.CommandTimeout = 30;

        var connection = new SqlConnection(options.ConnectionString);
        try
        {
            connection.Open();
            var adapter = new SqlServerDatabaseConnection(connection, options.CommandTimeout);
            adapter.ResetSession();
            return adapter;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}

internal sealed class SqlServerDatabaseConnection : AdoDatabaseConnection
{
    private readonly int commandTimeout;

    internal SqlServerDatabaseConnection(SqlConnection connection, int commandTimeout)
        : base(connection, commandTimeout) => this.commandTimeout = commandTimeout;

    // A SQL Server transaction can be doomed (XACT_STATE() = -1) while the
    // provider still owns a transaction handle. Only a full rollback is then
    // legal. Do not advertise a committable transaction in that state.
    public override DatabaseTransactionState TransactionState
    {
        get
        {
            if (IsDisposed || Connection.State != ConnectionState.Open)
                return DatabaseTransactionState.Unknown;

            try
            {
                using var command = Connection.CreateCommand();
                command.CommandTimeout = commandTimeout;
                command.CommandText = "SELECT XACT_STATE(), @@TRANCOUNT";
                if (Transaction?.Connection is not null)
                    command.Transaction = Transaction;
                using var reader = command.ExecuteReader();
                if (!reader.Read())
                    return DatabaseTransactionState.Unknown;

                return (Convert.ToInt32(reader.GetValue(0)), Convert.ToInt32(reader.GetValue(1))) switch
                {
                    (0, 0) => DatabaseTransactionState.Inactive,
                    (1, 1) => DatabaseTransactionState.Active,
                    _ => DatabaseTransactionState.Unknown
                };
            }
            catch (Exception)
            {
                return DatabaseTransactionState.Unknown;
            }
        }
    }

    protected override bool ResolveColumnNames => true;

    protected override DatabaseSchemaProvider SchemaProvider => DatabaseSchemaProvider.SQLServer;

    protected override DatabaseSchemaStatement RenderResolvedSchemaOperation(DatabaseSchemaOperation operation)
    {
        if (operation is not DropColumnOperation drop)
            return base.RenderResolvedSchemaOperation(operation);

        // An inline DEFAULT is a separate, often system-named SQL Server
        // constraint. Drop it together with its column in one ALTER statement.
        using var command = CreateCommand("""
            SELECT d.name FROM sys.default_constraints AS d
            JOIN sys.columns AS c ON c.object_id = d.parent_object_id AND c.column_id = d.parent_column_id
            WHERE d.parent_object_id = OBJECT_ID(QUOTENAME(@p0), N'U') AND c.name = @p1
            """, [new DatabaseValue(drop.Table), new DatabaseValue(drop.Column)]);
        var defaults = ReadNames(command);
        return defaults.Count == 0 ? base.RenderResolvedSchemaOperation(operation) :
            new($"ALTER TABLE {QuoteIdentifier(drop.Table)} DROP CONSTRAINT {QuoteIdentifier(defaults.Single())}, COLUMN {QuoteIdentifier(drop.Column)}");
    }

    protected override string ResolveTable(string table) => ResolveName(table, Tables());

    protected override void EnsureRawState()
    {
        if (TransactionState == DatabaseTransactionState.Inactive)
        {
            ResetSession();
            return;
        }
        if (Transaction is null && Connection.State == ConnectionState.Open)
        {
            // An unexpected implicit transaction must not leak into the next
            // database operation, even when a raw command fails.
            try
            {
                using var command = Connection.CreateCommand();
                command.CommandTimeout = commandTimeout;
                command.CommandText = "IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;";
                command.ExecuteNonQuery();
            }
            finally
            {
                if (TransactionState != DatabaseTransactionState.Inactive)
                    Connection.Close();
            }
        }
        throw new InvalidOperationException("Raw SQL is only available outside a managed database transaction.");
    }

    internal void ResetSession()
    {
        using var command = Connection.CreateCommand();
        command.CommandTimeout = commandTimeout;
        // XACT_ABORT OFF allows recoverable statement errors to use savepoint
        // rollback. Disable inherited session row limits.
        command.CommandText = "SET IMPLICIT_TRANSACTIONS OFF; SET XACT_ABORT OFF; SET NOCOUNT OFF; SET ROWCOUNT 0; SET ANSI_WARNINGS ON;";
        command.ExecuteNonQuery();
    }

    public override void BeginTransaction()
    {
        if (TransactionState != DatabaseTransactionState.Inactive)
            throw new InvalidOperationException("A SQL Server transaction cannot begin in the current connection state.");
        ClearSqlTransaction();
        ResetSession();
        Transaction = Connection.BeginTransaction(IsolationLevel.ReadCommitted);
    }

    public override void CommitTransaction()
    {
        if (TransactionState != DatabaseTransactionState.Active)
            throw new InvalidOperationException("The SQL Server transaction is not committable.");
        try { RequireSqlTransaction().Commit(); }
        catch (SqlException error) when (error.Number == 1205 && TransactionState == DatabaseTransactionState.Inactive)
        {
            ClearSqlTransaction();
            throw new DatabaseCommitRolledBackException("SQL Server rolled back the deadlock victim during commit.", error);
        }
        ClearSqlTransaction();
    }

    public override void RollbackTransaction()
    {
        if (TransactionState == DatabaseTransactionState.Inactive)
        {
            ClearSqlTransaction();
            return;
        }

        // A doomed transaction can still be rolled back in full.
        RequireSqlTransaction().Rollback();
        ClearSqlTransaction();
    }

    public override void Savepoint(string name)
    {
        ValidateSavepointName(name);
        RequireSqlTransaction().Save(name);
    }

    public override void RollbackToSavepoint(string name)
    {
        ValidateSavepointName(name);
        RequireSqlTransaction().Rollback(name);
    }

    public override void ReleaseSavepoint(string name)
    {
        ValidateSavepointName(name);
        // SQL Server savepoints live until the encompassing transaction ends.
        // GeoBasic assigns a unique name to each nested or bulk savepoint.
        if (TransactionState != DatabaseTransactionState.Active)
            throw new InvalidOperationException("The SQL Server transaction ended before its savepoint was released.");
    }

    private SqlTransaction RequireSqlTransaction() => Transaction is SqlTransaction { Connection: not null } transaction
        ? transaction : throw new InvalidOperationException("No active SQL Server transaction.");

    private void ClearSqlTransaction()
    {
        var completed = Transaction;
        Transaction = null;
        try { completed?.Dispose(); }
        catch (InvalidOperationException) when (TransactionState == DatabaseTransactionState.Inactive) { }
        catch (SqlException) when (TransactionState == DatabaseTransactionState.Inactive) { }
    }

    private static void ValidateSavepointName(string name)
    {
        DatabaseQuery.ValidateIdentifier(name);
        if (name.Length > 32)
            throw new InvalidOperationException("SQL Server savepoint names cannot exceed 32 characters.");
    }

    protected override string QuoteIdentifier(string name)
    {
        DatabaseQuery.ValidateIdentifier(name);
        return "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";
    }

    protected override string SelectSql(DatabaseQuery query, string projection, List<DatabaseValue> parameters)
    {
        // COUNT_BIG wraps this statement as a derived table, where SQL Server
        // requires a name for every projected column.
        bool counting = projection == "1";
        string select = query.LimitCount == 0 ? "SELECT TOP (0) " : "SELECT ";
        string columns = counting ? "1 AS [geobasic_row]" : projection;
        var sql = new StringBuilder($"{select}{columns} FROM {DatabaseQuerySql.From(query, QuoteIdentifier)}");
        AppendPredicates(sql, query, parameters);

        if (query.LimitCount > 0 || query.Orders.Count > 0 && !counting)
        {
            sql.Append(" ORDER BY ");
            if (query.Orders.Count == 0)
                sql.Append("(SELECT NULL)");
            else
                sql.AppendJoin(", ", query.Orders.Select(order => DatabaseQuerySql.Column(query, order.Column, QuoteIdentifier) +
                    (order.Descending ? " DESC" : " ASC")));
        }
        if (query.LimitCount is long limit && limit > 0)
        {
            sql.Append(" OFFSET ").Append(Bind(parameters, new DatabaseValue(query.Offset))).Append(" ROWS");
            sql.Append(" FETCH NEXT ").Append(Bind(parameters, new DatabaseValue(limit))).Append(" ROWS ONLY");
        }
        return sql.ToString();
    }

    protected override string InsertSql(string table, IReadOnlyDictionary<string, DatabaseValue> values,
        List<DatabaseValue> parameters, IReadOnlyList<string>? returning = null)
    {
        ValidateColumns(values);
        string output = returning is null ? "" : " OUTPUT " + string.Join(", ", returning.Select(column =>
            $"INSERTED.{QuoteIdentifier(column)} AS {QuoteIdentifier(column)}"));
        string target = QuoteIdentifier(table);
        if (values.Count == 0)
            return $"INSERT INTO {target}{output} DEFAULT VALUES";
        return $"INSERT INTO {target} ({JoinIdentifiers(values.Keys)}){output} VALUES " +
            $"({string.Join(", ", values.Values.Select(value => Bind(parameters, value)))})";
    }

    protected override string CountSql(string inner) => $"SELECT COUNT_BIG(*) FROM ({inner}) AS [geobasic_count]";

    protected override string ExistsSql(string inner) => $"SELECT CASE WHEN EXISTS ({inner}) THEN 1 ELSE 0 END";

    // Use invariant text for Duration. SQL Server's native TIME accepts only
    // positive clock times below 24 hours; text columns preserve all durations.
    protected override void BindParameter(DbParameter parameter, DatabaseValue value)
    {
        if (value.Value is TimeSpan duration)
            parameter.Value = duration.ToString("c", CultureInfo.InvariantCulture);
        else
            base.BindParameter(parameter, value);
    }

    protected override long ExecuteNonQuery(DbCommand command)
    {
        // ExecuteNonQuery counts trigger statements as well as the DML command.
        // Read ROWCOUNT_BIG immediately after our generated table mutation.
        string sql = command.CommandText;
        if (!sql.StartsWith("INSERT INTO [", StringComparison.Ordinal) &&
            !sql.StartsWith("UPDATE [", StringComparison.Ordinal) &&
            !sql.StartsWith("DELETE FROM [", StringComparison.Ordinal))
            return base.ExecuteNonQuery(command);

        command.CommandText += "\n; SELECT ROWCOUNT_BIG() AS [geobasic_affected]";
        using var reader = command.ExecuteReader();
        long? affected = null;
        do
        {
            if (reader.FieldCount == 1 && reader.GetName(0) == "geobasic_affected" && reader.Read())
                affected = reader.GetInt64(0);
        } while (reader.NextResult());
        return affected ?? throw new InvalidOperationException("SQL Server did not return the affected row count.");
    }

    public override IReadOnlyList<string> Tables()
    {
        using var command = CreateCommand("""
            SELECT t.name FROM sys.tables AS t
            WHERE t.is_ms_shipped = 0 AND t.object_id = OBJECT_ID(QUOTENAME(t.name), N'U')
            ORDER BY t.name
            """);
        return ReadNames(command);
    }

    public override IReadOnlyList<string> Columns(string table)
    {
        table = ResolveTable(table);
        using var command = CreateCommand("""
            SELECT c.name FROM sys.columns AS c
            WHERE c.object_id = OBJECT_ID(QUOTENAME(@p0)) AND c.is_hidden = 0
            ORDER BY c.column_id
            """, [new DatabaseValue(table)]);
        return ReadNames(command);
    }
}
