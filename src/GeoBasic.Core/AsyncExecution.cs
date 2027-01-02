namespace GeoBasic.Core;

public static partial class Interpreter
{
    internal const long DefaultWaitSeconds = 60L;

    internal sealed partial class Execution
    {
#if GEOBASIC_BROWSER
        // One synchronous VM per worker. The page can stop and replace the worker.
        private CancellationToken workerCancellation = CancellationToken.None;
        private bool HasPendingAsync => false;
        private CancellationToken ActiveCancellation => workerCancellation;
#else
        private sealed record AsyncWork(Task<object?> Sender, string ResultType, object Handler, SourceSpan Span, FileWatch? Watch = null)
        {
            public bool IsReady => Sender.IsCompleted || Watch?.HasChanges == true;
        }

        private readonly List<AsyncWork> pendingAsync = [];
        private CancellationToken workerCancellation;
        private CancellationToken? waitCancellation;
        private CancellationTokenSource? pendingCancellation;
        private bool dispatchingAsync;

        private bool HasPendingAsync => pendingAsync.Count > 0;

        private CancellationToken ActiveCancellation => waitCancellation ?? workerCancellation;
#endif
        private HashSet<(string? SourceName, int Line)>? asyncStatementLocations;

        internal void CheckAsyncCancellation() => ActiveCancellation.ThrowIfCancellationRequested();

        private bool IsStatementStart(SourceSpan span)
        {
            asyncStatementLocations ??= BasicDebugProgram.CollectLocations(SnapshotDeclarations(includeMainStatements: true))
                .Select(location => (location.SourceName, location.Line)).ToHashSet();
            return asyncStatementLocations.Contains((span.SourceName, span.Line));
        }

#if GEOBASIC_BROWSER
        private void ScheduleAsync(PreparedCall sender, string resultType, object handler, SourceSpan span) =>
            throw BrowserHost.Unavailable(span);
        private void WaitForSender(PreparedCall sender, string resultType, object handler, object timeout, SourceSpan span) =>
            throw BrowserHost.Unavailable(span);
        private void AsyncStatementBoundary() => CheckAsyncCancellation();
        internal void CompleteAsync() { }
        internal void CancelAsync() { }
#else
        private void ScheduleAsync(PreparedCall sender, string resultType, object handler, SourceSpan span)
        {
            CheckAsyncCancellation();
            bool watching = sender.ForceBuiltin && FileSystemLibrary.IsWatch(sender.Name);
            RejectTransactionEffect(watching ? sender.Name : "Async", span);
            pendingCancellation ??= CancellationTokenSource.CreateLinkedTokenSource(workerCancellation);
            if (watching)
            {
                var watch = StartWatching(sender.Arguments, pendingCancellation.Token, span);
                pendingAsync.Add(new AsyncWork(watch.Completion, resultType, handler, span, watch));
                return;
            }

            var task = StartAsyncWorker(sender, pendingCancellation.Token, span);
            pendingAsync.Add(new AsyncWork(task, resultType, handler, span));
        }

        // A watch only looks at the file system. It shares no program state, so unlike a sender it
        // does not prevent a Transaction. Its handler still waits until the Transaction has finished.
        private static FileWatch StartWatching(object?[] arguments, CancellationToken cancellation, SourceSpan span)
        {
            bool includeSubdirectories = arguments[^1] is true;
            TimeSpan? timeout = arguments.Length > 1 && arguments[1] is not bool ? TimeoutDuration(arguments[1]!, "Watch", span) : null;
            try
            {
                return new FileWatch((string)arguments[0]!, includeSubdirectories, timeout, cancellation);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                throw new BasicException(span, $"'Watch' failed: {error.Message}");
            }
        }

        private void StopWatching(string path, SourceSpan span)
        {
            string watched;
            try
            {
                watched = FileWatch.FullPath(path);
            }
            catch (ArgumentException error)
            {
                throw new BasicException(span, $"'StopWatching' failed: {error.Message}");
            }
            foreach (var work in pendingAsync.Where(work => work.Watch?.Path == watched).ToArray())
            {
                pendingAsync.Remove(work);
                work.Watch!.Stop();
            }
        }

        private Task<object?> StartAsyncWorker(PreparedCall sender, CancellationToken cancellation, SourceSpan span)
        {
            // Reserve the worker before it can start or a Transaction can begin.
            // A timed-out Wait retains its reservation until its sender actually stops.
            var lifetime = nativeLifetime;
            lifetime.EnterWorker(span);
            IDisposable? workerDebugging = null;
            try
            {
                // The receiver and arguments have already been evaluated in the caller's scope.
                // Each sender has its own interpreter, routine stack and scheduling queue, with
                // the same linked declarations, reference values and bytecode.
                var worker = new Execution(SnapshotDeclarations(includeMainStatements: false), sharedOutput, sharedInput,
                    sharedCommand, sharedEnvironment)
                {
                    workerCancellation = cancellation,
                    nativeLifetime = lifetime
                };
                worker.AddBytecode(new BytecodeProgram(compiledBodies.Values));
                workerDebugging = StartWorkerDebugging(worker, sender);
                return Task.Run(() =>
                {
                    try
                    {
                        using (workerDebugging)
                            return worker.RunAsyncSender(sender);
                    }
                    finally
                    {
                        lifetime.LeaveWorker();
                    }
                });
            }
            catch
            {
                try { workerDebugging?.Dispose(); }
                finally { lifetime.LeaveWorker(); }
                throw;
            }
        }

