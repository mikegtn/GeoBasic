namespace GeoBasic.Core;

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        private bool CommitDatabaseUiEdit(BasicDatabase database, IDatabaseConnection expectedConnection,
            DatabaseUiEdit edit, DatabaseValue? overrideValue, SourceSpan span)
        {
            CheckAsyncCancellation();
            // Conversion and portable column validation cannot change database
            // state. Fail before enlisting the connection or acquiring locks.
            var proposed = edit.Binding.ProposedValue(edit, overrideValue, span);
            if (Monitor.IsEntered(database.Gate) || !Monitor.TryEnter(database.Gate))
                throw new BasicException(span, "The database connection is busy with another operation.");
            try
            {
                var connection = database.Connection;
                if (!ReferenceEquals(connection, expectedConnection))
                    throw new BasicException(span, "The editable query's database connection has changed. Bind the query again.");
                if (connection is not IDatabaseUiEditConnection editor ||
                    !connection.SupportsTransactions || !connection.SupportsSavepoints)
                    throw new BasicException(span, "The selected database driver does not support safe UI edits.");
                if (InTransaction)
                    EnlistDatabase(database, span);
                else if (ReadDatabaseState(connection) != DatabaseTransactionState.Inactive)
                    throw new BasicException(span, "An editable query requires a database without an unmanaged transaction.");

                return ApplyUiDatabaseEdit(database, connection, editor, edit, proposed, span);
            }
            catch (Exception error) when (error is not BasicException && error is not OperationCanceledException)
            {
                throw new BasicException(span, $"Database cell edit: {error.Message}");
            }
            finally { Monitor.Exit(database.Gate); }
        }

        private bool ApplyUiDatabaseEdit(BasicDatabase database, IDatabaseConnection connection,
            IDatabaseUiEditConnection editor, DatabaseUiEdit edit, DatabaseValue proposed, SourceSpan span)
        {
            bool nested = InTransaction;
            // The operation savepoint prevents a caught edit error from
            // leaking a partial write into an otherwise successful Transaction.
            string savepoint = "geobasic_edit_" + Guid.NewGuid().ToString("N")[..16];
            bool started = false;
            bool completing = false;
            try
            {
                if (nested) connection.Savepoint(savepoint);
                else connection.BeginTransaction();
                started = true;
                if (ReadDatabaseState(connection) != DatabaseTransactionState.Active)
                    throw new InvalidOperationException("The database did not establish an active edit transaction.");

                var binding = edit.Binding;
                binding.ValidateConnection(connection, span);
                var rowQuery = binding.RowQuery(edit);
                var current = binding.ReadLockedValue(edit, editor.SelectForEdit(rowQuery), span);
                // Recheck actual PK metadata while the write-compatible lock
                // is held, so a schema change cannot escape the initial check.
                binding.ValidateConnection(connection, span);
                if (!DatabaseUiEditBinding.ValuesEqual(current, edit.OldValue))
                    throw new BasicException(span, "The database cell changed after this edit was proposed. Refresh and edit again.");

                bool changed = !DatabaseUiEditBinding.ValuesEqual(current, proposed);
                if (changed)
                {
                    var values = new Dictionary<string, DatabaseValue>(StringComparer.OrdinalIgnoreCase)
                    {
                        [binding.PhysicalColumn(edit)] = proposed
                    };
                    long affected = connection.Update(RequireDatabaseWriteQuery(connection, binding.UpdateQuery(edit), span), values);
                    if (affected != 1)
                        throw new BasicException(span, "The database edit did not update exactly one row.");
                    var stored = binding.ReadLockedValue(edit, editor.SelectForEdit(rowQuery), span);
                    if (!DatabaseUiEditBinding.ValuesEqual(stored, proposed))
                        throw new BasicException(span, "The database did not preserve the proposed cell value.");
                }
                CheckAsyncCancellation();
                CheckDatabaseTransactionHealth(database, span);
                completing = true;
                if (nested) connection.ReleaseSavepoint(savepoint);
                else connection.CommitTransaction();
                if (ReadDatabaseState(connection) != (nested ? DatabaseTransactionState.Active : DatabaseTransactionState.Inactive))
                    throw new InvalidOperationException("The database did not confirm the expected state after the edit.");
                return changed;
            }
            catch (Exception error)
            {
                try
                {
                    if (nested)
                    {
                        if ((!started || completing) && transactionDatabase is not null)
                            transactionDatabase.Failure = "Database edit savepoint creation or release failed.";
                        if (started)
                        {
                            connection.RollbackToSavepoint(savepoint);
                            connection.ReleaseSavepoint(savepoint);
                        }
                        if (ReadDatabaseState(connection) != DatabaseTransactionState.Active)
                            throw new InvalidOperationException("The database did not confirm rollback to the edit savepoint.");
                    }
                    else
                    {
                        var state = ReadDatabaseState(connection);
                        if (completing && state != DatabaseTransactionState.Active &&
                            !(error is DatabaseCommitRolledBackException && state == DatabaseTransactionState.Inactive))
                            throw new InvalidOperationException("The database did not confirm its commit outcome.");
                        connection.RollbackTransaction();
                        if (ReadDatabaseState(connection) != DatabaseTransactionState.Inactive)
                            throw new InvalidOperationException("The database did not confirm rollback.");
                    }
                }
                catch (Exception rollbackError)
                {
                    if (nested && transactionDatabase is not null)
                        transactionDatabase.Failure = $"Database edit savepoint rollback failed: {rollbackError.Message}";
                    else
                        InvalidateDatabase(database);
                    throw new BasicException(span, $"Database cell edit rollback failed: {rollbackError.Message}. Original error: {error.Message}");
                }
                throw;
            }
        }
    }
}
