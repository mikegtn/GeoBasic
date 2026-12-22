namespace GeoBasic.Core;

internal sealed class BasicDatabase(string driver, string source) : IDisposable
{
    private IDatabaseConnection? connection;
    private bool invalidated;
    internal object Gate { get; } = new();

    public string Driver { get; } = DatabaseDrivers.Resolve(driver);
    public bool IsOpen => connection is not null;
    public bool SupportsTransactions => Connection.SupportsTransactions;
    public bool SupportsSavepoints => Connection.SupportsSavepoints;
    public bool SupportsReturning => Connection.SupportsReturning;
    internal IDatabaseConnection Connection => connection ??
        throw new InvalidOperationException("The database connection is not open.");

    internal void Open()
    {
        if (invalidated)
            throw new InvalidOperationException("The database connection was invalidated.");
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
