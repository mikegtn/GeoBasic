namespace GeoBasic.Core;

internal sealed class BasicDatabase(string driver, string source) : IDisposable
{
    private IDatabaseConnection? connection;
    private bool invalidated;
    internal object Gate { get; } = new();

    public string Driver { get; } = DatabaseDrivers.Resolve(driver);
    public bool IsOpen => connection is not null && (connection is not AdoDatabaseConnection ado || ado.IsConnectionOpen);
    public bool SupportsTransactions => Connection.SupportsTransactions;
    public bool SupportsSavepoints => Connection.SupportsSavepoints;
    public bool SupportsReturning => Connection.SupportsReturning;
    internal IDatabaseConnection Connection => IsOpen ? connection! :
        throw new InvalidOperationException("The database connection is not open.");

    internal void Open()
    {
        if (invalidated)
            throw new InvalidOperationException("The database connection was invalidated.");
        if (connection is not null && !IsOpen)
        {
            Invalidate();
            throw new InvalidOperationException("The database connection was lost and has been invalidated.");
        }
        connection ??= DatabaseDrivers.Open(Driver, source);
    }

    internal void Close()
    {
        var previous = connection;
        connection = null;
        previous?.Dispose();
    }

    internal void Invalidate()
    {
        invalidated = true;
        Close();
    }

    public void Dispose()
    {
        lock (Gate)
            Invalidate();
    }
}
