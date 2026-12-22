namespace GeoBasic.Core;

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        private const string MigrationHistoryTable = "__geobasic_migrations";
        private sealed record MigrationHistory(long Version, string Name, string Fingerprint, string Status, long Completed, long Total);

        private void ApplyDatabaseSchema(BasicDatabase database, DatabaseSchemaOperation operation, SourceSpan span)
        {
            RejectTransactionEffect("database schema changes", span);
            var schema = RequireSchema(database, span);
            ValidateUserSchemaOperation(schema, operation);
            RunSchema(database, schema, span, () =>
            {
                schema.ApplySchema(operation);
                ConfirmSchemaTransaction(database.Connection, schema);
                return true;
            });
        }

        private long DatabaseSchemaVersion(BasicDatabase database, SourceSpan span)
        {
            RejectTransactionEffect("Database.SchemaVersion", span);
            var schema = RequireSchema(database, span);
            return RunSchema(database, schema, span, () =>
            {
                var history = ReadMigrationHistory(database.Connection);
                CheckMigrationHistory(history);
                return history.Count == 0 ? 0L : history[^1].Version;
            });
        }

        private bool MigrateDatabase(BasicDatabase database, DatabaseMigration migration, SourceSpan span)
        {
            RejectTransactionEffect("Database.Migrate", span);
            var schema = RequireSchema(database, span);
            if (migration.Operations.Count == 0)
                throw new BasicException(span, "A migration requires at least one schema operation.");
            foreach (var operation in migration.Operations)
                ValidateUserSchemaOperation(schema, operation);
            string fingerprint = migration.Fingerprint();

            return RunSchema(database, schema, span, () =>
            {
                var connection = database.Connection;
                var history = ReadMigrationHistory(connection);
                CheckMigrationHistory(history);
                var existing = history.FirstOrDefault(row => row.Version == migration.Version);
                if (existing is not null)
                {
                    if (existing.Fingerprint != fingerprint || existing.Name != migration.Name)
                        throw new BasicException(span, $"Migration {migration.Version} already exists with a different definition.");
                    return false;
                }
                if (history.Count > 0 && migration.Version <= history[^1].Version)
                    throw new BasicException(span, "New migrations must have a version greater than the latest applied version.");

                if (!HasMigrationHistory(connection))
                {
                    schema.ApplySchema(new CreateTableOperation(MigrationTable()));
                    ConfirmSchemaTransaction(connection, schema);
                }

                var values = new Dictionary<string, DatabaseValue>
                {
                    ["version"] = new(migration.Version), ["name"] = new(migration.Name),
                    ["fingerprint"] = new(fingerprint), ["status"] = new("pending"),
                    ["completed"] = new(0L), ["total"] = new((long)migration.Operations.Count)
                };
                if (connection.Insert(MigrationHistoryTable, values) != 1)
                    throw new InvalidOperationException("Could not record the migration in database history.");
                var query = new DatabaseQuery(MigrationHistoryTable).Where("version", "=", new DatabaseValue(migration.Version));
                long completed = 0;
                try
                {
                    foreach (var operation in migration.Operations)
                    {
                        CheckAsyncCancellation();
                        schema.ApplySchema(operation);
                        ConfirmSchemaTransaction(connection, schema);
                        completed++;
                        UpdateMigrationHistory(connection, query, completed, "pending");
                    }
                    CheckAsyncCancellation();
                    UpdateMigrationHistory(connection, query, completed, "applied");
                    ConfirmSchemaTransaction(connection, schema);
                }
                catch (Exception error) when (!schema.SupportsTransactionalDdl && error is not OperationCanceledException)
                {
                    throw new BasicException(span, $"Migration {migration.Version} is incomplete after {completed} confirmed schema steps. " +
                        $"Inspect {MigrationHistoryTable} and the database schema before repairing it. {error.Message}");
                }
                return true;
            });
        }

        private static IDatabaseSchemaConnection RequireSchema(BasicDatabase database, SourceSpan span) =>
            database.Connection as IDatabaseSchemaConnection ??
            throw new BasicException(span, "The selected database driver does not support portable schema operations.");

        private static DatabaseTable MigrationTable() => new DatabaseTable(MigrationHistoryTable)
            .Column(new DatabaseColumn("version", "Integer"))
            .Column(new DatabaseColumn("name", "String", length: 255))
            .Column(new DatabaseColumn("fingerprint", "String", length: 64))
            .Column(new DatabaseColumn("status", "String", length: 16))
            .Column(new DatabaseColumn("completed", "Integer"))
            .Column(new DatabaseColumn("total", "Integer"))
            .PrimaryKey(["version"]);

        private static bool HasMigrationHistory(IDatabaseConnection connection) =>
            ((IDatabaseSchemaConnection)connection).TableExists(MigrationHistoryTable);

        private static IReadOnlyList<MigrationHistory> ReadMigrationHistory(IDatabaseConnection connection)
        {
            if (!HasMigrationHistory(connection)) return [];
            return connection.Select(new DatabaseQuery(MigrationHistoryTable).OrderBy("version"))
                .Select(row => new MigrationHistory(
                    ReadHistoryField<long>(row, "version"), ReadHistoryField<string>(row, "name"),
                    ReadHistoryField<string>(row, "fingerprint"), ReadHistoryField<string>(row, "status"),
                    ReadHistoryField<long>(row, "completed"), ReadHistoryField<long>(row, "total")))
                .ToArray();
        }

        private static T ReadHistoryField<T>(DatabaseRow row, string name)
        {
            for (int i = 0; i < row.Columns.Count; i++)
                if (row.Columns[i].Equals(name, StringComparison.OrdinalIgnoreCase) && row.Values[i].Value is T value)
                    return value;
            throw new InvalidOperationException($"Migration history column '{name}' is missing or invalid.");
        }

        private static void CheckMigrationHistory(IReadOnlyList<MigrationHistory> history)
        {
            long previous = 0;
            foreach (var row in history)
            {
                if (row.Version <= previous || row.Total <= 0 || row.Completed < 0 || row.Completed > row.Total)
                    throw new InvalidOperationException("Database migration history is invalid.");
                if (row.Status != "applied" || row.Completed != row.Total)
                    throw new InvalidOperationException($"Migration {row.Version} is incomplete ({row.Completed} of {row.Total} confirmed steps). Inspect {MigrationHistoryTable} and the database schema before repairing it.");
                previous = row.Version;
            }
        }

        private static void UpdateMigrationHistory(IDatabaseConnection connection, DatabaseQuery query, long completed, string status)
        {
            var values = new Dictionary<string, DatabaseValue> { ["completed"] = new(completed), ["status"] = new(status) };
            if (connection.Update(query, values) != 1)
                throw new InvalidOperationException("Could not update database migration history.");
        }

        private static void ValidateUserSchemaOperation(IDatabaseSchemaConnection schema, DatabaseSchemaOperation operation)
        {
            IEnumerable<string> tables = operation switch
            {
                CreateTableOperation create => create.Table.ForeignKeys.Select(key => key.Table).Prepend(create.Table.Name),
                AddColumnOperation add => [add.Table],
                CreateIndexOperation index => [index.Table, index.Name],
                DropTableOperation drop => [drop.Table],
                DropColumnOperation drop => [drop.Table],
                RenameTableOperation rename => [rename.Table, rename.NewName],
                RenameColumnOperation rename => [rename.Table],
                _ => throw new InvalidOperationException("Unsupported database schema operation.")
            };
            if (tables.Any(table => table.Equals(MigrationHistoryTable, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("The migration history table is reserved for GeoBasic.");
            schema.ValidateSchema(operation);
        }

        private static void ConfirmSchemaTransaction(IDatabaseConnection connection, IDatabaseSchemaConnection schema)
        {
            if (schema.SupportsTransactionalDdl && ReadDatabaseState(connection) != DatabaseTransactionState.Active)
                throw new SchemaTransactionLostException();
        }

        private sealed class SchemaTransactionLostException() : Exception("The native transaction ended unexpectedly during schema execution.");

        private T RunSchema<T>(BasicDatabase database, IDatabaseSchemaConnection schema, SourceSpan span, Func<T> action)
        {
            CheckAsyncCancellation();
            var connection = database.Connection;
            if (ReadDatabaseState(connection) != DatabaseTransactionState.Inactive)
                throw new BasicException(span, "Schema operations require an inactive database transaction.");
            bool lockAttempted = false, locked = false, transactionAttempted = false;
            bool commitAttempted = false, committed = false, invalidated = false;
            Exception? failure = null;
            try
            {
                lockAttempted = true;
                schema.AcquireMigrationLock();
                locked = true;
                CheckAsyncCancellation();
                if (schema.SupportsTransactionalDdl)
                {
                    transactionAttempted = true;
                    connection.BeginTransaction();
                    ConfirmSchemaTransaction(connection, schema);
                }
                T result = action();
                if (transactionAttempted)
                {
                    CheckAsyncCancellation();
                    ConfirmSchemaTransaction(connection, schema);
                    commitAttempted = true;
                    connection.CommitTransaction();
                    if (ReadDatabaseState(connection) != DatabaseTransactionState.Inactive)
                        throw new InvalidOperationException("The database did not confirm schema commit.");
                    committed = true;
                }
                return result;
            }
            catch (Exception error)
            {
                failure = error;
                if (transactionAttempted && !committed)
                {
                    var state = ReadDatabaseState(connection);
                    bool uncertain = error is SchemaTransactionLostException ||
                        commitAttempted && state != DatabaseTransactionState.Active &&
                        !(error is DatabaseCommitRolledBackException && state == DatabaseTransactionState.Inactive);
                    try
                    {
                        if (uncertain)
                            throw new InvalidOperationException("The database did not confirm the schema transaction outcome.");
                        connection.RollbackTransaction();
                        if (ReadDatabaseState(connection) != DatabaseTransactionState.Inactive)
                            throw new InvalidOperationException("The database did not confirm schema rollback.");
                    }
                    catch (Exception rollbackError)
                    {
                        invalidated = true;
                        InvalidateDatabase(database);
                        failure = new BasicException(span, $"Schema transaction outcome unknown; the connection has been invalidated. {rollbackError.Message} Original error: {error.Message}");
                    }
                }
                if ((lockAttempted && !locked || !database.IsOpen) && !invalidated)
                {
                    invalidated = true;
                    InvalidateDatabase(database);
                }
                if (!ReferenceEquals(failure, error)) throw failure;
                throw;
            }
            finally
            {
                if (locked && !invalidated)
                {
                    try { schema.ReleaseMigrationLock(); }
                    catch (Exception releaseError)
                    {
                        InvalidateDatabase(database);
                        string original = failure is null ? "Schema operation completed." : $"Original error: {failure.Message}";
                        throw new BasicException(span, $"Database migration lock release failed; the connection has been invalidated. {releaseError.Message} {original}");
                    }
                }
            }
        }
    }
}
