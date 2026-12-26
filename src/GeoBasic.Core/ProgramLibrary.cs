using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace GeoBasic.Core;

/// <summary>What a program that has finished wrote, and the exit code that it left.</summary>
internal sealed record BasicProgramResult(long ExitCode, string Output, string ErrorOutput)
{
    internal object ReadMember(string name) => name.ToUpperInvariant() switch
    {
        "EXITCODE" => ExitCode,
        "OUTPUT" => Output,
        "ERROROUTPUT" => ErrorOutput,
        _ => throw new InvalidOperationException($"Unresolved ProgramResult member '{name}'.")
    };
}

/// <summary>Runs another program directly, without a shell, and waits for it.</summary>
internal static class ProgramLibrary
{
    internal const string RunProgram = "RunProgram";
    private const string TimeLimit = "Duration or Number";
    private const int MaximumOutput = 64 * 1024 * 1024;
    private static readonly TimeSpan DefaultLimit = TimeSpan.FromSeconds(60);
    private static readonly string[] Parameters = ["String", "String[]", TimeLimit];

    internal static bool IsBuiltIn(string name) => name.Equals(RunProgram, StringComparison.OrdinalIgnoreCase);

    internal static string CheckCall(string name, IReadOnlyList<string> arguments, SourceSpan span)
    {
        if (arguments.Count is 0 || arguments.Count > Parameters.Length)
            throw new BasicException(span, $"'{name}' expects 1 or 2 or 3 arguments, but received {arguments.Count}.");
        for (int index = 0; index < arguments.Count; index++)
        {
            string expected = Parameters[index], actual = arguments[index];
            if (expected == TimeLimit ? actual is not ("Duration" or "Integer" or "Double") : actual != expected)
                throw new BasicException(span, $"'{name}' expects {expected} for argument {index + 1}, but received {actual}." + OptionalValues.Advice(expected, actual));
        }
        return McpBindings.ProgramResultType;
    }

    /// <summary>A program decides what runs on the computer. A module that it imports cannot.</summary>
    internal static void RequireProgram(string name, string modulePrefix, SourceSpan span)
    {
        if (modulePrefix.Length == 0)
            return;
        string module = modulePrefix.TrimEnd('.');
        if (IsBuiltIn(name))
            throw new BasicException(span, $"Only a program can use RunProgram, but '{module}' is a module. " +
                "Call it in the program and pass the result to the module.");
        if (name.Equals("SetEnvironment", StringComparison.OrdinalIgnoreCase))
            throw new BasicException(span, $"Only a program can use SetEnvironment, but '{module}' is a module. " +
                "Set it in the program before calling the module.");
    }

