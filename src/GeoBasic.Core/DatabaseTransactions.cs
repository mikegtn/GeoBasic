namespace GeoBasic.Core;

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        private void EnlistDatabase(BasicDatabase database, SourceSpan span)
        {
            if (!InTransaction)
                return;

            var connection = database.Connection;
            var participant = transactionDatabase;
            if (participant is not null && !ReferenceEquals(participant.Database, database))
                throw new BasicException(span, "A Transaction may enlist only one database connection.");
            if (!connection.SupportsTransactions)
                throw new BasicException(span, "The selected database driver does not support transactions.");
            if (transactions.Count > 1 && !connection.SupportsSavepoints)
                throw new BasicException(span, "The selected database driver does not support nested transaction savepoints.");

            if (participant is null)
            {
                try
                {
                    connection.BeginTransaction();
                    if (ReadDatabaseState(connection) != DatabaseTransactionState.Active)
                        throw new InvalidOperationException("The driver did not establish an active transaction.");
                }
                catch (Exception error)
                {
                    // No commands have been sent on this participant. Establish a
                    // clean connection state before allowing subsequent use.
                    if (ReadDatabaseState(connection) != DatabaseTransactionState.Inactive)
                    {
                        try { connection.RollbackTransaction(); }
                        catch (Exception) { }
                        if (ReadDatabaseState(connection) != DatabaseTransactionState.Inactive)
                            InvalidateDatabase(database);
                    }
                    throw new BasicException(span, $"Cannot begin database transaction: {error.Message}");
                }
                participant = new DatabaseParticipant(database, connection);
                transactionDatabase = participant;
            }

            CheckDatabaseTransactionHealth(database, span);

            // The first operation may occur several lexical levels below the
            // outer transaction. Establish every outstanding savepoint in order.
            foreach (var frame in transactions.Reverse().Skip(1))
            {
                if (frame.DatabaseSavepoint is not null)
                    continue;
                string name = $"geobasic_{++participant.NextSavepoint}";
                try
                {
                    connection.Savepoint(name);
                    frame.DatabaseSavepoint = name;
                }
                catch (Exception error)
                {
                    participant.Failure = $"Database savepoint creation failed: {error.Message}";
                    throw new BasicException(span, participant.Failure);
                }
            }
        }

        private void CheckDatabaseTransactionHealth(BasicDatabase database, SourceSpan span)
        {
            var participant = transactionDatabase;
            if (!InTransaction || participant is null || !ReferenceEquals(participant.Database, database))
                return;
            if (participant.Failure is not null)
                throw new BasicException(span, $"Database transaction cannot commit: {participant.Failure}");
            var state = ReadDatabaseState(participant.Connection);
            if (state != DatabaseTransactionState.Active)
            {
                participant.Failure = state == DatabaseTransactionState.Inactive
                    ? "The database transaction ended unexpectedly."
                    : "The database transaction state is unknown.";
                throw new BasicException(span, participant.Failure);
            }
        }

        private void CompleteDatabaseFrame(TransactionFrame frame, bool outermost, SourceSpan span)
        {
            var participant = transactionDatabase;
            if (participant is null)
                return;
            CheckDatabaseTransactionHealth(participant.Database, span);
            if (!outermost)
            {
                if (frame.DatabaseSavepoint is not { } savepoint)
                    return;
                try
                {
                    participant.Connection.ReleaseSavepoint(savepoint);
                    frame.DatabaseSavepoint = null;
                }
                catch (Exception error)
                {
                    participant.Failure = $"Database savepoint release failed: {error.Message}";
                    throw new BasicException(span, participant.Failure);
                }
                return;
            }

            try
            {
                participant.Connection.CommitTransaction();
                if (ReadDatabaseState(participant.Connection) != DatabaseTransactionState.Inactive)
                    throw new InvalidOperationException("The database did not confirm commit.");
            }
            catch (Exception error)
            {
                var state = ReadDatabaseState(participant.Connection);
                participant.CommitOutcomeUnknown = state != DatabaseTransactionState.Active &&
                    !(error is DatabaseCommitRolledBackException && state == DatabaseTransactionState.Inactive);
                throw new BasicException(span, $"Database commit failed: {error.Message}");
            }
        }

        private BasicException? RollbackDatabaseFrame(TransactionFrame frame, bool outermost, Exception original, SourceSpan span)
        {
            var participant = transactionDatabase;
            if (participant is null)
                return null;
            var connection = participant.Connection;
            if (!outermost)
            {
                if (frame.DatabaseSavepoint is not { } savepoint)
                    return null;
                if (ReadDatabaseState(connection) != DatabaseTransactionState.Active)
                {
                    participant.Failure ??= "Database transaction ended during a nested rollback.";
                    return new BasicException(span, $"Database transaction cannot commit: {participant.Failure} {original.Message}");
                }
                try
                {
                    connection.RollbackToSavepoint(savepoint);
                    connection.ReleaseSavepoint(savepoint);
                    frame.DatabaseSavepoint = null;
                    return null;
                }
                catch (Exception error)
                {
                    participant.Failure = $"Database savepoint rollback failed: {error.Message}";
                    return new BasicException(span, $"{participant.Failure} The enclosing Transaction cannot commit. {original.Message}");
                }
            }

            try
            {
                if (participant.CommitOutcomeUnknown)
                    throw new InvalidOperationException("The database did not confirm its commit outcome.");
                // The engine may already have rolled back on an error. Give
                // the driver a chance to clear its provider transaction handle.
                connection.RollbackTransaction();
                if (ReadDatabaseState(connection) != DatabaseTransactionState.Inactive)
                    throw new InvalidOperationException("The database did not confirm rollback.");
                return null;
            }
            catch (Exception error)
            {
                InvalidateDatabase(participant.Database);
                return new BasicException(span,
                    $"Database transaction outcome unknown; the connection has been invalidated. {error.Message} Original error: {original.Message}");
            }
        }

        private static DatabaseTransactionState ReadDatabaseState(IDatabaseConnection connection)
        {
            try { return connection.TransactionState; }
            catch (Exception) { return DatabaseTransactionState.Unknown; }
        }

        private static void InvalidateDatabase(BasicDatabase database)
        {
            try { database.Invalidate(); }
            catch (Exception) { }
        }
    }
}
