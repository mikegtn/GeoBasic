using System.Data;
using System.Data.Common;
using System.Globalization;
using MySqlConnector;

namespace GeoBasic.Core;

internal sealed class MySqlDatabaseDriver : IDatabaseDriver
{
    public IDatabaseConnection Open(string source)
    {
        var options = new MySqlConnectionStringBuilder(source)
        {
            Pooling = false,
            AutoEnlist = false,
            IgnoreCommandTransaction = false,
            UseAffectedRows = false,
            TreatTinyAsBoolean = false,
            DateTimeKind = MySqlDateTimeKind.Utc,
            AllowZeroDateTime = false,
            ConvertZeroDateTime = false,
            AllowLoadLocalInfile = false,
            AllowUserVariables = false
        };
        if (options.ConnectionTimeout == 0)
            options.ConnectionTimeout = 15;
        if (options.DefaultCommandTimeout == 0 || options.DefaultCommandTimeout > int.MaxValue)
            options.DefaultCommandTimeout = 30;
        var connection = new MySqlConnection(options.ConnectionString);
        try
        {
            connection.Open();
            var database = new MySqlDatabaseConnection(connection, (int)options.DefaultCommandTimeout,
                options.NoBackslashEscapes);
            database.Initialize();
            return database;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}

internal sealed class MySqlDatabaseConnection : AdoDatabaseConnection
{
    private const int MissingSavepoint = 1305;
    private readonly MySqlConnection connection;
    private readonly int commandTimeout;
    private readonly bool noBackslashEscapes;
    private readonly string marker = "geobasic_state_" + Guid.NewGuid().ToString("N");
    private bool markerEstablished;
    private bool nativeTransactionEnded;

    internal MySqlDatabaseConnection(MySqlConnection connection, int commandTimeout, bool noBackslashEscapes)
        : base(connection, commandTimeout)
    {
        this.connection = connection;
        this.commandTimeout = commandTimeout;
        this.noBackslashEscapes = noBackslashEscapes;
    }

    public override bool SupportsReturning => false;
    protected override string DefaultValuesSql => "() VALUES ()";
    protected override DatabaseSchemaProvider SchemaProvider => DatabaseSchemaProvider.MySQL;

    protected override string QuoteIdentifier(string name)
    {
        DatabaseQuery.ValidateIdentifier(name);
        return "`" + name.Replace("`", "``", StringComparison.Ordinal) + "`";
    }

    internal void Initialize()
    {
        using var command = ControlCommand("SET SESSION autocommit = 1, SESSION foreign_key_checks = 1, SESSION unique_checks = 1, SESSION time_zone = '+00:00'");
        command.ExecuteNonQuery();
        EnsureRawState();
    }

    protected override void BindParameter(DbParameter parameter, DatabaseValue value)
    {
        // MySQL DATETIME has no timezone component. GeoBasic dates are UTC.
        if (value.Kind == "DateTime")
            parameter.Value = ((DateTimeOffset)value.Value!).UtcDateTime;
        else
            base.BindParameter(parameter, value);
    }

    // The metadata schema is limited to the selected database. MySQL table
    // names are case-sensitive on servers using lower_case_table_names=0.
    private const string MatchingTable = """
        CAST(TABLE_SCHEMA AS BINARY) = CAST(DATABASE() AS BINARY)
        AND (CASE WHEN @@lower_case_table_names = 0
             THEN CAST(TABLE_NAME AS BINARY) = CAST(@p0 AS BINARY)
             ELSE LOWER(TABLE_NAME) = LOWER(@p0) END)
        """;

    public override IReadOnlyList<string> Tables()
    {
        using var command = CreateCommand("""
            SELECT TABLE_NAME FROM information_schema.TABLES
            WHERE CAST(TABLE_SCHEMA AS BINARY) = CAST(DATABASE() AS BINARY)
            AND TABLE_TYPE = 'BASE TABLE' ORDER BY TABLE_NAME
            """);
        return ReadNames(command);
    }

    public override bool TableExists(string table)
    {
        DatabaseSchemaNames.Validate(table);
        using var metadata = CreateCommand($"SELECT ENGINE FROM information_schema.TABLES WHERE {MatchingTable} AND TABLE_TYPE = 'BASE TABLE'",
            [new DatabaseValue(table)]);
        var engines = ReadNames(metadata);
        if (!table.Equals("__geobasic_migrations", StringComparison.OrdinalIgnoreCase))
            return engines.Count > 0;
        // SHOW CREATE reads the actual table selected by the session, while
        // information_schema only reports persistent tables. Check both so
        // a temporary shadow cannot hide or impersonate the journal.
        try
        {
            using var definition = CreateCommand($"SHOW CREATE TABLE {QuoteIdentifier(table)}");
            bool ordinaryTable = ExecuteCommand(definition, command =>
            {
                using var reader = command.ExecuteReader();
                return reader.Read() && reader.GetString(1).StartsWith("CREATE TABLE ", StringComparison.OrdinalIgnoreCase);
            });
            if (!ordinaryTable || engines.Count != 1 || !string.Equals(engines[0], "InnoDB", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The migration journal must be a permanent MySQL InnoDB table.");
            return true;
        }
        catch (MySqlException error) when (error.Number == 1146 && engines.Count == 0)
        {
            return false;
        }
    }

    public override IReadOnlyList<string> Columns(string table)
    {
        DatabaseQuery.ValidateIdentifier(table);
        using var command = CreateCommand($"""
            SELECT COLUMN_NAME FROM information_schema.COLUMNS
            WHERE {MatchingTable} ORDER BY ORDINAL_POSITION
            """, [new DatabaseValue(table)]);
        return ReadNames(command);
    }

    protected override void VerifyPortableTable(string table)
    {
        if (Transaction is null)
            return;

        // Opening the table acquires a metadata lock for the lifetime of the
        // managed transaction, preventing an engine-changing ALTER or DROP
        // between the capability check and the operation.
        using (var lockCommand = CreateCommand($"SELECT 1 FROM {QuoteIdentifier(table)} LIMIT 0"))
            ExecuteCommand(lockCommand, command => command.ExecuteScalar());

        VerifyInnoDbTable(table);
    }

    // Detect unsupported tables at binding time as well as when an edit
    // starts its transaction. The latter also protects against engine changes
    // between binding and editing by holding a transaction metadata lock.
    protected override void VerifyEditableTable(string table)
    {
        if (Transaction is null) VerifyInnoDbTable(table);
        else VerifyPortableTable(table);
    }

    private void VerifyInnoDbTable(string table)
    {
        // Temporary tables can shadow an ordinary table while remaining absent
        // from information_schema. Inspect the actual table definition first.
        using (var definition = CreateCommand($"SHOW CREATE TABLE {QuoteIdentifier(table)}"))
        {
            bool ordinaryTable = ExecuteCommand(definition, command =>
            {
                using var reader = command.ExecuteReader();
                return reader.Read() && reader.GetString(1).StartsWith("CREATE TABLE ", StringComparison.OrdinalIgnoreCase);
            });
            if (!ordinaryTable)
                throw new InvalidOperationException("MySQL managed transactions require ordinary InnoDB tables.");
        }
        using var engine = CreateCommand($"""
            SELECT ENGINE FROM information_schema.TABLES
            WHERE {MatchingTable} AND TABLE_TYPE = 'BASE TABLE'
            """, [new DatabaseValue(table)]);
        var names = ReadNames(engine);
        if (names.Count != 1 || !string.Equals(names[0], "InnoDB", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("MySQL managed transactions require InnoDB tables.");
    }

    // MySQL does not expose a reliable session variable for active transaction
    // state. The driver maintains a private final savepoint. Releasing it is a
    // non-mutating probe, and InnoDB removes it on an automatic rollback.
    public override DatabaseTransactionState TransactionState
    {
        get
        {
            if (IsDisposed || Connection.State != ConnectionState.Open)
                return DatabaseTransactionState.Unknown;
            if (Transaction is null || nativeTransactionEnded)
                return DatabaseTransactionState.Inactive;
            if (!markerEstablished)
                return DatabaseTransactionState.Unknown;
            var transaction = (MySqlTransaction)Transaction;
            try
            {
                transaction.Release(marker);
            }
            catch (MySqlException error) when (error.Number == MissingSavepoint)
            {
                markerEstablished = false;
                nativeTransactionEnded = true;
                return DatabaseTransactionState.Inactive;
            }
            catch
            {
                return DatabaseTransactionState.Unknown;
            }
            try
            {
                EstablishMarker(transaction);
                return DatabaseTransactionState.Active;
            }
            catch
            {
                return DatabaseTransactionState.Unknown;
            }
        }
    }

    public override void BeginTransaction()
    {
        if (TransactionState != DatabaseTransactionState.Inactive || Transaction is not null)
            throw new InvalidOperationException("A MySQL transaction cannot begin in the current connection state.");
        EnsureRawState();
        try
        {
            var transaction = connection.BeginTransaction();
            Transaction = transaction;
            nativeTransactionEnded = false;
            EstablishMarker(transaction);
        }
        catch when (Transaction is null)
        {
            // A failure before the provider returns its transaction handle
            // could still have started a native transaction. Do not reuse it.
            connection.Close();
            throw;
        }
    }

    public override void CommitTransaction()
    {
        var transaction = RequireActive();
        transaction.Commit();
        ClearTransaction(transaction);
    }

    public override void RollbackTransaction()
    {
        // ROLLBACK is safe after a server-initiated rollback and also clears
        // the provider's handle, which may still describe an active transaction.
        if (Transaction is MySqlTransaction transaction)
        {
            transaction.Rollback();
            ClearTransaction(transaction);
        }
        else if (Connection.State != ConnectionState.Open)
        {
            throw new InvalidOperationException("The MySQL connection is unavailable for rollback.");
        }
    }

    public override void Savepoint(string name)
    {
        DatabaseQuery.ValidateIdentifier(name);
        var transaction = RequireActive();
        transaction.Save(name);
        EstablishMarker(transaction);
    }

    public override void RollbackToSavepoint(string name)
    {
        DatabaseQuery.ValidateIdentifier(name);
        var transaction = RequireActive();
        transaction.Rollback(name);
        EstablishMarker(transaction);
    }

    public override void ReleaseSavepoint(string name)
    {
        DatabaseQuery.ValidateIdentifier(name);
        var transaction = RequireActive();
        transaction.Release(name);
        EstablishMarker(transaction);
    }

    private MySqlTransaction RequireActive() =>
        TransactionState == DatabaseTransactionState.Active && Transaction is MySqlTransaction transaction
            ? transaction
            : throw new InvalidOperationException("No active MySQL transaction.");

    private void EstablishMarker(MySqlTransaction transaction)
    {
        markerEstablished = false;
        transaction.Save(marker);
        markerEstablished = true;
    }

    private void ClearTransaction(MySqlTransaction transaction)
    {
        Transaction = null;
        markerEstablished = false;
        nativeTransactionEnded = false;
        transaction.Dispose();
    }

    private MySqlCommand ControlCommand(string sql)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = commandTimeout;
        command.Transaction = Transaction as MySqlTransaction;
        return command;
    }

    protected override void EnsureRawState()
    {
        if (Transaction is not null)
            throw new InvalidOperationException("Raw SQL is unavailable during a managed MySQL transaction.");
        try
        {
            VerifyUnmanagedSession();
        }
        catch
        {
            // A rejected raw operation may have altered the connection. Close
            // it so neither writes nor another managed transaction can proceed.
            connection.Close();
            throw;
        }
    }

    private void VerifyUnmanagedSession()
    {
        using (var status = ControlCommand("SELECT @@session.autocommit, @@session.foreign_key_checks, @@session.unique_checks, @@session.sql_mode, @@session.time_zone"))
        using (var reader = status.ExecuteReader())
        {
            if (!reader.Read() || Enumerable.Range(0, 3).Any(i => Convert.ToInt64(reader.GetValue(i), CultureInfo.InvariantCulture) != 1) ||
                reader.GetString(3).Split(',').Contains("NO_BACKSLASH_ESCAPES", StringComparer.OrdinalIgnoreCase) != noBackslashEscapes ||
                reader.GetString(4) != "+00:00")
                throw new InvalidOperationException("MySQL connection settings must preserve autocommit, integrity checks, parameter escaping and UTC.");
        }

        // Outside a transaction, MySQL accepts SAVEPOINT without creating one.
        // A successful RELEASE therefore proves the connection is in an
        // untracked transaction. Roll it back before rejecting the raw call.
        string identifier = QuoteIdentifier(marker);
        using (var save = ControlCommand($"SAVEPOINT {identifier}"))
            save.ExecuteNonQuery();
        try
        {
            using var release = ControlCommand($"RELEASE SAVEPOINT {identifier}");
            release.ExecuteNonQuery();
        }
        catch (MySqlException error) when (error.Number == MissingSavepoint)
        {
            return;
        }
        using (var rollback = ControlCommand("ROLLBACK"))
            rollback.ExecuteNonQuery();
        throw new InvalidOperationException("Raw SQL cannot start a MySQL transaction.");
    }
}
