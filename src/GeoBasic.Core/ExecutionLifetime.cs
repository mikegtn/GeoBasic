namespace GeoBasic.Core;

/// <summary>Owns native resources shared by the main execution and its workers.</summary>
internal sealed class ExecutionLifetime : IDisposable
{
    private readonly HashSet<IDisposable> resources = new(ReferenceEqualityComparer.Instance);
    private bool closed;
    private bool transactionActive;
    private int activeWorkers;

    internal bool HasActiveWorkers
    {
        get { lock (resources) return activeWorkers != 0; }
    }

    internal void EnterTransaction(SourceSpan span)
    {
        lock (resources)
        {
            if (closed)
                throw new OperationCanceledException("The execution has ended.");
            if (transactionActive || activeWorkers > 0)
                throw new BasicException(span, "Transaction requires isolation from active Async and Wait workers.");
            transactionActive = true;
        }
    }

    internal void LeaveTransaction()
    {
        lock (resources)
            transactionActive = false;
    }

    internal void EnterWorker(SourceSpan span)
    {
        lock (resources)
        {
            if (closed)
                throw new OperationCanceledException("The execution has ended.");
            if (transactionActive)
                throw new BasicException(span, "Async and Wait cannot start while a Transaction is active.");
            activeWorkers++;
        }
    }

    internal void LeaveWorker()
    {
        lock (resources)
            activeWorkers--;
    }

    public T Track<T>(T resource) where T : IDisposable
    {
        lock (resources)
        {
            if (!closed)
            {
                resources.Add(resource);
                return resource;
            }
        }

        resource.Dispose();
        throw new OperationCanceledException("The execution has ended.");
    }

    public void Forget(IDisposable resource)
    {
        lock (resources)
            resources.Remove(resource);
    }

    public void Dispose()
    {
        IDisposable[] snapshot;
        lock (resources)
        {
            if (closed)
                return;
            closed = true;
            snapshot = resources.ToArray();
            resources.Clear();
        }

        foreach (var resource in snapshot)
        {
            try { resource.Dispose(); }
            catch (Exception) { /* Always release the remaining resources without masking a program error. */ }
        }
    }
}