        private void WaitForSender(PreparedCall sender, string resultType, object handler, object timeout, SourceSpan span)
        {
            CheckAsyncCancellation();
            RejectTransactionEffect("Wait", span);
            var duration = TimeoutDuration(timeout, "Wait", span);
            CancellationToken parentCancellation = ActiveCancellation;
            CancellationToken? previousCancellation = waitCancellation;
            bool previouslyDispatching = dispatchingAsync;
            var deadline = CancellationTokenSource.CreateLinkedTokenSource(parentCancellation);
            Task<object?>? task = null;
            try
            {
                waitCancellation = deadline.Token;
                dispatchingAsync = true;
                deadline.CancelAfter(duration);
                task = StartAsyncWorker(sender, deadline.Token, span);
                while (!task.IsCompleted)
                {
                    CheckAsyncCancellation();
                    CheckDebugWait();
                    // Waiting on the task avoids busy spinning. Check for debugger
                    // requests and cooperative cancellation between short waits.
                    Task.WaitAny([task], 25);
                }

                CheckAsyncCancellation();
                var result = RuntimeValues.ConvertValue(resultType, task.GetAwaiter().GetResult());
                CheckAsyncCancellation();
                InvokeCompletionHandler(handler, result, span);
                CheckAsyncCancellation();
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && !parentCancellation.IsCancellationRequested)
            {
                throw new BasicException(span, "Wait timed out.");
            }
            finally
            {
                waitCancellation = previousCancellation;
                dispatchingAsync = previouslyDispatching;
                if (task is { IsCompleted: false })
                {
                    // Abandon an uncooperative sender without delaying the caller.
                    // Cancel just this operation and observe its eventual completion.
                    deadline.Cancel();
                    _ = task.ContinueWith(completed =>
                    {
                        _ = completed.Exception;
                        deadline.Dispose();
                    }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
                else
                {
                    _ = task?.Exception;
                    deadline.Dispose();
                }
            }
        }
#endif

        internal static TimeSpan TimeoutDuration(object value, string operation, SourceSpan span)
        {
            double seconds = value switch
            {
                TimeSpan duration => duration.TotalSeconds,
                long integer => integer,
                double number => number,
                _ => double.NaN
            };
            // CancellationTokenSource uses a millisecond timer with a 32-bit
            // unsigned interval (one value is reserved for infinite waits).
            const double maxSeconds = (uint.MaxValue - 1) / 1000d;
            if (!double.IsFinite(seconds) || seconds <= 0 || seconds > maxSeconds)
                throw new BasicException(span,
                    $"{operation} timeout must be a positive finite Duration or number of seconds within the supported range.");
            return TimeSpan.FromSeconds(seconds);
        }

#if !GEOBASIC_BROWSER
        private void InvokeCompletionHandler(object handler, object? result, SourceSpan span)
        {
            if (handler is string routine)
                CallRoutine(routine, [result], false, span);
            else
                CallMethod((PreparedMethod)handler, [result], span);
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
            if (HasPendingAsync && !InTransaction)
                DispatchReadyAsync();
        }

        private void DispatchReadyAsync()
        {
            if (dispatchingAsync || InTransaction)
                return;

            dispatchingAsync = true;
            try
            {
                // Skip unfinished senders. When several have finished, dispatch in scheduling order.
                // Remove the entry before invoking its handler so it cannot be invoked again if it throws.
                while (true)
                {
                    CheckAsyncCancellation();
                    int index = pendingAsync.FindIndex(work => work.IsReady);
                    if (index < 0)
                        break;
                    var work = pendingAsync[index];
                    // A watch stays in the queue, delivering one path at a time, until it has ended.
                    if (work.Watch?.TryTakeChange(out var changed) == true)
                    {
                        InvokeCompletionHandler(work.Handler, changed, work.Span);
                        continue;
                    }
                    pendingAsync.RemoveAt(index);
                    if (work.Watch is not null)
                    {
                        work.Sender.GetAwaiter().GetResult();
                        continue;
                    }
                    var result = RuntimeValues.ConvertValue(work.ResultType, work.Sender.GetAwaiter().GetResult());
                    InvokeCompletionHandler(work.Handler, result, work.Span);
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
#endif
    }
}