    internal static object Invoke(string name, IReadOnlyList<object?> arguments, SourceSpan span,
        CancellationToken cancellation, ProgramEnvironment? environment)
    {
        string program = (string)arguments[0]!;
        string[] given = [];
        if (arguments.Count > 1)
        {
            if (arguments[1] is not BasicArray array)
                throw new BasicException(span, $"'{name}' expects an array of arguments, but received Nothing.");
            given = [.. array.Values.Cast<string>()];
        }
        if (given.Any(argument => argument.Contains('\0')))
            throw new BasicException(span, $"'{name}' cannot pass a null character to a program.");
        var limit = arguments.Count > 2 ? Interpreter.Execution.TimeoutDuration(arguments[2]!, RunProgram, span) : DefaultLimit;

        var start = new ProcessStartInfo(Find(name, program, span), given)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // Share the console, which GeoBasic has set to UTF-8. Without one, Windows would open a new window.
            CreateNoWindow = OperatingSystem.IsWindows() && GetConsoleOutputCP() == 0
        };
        environment?.ApplyTo(start);
        cancellation.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception error)
        {
            throw new BasicException(span, $"'{name}' cannot start '{program}': {new Win32Exception(error.NativeErrorCode).Message}");
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(limit);
        bool tooLong = false;
        var reading = Task.WhenAll(ReadAll(process.StandardOutput.BaseStream), ReadAll(process.StandardError.BaseStream));
        try
        {
            process.StandardInput.Close();
            // On Windows a read of a pipe goes on after it is cancelled, so the wait has its own token.
            byte[][] written = reading.WaitAsync(deadline.Token).GetAwaiter().GetResult();
            process.WaitForExitAsync(deadline.Token).GetAwaiter().GetResult();
            return new BasicProgramResult(process.ExitCode, Decode(written[0]), Decode(written[1]));
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            if (tooLong)
                throw new BasicException(span, $"'{name}' stopped '{program}', because it wrote more than 64 MB. Let it write to a file instead.");
            string seconds = limit.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
            string duration = $"{seconds} second{(seconds == "1" ? "" : "s")}";
            string failure = process.HasExited && !reading.IsCompletedSuccessfully
                ? $"'{name}' timed out waiting for output from '{program}' after {duration}."
                : $"'{name}' stopped '{program}', which was still running after {duration}.";
            throw new BasicException(span, $"{failure} The third argument sets the time limit.");
        }
        finally
        {
            Stop(process);
            _ = reading.ContinueWith(completed => _ = completed.Exception, CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        async Task<byte[]> ReadAll(Stream stream)
        {
            using var content = new MemoryStream();
            var buffer = new byte[81920];
            int count;
            while ((count = await stream.ReadAsync(buffer, deadline.Token).ConfigureAwait(false)) > 0)
            {
                if (content.Length + count > MaximumOutput)
                {
                    tooLong = true;
                    deadline.Cancel();
                }
                deadline.Token.ThrowIfCancellationRequested();
                content.Write(buffer, 0, count);
            }
            return content.ToArray();
        }
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        // The program ended by itself, or belongs to another user after it raised its rights.
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or AggregateException) { }
    }

    /// <summary>
    /// Finds a program. A name on its own is looked for in the PATH variable only. The system's own search can
    /// begin in the current directory, where a downloaded file could have the name of a well-known program.
    /// </summary>
    private static string Find(string name, string program, SourceSpan span)
    {
        if (string.IsNullOrWhiteSpace(program) || program.Contains('\0'))
            throw new BasicException(span, $"'{name}' expects the name or path of a program.");
        bool windows = OperatingSystem.IsWindows();
        bool isPath = program.Contains('/') || windows && program.AsSpan().ContainsAny('\\', ':');
        string[] folders = isPath ? [Directory.GetCurrentDirectory()]
            : [.. (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                .Select(folder => windows ? folder.Trim('"') : folder).Where(Path.IsPathFullyQualified)];
        string? refused = null;
        foreach (string folder in folders)
        {
            string path = Path.GetFullPath(Path.Combine(folder, program));
            if (windows)
            {
                string? found = new[] { path, path + ".exe", path + ".com" }.FirstOrDefault(candidate =>
                    Path.GetExtension(candidate).ToUpperInvariant() is ".EXE" or ".COM" && File.Exists(candidate));
                if (found is not null)
                    return found;
                // Windows ignores full stops and spaces at the end of a name.
                string plain = path.TrimEnd('.', ' ');
                if (new[] { plain, plain + ".cmd", plain + ".bat" }.Any(candidate =>
                    Path.GetExtension(candidate).ToUpperInvariant() is ".CMD" or ".BAT" && File.Exists(candidate)))
                    throw new BasicException(span, $"'{name}' does not run batch files, because Windows can read their arguments as commands. " +
                        $"To run '{program}', run cmd with /c, the file and its arguments.");
            }
            else if (File.Exists(path))
            {
                const UnixFileMode executable = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
                if ((File.GetUnixFileMode(path) & executable) != 0)
                    return path;
                refused ??= path;
            }
        }
        throw new BasicException(span, refused is not null
            ? $"'{name}' cannot run '{refused}', because it is not marked as executable."
            : $"'{name}' cannot find the program '{program}'{(isPath ? "" : " in the folders of the PATH variable")}.");
    }

    // Text is UTF-8 on Linux and from most newer programs. An older Windows program writes in the code page of
    // Windows or, when it has no console, in that of the command prompt.
    private static string Decode(byte[] bytes)
    {
        var content = bytes.AsSpan();
        if (content.StartsWith(Encoding.UTF8.Preamble))
            content = content[Encoding.UTF8.Preamble.Length..];
        if (OperatingSystem.IsWindows() && !System.Text.Unicode.Utf8.IsValid(content))
        {
            int page = GetConsoleOutputCP() == 0 ? GetOEMCP() : GetACP();
            if (CodePagesEncodingProvider.Instance.GetEncoding(page) is { } encoding)
                return encoding.GetString(content);
        }
        return Encoding.UTF8.GetString(content);
    }

    [DllImport("kernel32.dll")]
    private static extern int GetConsoleOutputCP();

    [DllImport("kernel32.dll")]
    private static extern int GetACP();

    [DllImport("kernel32.dll")]
    private static extern int GetOEMCP();
}
