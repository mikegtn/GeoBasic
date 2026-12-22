using System.Data;
using System.Data.Common;
using Npgsql;
using NpgsqlTypes;

namespace GeoBasic.Core;

internal sealed class PostgreSqlDatabaseDriver : IDatabaseDriver
{
    public IDatabaseConnection Open(string source)
    {
        var options = new NpgsqlConnectionStringBuilder(source)
        {
            Enlist = false,
            Pooling = false,
            Timezone = "UTC"
        };
        if (options.Timeout <= 0)
            options.Timeout = 15;
        if (options.CommandTimeout <= 0)
            options.CommandTimeout = 30;

        var connection = new NpgsqlConnection(options.ConnectionString);
        try
        {
            connection.Open();
            return new PostgreSqlDatabaseConnection(connection, options.CommandTimeout);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}

internal sealed class PostgreSqlDatabaseConnection(NpgsqlConnection connection, int commandTimeout)
    : AdoDatabaseConnection(connection, commandTimeout)
{
    private const string VisibleRelations = """
        FROM pg_catalog.pg_class AS c
        JOIN pg_catalog.pg_namespace AS n ON n.oid = c.relnamespace
        WHERE pg_catalog.pg_table_is_visible(c.oid)
          AND (n.nspname NOT IN ('pg_catalog', 'information_schema') OR n.oid = pg_catalog.pg_my_temp_schema())
        """;

    private long operationSavepoint;
    private bool poisoned;

    protected override DatabaseSchemaProvider SchemaProvider => DatabaseSchemaProvider.PostgreSQL;

    public override bool TableExists(string table)
    {
        DatabaseSchemaNames.Validate(table);
        if (!table.Equals("__geobasic_migrations", StringComparison.OrdinalIgnoreCase))
            return base.TableExists(table);
        using var command = CreateCommand("SELECT c.relname, c.relkind::text, c.relpersistence::text " + VisibleRelations +
            " AND lower(c.relname) = lower(@p0)", [new DatabaseValue(table)]);
        return ExecuteCommand(command, current =>
        {
            using var reader = current.ExecuteReader();
            var matches = new List<(string Name, string Kind, string Persistence)>();
            while (reader.Read())
                matches.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
            if (matches.Count == 0)
                return false;
            // A temporary or foreign relation can shadow the durable table in
            // search_path. Journal state must only live in the permanent table.
            if (matches.Count != 1 || matches[0].Kind != "r" || matches[0].Persistence != "p")
                throw new InvalidOperationException("The migration journal must be a visible permanent PostgreSQL table.");
            return true;
        });
    }

    protected override bool ResolveColumnNames => true;

    protected override string QuoteIdentifier(string name)
    {
        DatabaseQuery.ValidateIdentifier(name);
        return "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    // Resolve PostgreSQL's folded names and quoted, mixed-case names in the
    // connection's search path using GeoBasic's case-insensitive matching.
    protected override string ResolveTable(string table)
    {
        DatabaseQuery.ValidateIdentifier(table);
        using var command = CreateCommand("SELECT c.relname " + VisibleRelations +
            " AND c.relkind IN ('r', 'p', 'v', 'm', 'f')");
        var names = ReadNames(command);
        if (names.Contains(table, StringComparer.Ordinal))
            return table;
        var matches = names.Where(name => name.Equals(table, StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches.Length switch
        {
            0 => table,
            1 => matches[0],
            _ => throw new InvalidOperationException($"Database table name '{table}' is ambiguous.")
        };
    }

    public override IReadOnlyList<string> Tables()
    {
        using var command = CreateCommand("SELECT c.relname " + VisibleRelations +
            " AND c.relkind IN ('r', 'p', 'f') ORDER BY c.relname");
        return ReadNames(command);
    }

    public override IReadOnlyList<string> Columns(string table)
    {
        table = ResolveTable(table);
        using var command = CreateCommand("""
            SELECT a.attname
            FROM pg_catalog.pg_attribute AS a
            JOIN pg_catalog.pg_class AS c ON c.oid = a.attrelid
            WHERE pg_catalog.pg_table_is_visible(c.oid) AND c.relname = @p0
                AND c.relkind IN ('r', 'p', 'v', 'm', 'f')
                AND a.attnum > 0 AND NOT a.attisdropped
            ORDER BY a.attnum
            """, [new DatabaseValue(table)]);
        return ReadNames(command);
    }

    protected override void BindParameter(DbParameter parameter, DatabaseValue value)
    {
        var pgParameter = (NpgsqlParameter)parameter;
        object? scalar = value.Value;
        pgParameter.NpgsqlDbType = scalar switch
        {
            null => NpgsqlDbType.Unknown,
            long => NpgsqlDbType.Bigint,
            double => NpgsqlDbType.Double,
            bool => NpgsqlDbType.Boolean,
            string => NpgsqlDbType.Text,
            DateTimeOffset => NpgsqlDbType.TimestampTz,
            TimeSpan => NpgsqlDbType.Interval,
            byte[] => NpgsqlDbType.Bytea,
            _ => throw new InvalidOperationException("Unsupported PostgreSQL parameter type.")
        };
        pgParameter.Value = scalar ?? DBNull.Value;
    }

    public override DatabaseTransactionState TransactionState =>
        IsDisposed || Connection.State != ConnectionState.Open || poisoned ? DatabaseTransactionState.Unknown :
            Transaction?.Connection is null ? DatabaseTransactionState.Inactive : DatabaseTransactionState.Active;

    public override void BeginTransaction()
    {
        base.BeginTransaction();
        // Npgsql delays BEGIN until the first command. Establish the native
        // transaction before GeoBasic accepts the participant as active.
        ExecuteControl("SELECT 1");
    }

    public override void CommitTransaction()
    {
        RequireActive();
        // PostgreSQL acknowledges COMMIT on an already-failed transaction
        // as ROLLBACK. Check the native transaction can still execute first.
        ExecuteControl("SELECT 1");
        try
        {
            base.CommitTransaction();
        }
        catch (PostgresException error) when (Connection.State == ConnectionState.Open &&
            (error.SqlState.StartsWith("23", StringComparison.Ordinal) || error.SqlState is "40000" or "40001" or "40002" or "40P01"))
        {
            // A server-reported failure (e.g. a deferred foreign-key check)
            // confirms rollback. Npgsql may retain a completed transaction
            // object after COMMIT raises, so dispose the provider handle.
            try { ClearTransaction(); }
            catch { poisoned = true; throw; }
            throw new DatabaseCommitRolledBackException("PostgreSQL rolled back the transaction during commit.", error);
        }
        catch
        {
            // A transport error or an unclassified server error may have
            // arrived after COMMIT reached the server. Quarantine the outcome.
            poisoned = true;
            throw;
        }
    }

    public override void RollbackTransaction()
    {
        if (Connection.State != ConnectionState.Open)
            throw new InvalidOperationException("The PostgreSQL connection cannot confirm rollback.");
        if (Transaction is { } transaction)
        {
            if (transaction.Connection is not null)
                transaction.Rollback();
            Transaction = null;
            transaction.Dispose();
        }
        poisoned = false;
    }

    public override void Savepoint(string name) => ExecuteSavepoint("SAVEPOINT", name);
    public override void RollbackToSavepoint(string name) => ExecuteSavepoint("ROLLBACK TO SAVEPOINT", name);
    public override void ReleaseSavepoint(string name) => ExecuteSavepoint("RELEASE SAVEPOINT", name);

    private void ExecuteSavepoint(string operation, string name)
    {
        RequireActive();
        ExecuteControl(operation + " " + QuoteIdentifier(name));
    }

    private void RequireActive()
    {
        if (TransactionState != DatabaseTransactionState.Active)
            throw new InvalidOperationException("No active PostgreSQL transaction.");
    }

    private void ExecuteControl(string sql)
    {
        // Transaction control avoids the individual statement wrapper.
        using var command = CreateCommand(sql);
        command.ExecuteNonQuery();
    }

    protected override T ExecuteCommand<T>(DbCommand command, Func<DbCommand, T> execute)
    {
        if (Transaction is null)
            return base.ExecuteCommand(command, execute);

        RequireActive();
        string name = QuoteIdentifier($"geobasic_pg_command_{++operationSavepoint}");
        try
        {
            ExecuteControl("SAVEPOINT " + name);
        }
        catch
        {
            poisoned = true;
            throw;
        }

        // PostgreSQL requires ROLLBACK TO after a statement error before the
        // transaction is usable. A caught GeoBasic exception may continue
        // the enclosing Transaction, so isolate each command in a savepoint.
        T result;
        try
        {
            result = base.ExecuteCommand(command, execute);
        }
        catch
        {
            try
            {
                ExecuteControl("ROLLBACK TO SAVEPOINT " + name);
                ExecuteControl("RELEASE SAVEPOINT " + name);
            }
            catch
            {
                poisoned = true;
            }
            throw;
        }

        try
        {
            ExecuteControl("RELEASE SAVEPOINT " + name);
            return result;
        }
        catch
        {
            poisoned = true;
            throw;
        }
    }

    protected override void EnsureRawState()
    {
        base.EnsureRawState();
        try
        {
            // Raw SQL can begin a native transaction without creating a
            // managed NpgsqlTransaction object. Npgsql rejects a nested
            // BeginTransaction, allowing us to detect this condition.
            using var probe = Connection.BeginTransaction();
            probe.Rollback();
        }
        catch (Exception error)
        {
            poisoned = true;
            Connection.Close();
            throw new InvalidOperationException("Raw SQL left the PostgreSQL connection in an unexpected transaction state.", error);
        }
    }
}
