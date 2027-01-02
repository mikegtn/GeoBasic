using System.Runtime.ExceptionServices;

namespace GeoBasic.Core;

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        private sealed class TransactionFrame(TransactionSnapshot snapshot)
        {
            public TransactionSnapshot Snapshot { get; } = snapshot;
            public List<string> Output { get; } = [];
#if !GEOBASIC_BROWSER
            public string? DatabaseSavepoint { get; set; }
#endif
        }

#if !GEOBASIC_BROWSER
        private sealed class DatabaseParticipant(BasicDatabase database, IDatabaseConnection connection)
        {
            public BasicDatabase Database { get; } = database;
            public IDatabaseConnection Connection { get; } = connection;
            public string? Failure { get; set; }
            public bool CommitOutcomeUnknown { get; set; }
            public int NextSavepoint { get; set; }
        }
#endif

        private readonly Stack<TransactionFrame> transactions = new();
#if !GEOBASIC_BROWSER
        private DatabaseParticipant? transactionDatabase;
#endif
        private bool InTransaction => transactions.Count > 0;

        private void RejectTransactionEffect(string operation, SourceSpan span)
        {
            if (InTransaction)
                throw new BasicException(span, $"{operation} is unavailable inside a Transaction.");
        }

        private T RunTransaction<T>(Scope scope, SourceSpan span, Func<T> body)
        {
            CheckAsyncCancellation();
            bool outermost = !InTransaction;
            if (outermost)
                nativeLifetime.EnterTransaction(span);

            try
            {
                var roots = scope.VisibleVariables().Concat(topLevelScope.VisibleVariables()).Select(variable => variable.Value);
                var frame = new TransactionFrame(TransactionSnapshot.Capture(roots));
                transactions.Push(frame);
                nativeSuppressionDepth++;

                T result = default!;
                ReturnSignal? earlyReturn = null;
                try
                {
                    try { result = body(); }
                    catch (ReturnSignal signal) { earlyReturn = signal; }
                    CheckAsyncCancellation();
#if !GEOBASIC_BROWSER
                    CompleteDatabaseFrame(frame, outermost, span);
#endif
                }
#if GEOBASIC_BROWSER
                catch
                {
                    frame.Snapshot.Restore();
                    throw;
                }
#else
                catch (Exception original)
                {
                    var databaseFailure = RollbackDatabaseFrame(frame, outermost, original, span);
                    frame.Snapshot.Restore();
                    if (databaseFailure is not null)
                        throw databaseFailure;
                    throw;
                }
#endif
                finally
                {
                    nativeSuppressionDepth--;
                    transactions.Pop();
                }

                // A successful nested block joins its parent's tentative output.
                // Only the outermost commit publishes buffered lines.
                if (transactions.TryPeek(out var parent))
                    parent.Output.AddRange(frame.Output);
                else
                {
                    try
                    {
                        foreach (string line in frame.Output)
                            sharedOutput.WriteLine(line);
                    }
                    catch (Exception error)
                    {
                        // Program state is committed. A writer may already have
                        // accepted some lines, so rollback would be misleading.
                        throw new BasicException(span, $"Transaction committed, but output delivery failed: {error.Message}");
                    }
                }

                if (earlyReturn is not null)
                    ExceptionDispatchInfo.Capture(earlyReturn).Throw();
                return result;
            }
            finally
            {
                if (outermost)
                {
#if !GEOBASIC_BROWSER
                    transactionDatabase = null;
#endif
                    nativeLifetime.LeaveTransaction();
                }
            }
        }
    }
}
