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
            return RunDatabaseUiMutation(database, expectedConnection, "Database cell edit", span,
                (connection, editor) => ApplyUiCellEdit(connection, editor, edit, proposed, span));
        }

        private bool CommitDatabaseUiRecord(BasicDatabase database, IDatabaseConnection expectedConnection,
            DatabaseUiEditBinding binding, DatabaseRow? originalRow, DatabaseRecordAction action,
            IReadOnlyDictionary<string, DatabaseValue> values, SourceSpan span)
        {
            CheckAsyncCancellation();
            if (action == DatabaseRecordAction.Insert)
            {
                if (originalRow is not null)
                    throw new BasicException(span, "Inserting a database record requires a new-record proposal.");
                var inserted = binding.InsertValues(values, span);
                return RunDatabaseUiMutation(database, expectedConnection, "Database record insert", span,
                    (connection, editor) => InsertUiRecord(connection, editor, binding, inserted, span));
            }
            if (originalRow is null)
                throw new BasicException(span, "Updating or deleting a database record requires a selected record.");
            binding.ValidateRows([originalRow], span);
            if (action == DatabaseRecordAction.Delete)
            {
                if (values.Count != 0)
                    throw new BasicException(span, "Deleting a database record does not accept replacement field values.");
                return RunDatabaseUiMutation(database, expectedConnection, "Database record delete", span,
                    (connection, editor) => DeleteUiRecord(connection, editor, binding, originalRow, span));
            }
            if (action != DatabaseRecordAction.Update)
                throw new BasicException(span, "Invalid database record operation.");
            var updates = binding.UpdateRecordValues(originalRow, values, span);
            return RunDatabaseUiMutation(database, expectedConnection, "Database record update", span,
                (connection, editor) => UpdateUiRecord(connection, editor, binding, originalRow, updates, span));
        }

        private bool RunDatabaseUiMutation(BasicDatabase database, IDatabaseConnection expectedConnection,
            string operation, SourceSpan span, Func<IDatabaseConnection, IDatabaseUiEditConnection, bool> apply)
        {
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

                return ApplyUiDatabaseMutation(database, connection, editor, operation, span, apply);
            }
            catch (Exception error) when (error is not BasicException && error is not OperationCanceledException)
            {
                throw new BasicException(span, $"{operation}: {error.Message}");
            }
            finally { Monitor.Exit(database.Gate); }
        }

        private bool ApplyUiDatabaseMutation(BasicDatabase database, IDatabaseConnection connection,
            IDatabaseUiEditConnection editor, string operation, SourceSpan span,
            Func<IDatabaseConnection, IDatabaseUiEditConnection, bool> apply)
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

                bool changed = apply(connection, editor);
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
                    throw new BasicException(span, $"{operation} rollback failed: {rollbackError.Message}. Original error: {error.Message}");
                }
                throw;
            }
        }

        private static bool ApplyUiCellEdit(IDatabaseConnection connection, IDatabaseUiEditConnection editor,
            DatabaseUiEdit edit, DatabaseValue proposed, SourceSpan span)
        {
            var binding = edit.Binding;
            binding.ValidateConnection(connection, span);
            var rowQuery = binding.RowQuery(edit);
            var current = binding.ReadLockedValue(edit, editor.SelectForEdit(rowQuery), span);
            // Recheck actual PK metadata while the write-compatible lock
            // is held, so a schema change cannot escape the initial check.
            binding.ValidateConnection(connection, span);
            if (!DatabaseUiEditBinding.ValuesEqual(current, edit.OldValue))
                throw new BasicException(span, "The database cell changed after this edit was proposed. Refresh and edit again.");
            if (DatabaseUiEditBinding.ValuesEqual(current, proposed))
                return false;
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
            return true;
        }

        private static bool InsertUiRecord(IDatabaseConnection connection, IDatabaseUiEditConnection editor,
            DatabaseUiEditBinding binding, IReadOnlyDictionary<string, DatabaseValue> inserted, SourceSpan span)
        {
            binding.ValidateConnection(connection, span);
            var keyQuery = binding.InsertedKeyQuery(inserted);
            if (keyQuery is null && connection.SupportsReturning)
            {
                var returned = connection.InsertReturning(binding.Query.Table, inserted, binding.PhysicalKeyColumns);
                if (returned.Count != 1)
                    throw new BasicException(span, "The database insertion did not return exactly one record.");
                keyQuery = binding.ReturnedKeyQuery(returned[0], span);
            }
            else if (connection.Insert(binding.Query.Table, inserted) != 1)
                throw new BasicException(span, "The database insertion did not add exactly one record.");
            // Verify every supplied field where the native key is available.
            // Drivers without INSERT RETURNING still support generated keys;
            // their exact affected row count confirms that one row was added.
            binding.ValidateConnection(connection, span);
            if (keyQuery is not null)
                binding.VerifyStoredRecord(editor.SelectForEdit(binding.RecordRowQuery(keyQuery)), inserted, original: null, span);
            return true;
        }

        private static bool UpdateUiRecord(IDatabaseConnection connection, IDatabaseUiEditConnection editor,
            DatabaseUiEditBinding binding, DatabaseRow original, IReadOnlyDictionary<string, DatabaseValue> updates, SourceSpan span)
        {
            binding.ValidateConnection(connection, span);
            var keyQuery = binding.RecordKeyQuery(original);
            var rowQuery = binding.RecordRowQuery(keyQuery);
            binding.VerifyOriginalRecord(original, editor.SelectForEdit(rowQuery), span);
            binding.ValidateConnection(connection, span);
            if (updates.Count == 0)
                return false;
            if (connection.Update(RequireDatabaseWriteQuery(connection, keyQuery, span), updates) != 1)
                throw new BasicException(span, "The database edit did not update exactly one record.");
            binding.VerifyStoredRecord(editor.SelectForEdit(rowQuery), updates, original, span);
            return true;
        }

        private static bool DeleteUiRecord(IDatabaseConnection connection, IDatabaseUiEditConnection editor,
            DatabaseUiEditBinding binding, DatabaseRow original, SourceSpan span)
        {
            binding.ValidateConnection(connection, span);
            var keyQuery = binding.RecordKeyQuery(original);
            var rowQuery = binding.RecordRowQuery(keyQuery);
            binding.VerifyOriginalRecord(original, editor.SelectForEdit(rowQuery), span);
            binding.ValidateConnection(connection, span);
            if (connection.Delete(RequireDatabaseWriteQuery(connection, keyQuery, span)) != 1)
                throw new BasicException(span, "The database deletion did not delete exactly one record.");
            if (editor.SelectForEdit(rowQuery).Count != 0)
                throw new BasicException(span, "The database did not remove the selected record.");
            return true;
        }
    }
}
