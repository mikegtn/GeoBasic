namespace GeoBasic.Core;

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        private sealed record AsyncWork(Task<object?> Sender, string ResultType, object Handler, SourceSpan Span);

        private readonly List<AsyncWork> pendingAsync = [];
        private CancellationToken workerCancellation;
        private CancellationTokenSource? pendingCancellation;
        private bool dispatchingAsync;
        private HashSet<(string? SourceName, int Line)>? asyncStatementLocations;

        private bool HasPendingAsync => pendingAsync.Count > 0;

        private void CheckAsyncCancellation() => workerCancellation.ThrowIfCancellationRequested();

        private bool IsStatementStart(SourceSpan span)
        {
            asyncStatementLocations ??= BasicDebugProgram.CollectLocations(SnapshotDeclarations(includeMainStatements: true))
                .Select(location => (location.SourceName, location.Line)).ToHashSet();
            return asyncStatementLocations.Contains((span.SourceName, span.Line));
        }

        private void ScheduleAsync(PreparedCall sender, string resultType, object handler, SourceSpan span)
        {
            CheckAsyncCancellation();
            pendingCancellation ??= CancellationTokenSource.CreateLinkedTokenSource(workerCancellation);

            // The receiver and arguments have already been evaluated in the caller's scope.
            // Each sender has its own interpreter, routine stack and scheduling queue, with
            // the same linked declarations, reference values and bytecode.
            var worker = new Execution(SnapshotDeclarations(includeMainStatements: false), sharedOutput, sharedInput)
            {
                workerCancellation = pendingCancellation.Token
            };
            worker.AddBytecode(new BytecodeProgram(compiledBodies.Values));
            var workerDebugging = StartWorkerDebugging(worker, sender);
            var task = Task.Run(() =>
            {
                using (workerDebugging)
                    return worker.RunAsyncSender(sender);
            });
            pendingAsync.Add(new AsyncWork(task, resultType, handler, span));
        }

        private object? RunAsyncSender(PreparedCall sender)
        {
            try
            {
                CheckAsyncCancellation();
                var value = InvokePreparedCall(sender);
                CompleteAsync();
                return value;
            }
            catch
            {
                CancelAsync();
                throw;
            }
        }

        private void AsyncStatementBoundary()
        {
            CheckAsyncCancellation();
            if (HasPendingAsync)
                DispatchReadyAsync();
        }

        private void DispatchReadyAsync()
        {
            if (dispatchingAsync)
                return;

            dispatchingAsync = true;
            try
            {
                // Skip unfinished senders. When several have finished, dispatch in scheduling order.
                // Remove the entry before invoking its handler so it cannot be invoked again if it throws.
                while (true)
                {
                    CheckAsyncCancellation();
                    int index = pendingAsync.FindIndex(work => work.Sender.IsCompleted);
                    if (index < 0)
                        break;
                    var work = pendingAsync[index];
                    pendingAsync.RemoveAt(index);
                    var result = RuntimeValues.ConvertValue(work.ResultType, work.Sender.GetAwaiter().GetResult());
                    if (work.Handler is string routine)
                        CallRoutine(routine, [result], false, work.Span);
                    else
                        CallMethod((PreparedMethod)work.Handler, [result], work.Span);
                }
            }
            finally
            {
                dispatchingAsync = false;
            }
        }

        internal void CompleteAsync()
        {
            try
            {
                while (HasPendingAsync)
                {
                    CheckAsyncCancellation();
                    CheckDebugWait();
                    DispatchReadyAsync();
                    if (HasPendingAsync)
                        Task.WaitAny(pendingAsync.Select(work => work.Sender).ToArray(), 25);
                }
            }
            finally
            {
                if (!HasPendingAsync)
                {
                    pendingCancellation?.Dispose();
                    pendingCancellation = null;
                }
            }
        }

        internal void CancelAsync()
        {
            if (pendingCancellation is null)
                return;

            pendingCancellation.Cancel();
            var tasks = pendingAsync.Select(work => work.Sender).ToArray();
            pendingAsync.Clear();
            // Workers observe cancellation at statement and bytecode instruction boundaries.
            // A worker may already be waiting inside a synchronous host I/O operation, so
            // wait only briefly and ensure even a late fault is observed.
            var all = Task.WhenAll(tasks);
            try
            {
                all.Wait(TimeSpan.FromSeconds(1));
            }
            catch (AggregateException)
            {
                // The originating program failure is the error the caller observes.
            }
            if (!all.IsCompleted)
                _ = all.ContinueWith(task => _ = task.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            else
                _ = all.Exception;
            pendingCancellation.Dispose();
            pendingCancellation = null;
        }
    }
}
