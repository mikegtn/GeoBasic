using GeoBasic.Core;
using System.Text;

namespace GeoBasic.Cli;

internal static class Repl
{
    private const string Help = """
        Enter a BASIC statement or a multiline block. Use Print to display expressions.

        :help          Show these commands
        :reset         Clear the current session
        :load <path>   Run a BASIC source file or import a compiled module in the current session
        :abort         Discard an unfinished block
        :quit          Exit the session (also :exit)
        """;

    public static int Run(TextReader input, TextWriter output, TextWriter error, bool interactive)
    {
        using var session = new BasicSession(output, input);
        var pending = new StringBuilder();
        BasicException? incomplete = null;
        int submission = 1;
        bool hadError = false;

        string SourceName() => $"<repl:{submission}>";

        void ClearPending()
        {
            pending.Clear();
            incomplete = null;
            submission++;
        }

        void ReportError(string message)
        {
            hadError = true;
            error.WriteLine(message);
        }

        void ReportBasicError(BasicException ex, string fallback)
        {
            ReportError($"{ex.Span.SourceName ?? fallback}:{ex.Span.Line}:{ex.Span.Column}: error: {ex.Message}");
        }

        void LoadFile(string argument)
        {
            var path = argument.Trim();
            if (path.StartsWith('"') != path.EndsWith('"'))
            {
                ReportError("error: :load expects a path, optionally enclosed in double quotes.");
                return;
            }

            if (path.StartsWith('"') && path.Length >= 2)
                path = path[1..^1];

            if (string.IsNullOrWhiteSpace(path) || path == "\"")
            {
                ReportError("error: :load requires a file path.");
                return;
            }

            try
            {
                session.LoadFile(path);
            }
            catch (BasicException ex)
            {
                ReportBasicError(ex, path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                ReportError($"{path}: error: {ex.Message}");
            }
        }

        if (interactive)
            output.WriteLine($"GeoBasic {CommandVersion.Text} interactive session. Type :help for commands.");

        while (true)
        {
            if (interactive)
            {
                output.Write(pending.Length == 0 ? "geobasic> " : "...> ");
                output.Flush();
            }

            string? line = input.ReadLine();
            if (line is null)
            {
                if (incomplete is not null)
                    ReportBasicError(incomplete, SourceName());
                break;
            }

            string trimmed = line.Trim();
            if (trimmed.StartsWith(':'))
            {
                int separator = trimmed.IndexOfAny([' ', '\t']);
                string command = (separator < 0 ? trimmed : trimmed[..separator]).ToLowerInvariant();
                string argument = separator < 0 ? "" : trimmed[(separator + 1)..].Trim();

                if (command != ":load" && argument.Length > 0)
                {
                    ReportError($"error: {command} does not take arguments.");
                    continue;
                }

                if (command is ":quit" or ":exit")
                    break;

                if (command == ":abort")
                {
                    if (pending.Length > 0)
                        ClearPending();
                    continue;
                }

                if (command == ":help")
                {
                    output.WriteLine(Help);
                    continue;
                }

                if (pending.Length > 0)
                {
                    ReportError("error: finish the pending block or use :abort first.");
                    continue;
                }

                switch (command)
                {
                    case ":reset":
                        session.Reset();
                        break;
                    case ":load":
                        LoadFile(argument);
                        break;
                    default:
                        ReportError($"error: unknown REPL command '{command}'. Type :help for commands.");
                        break;
                }
                continue;
            }

            if (pending.Length == 0 && trimmed.Length == 0)
                continue;

            pending.AppendLine(line);
            try
            {
                session.Submit(pending.ToString(), SourceName());
                ClearPending();
            }
            catch (BasicException ex) when (ex.IsIncomplete)
            {
                incomplete = ex;
            }
            catch (BasicException ex)
            {
                ReportBasicError(ex, SourceName());
                ClearPending();
            }
        }

        return !interactive && hadError ? 1 : session.ExitCode;
    }
}
