namespace GeoBasic.Core;

/// <summary>The arguments given to a program, and the exit code it leaves for its caller.</summary>
public sealed class BasicCommand
{
    private readonly string[] arguments;
    // Asynchronous senders can set the code from their own thread.
    private volatile int exitCode;

    public BasicCommand(params string[] arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        this.arguments = [.. arguments];
    }

    public int ExitCode => exitCode;

    // Each call returns its own array, so a program that changes one does not affect the next.
    internal BasicArray ReadArguments(SourceSpan span) => BasicArray.FromValues("String", arguments, span);

    internal object? SetExitCode(long code, SourceSpan span)
    {
        // Linux and other systems keep only the lowest eight bits.
        if (code is < 0 or > 255)
            throw new BasicException(span, "SetExitCode expects an Integer between 0 and 255.");
        exitCode = (int)code;
        return null;
    }
}
