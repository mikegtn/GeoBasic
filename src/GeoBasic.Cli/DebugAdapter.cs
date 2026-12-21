using GeoBasic.Core;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GeoBasic.Cli;

internal sealed class DebugAdapter : IBasicDebugger
{
    private const int ThreadId = 1;
    private readonly DapTransport transport;
    private readonly object gate = new();
    private readonly Dictionary<string, Dictionary<int, int>> breakpoints =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly Dictionary<int, VariableContainer> containers = new();
    private readonly Dictionary<(int Reference, int Index), int> childReferences = new();
    private BasicDebugProgram? program;
    private TextReader programInput = TextReader.Null;
    private Task? worker;
    private bool stopOnEntry, noDebug, started, paused, cancelled, finished, pauseRequested;
    private bool linesStartAt1 = true, columnsStartAt1 = true;
    private bool breakOnAllExceptions, breakOnUncaughtExceptions;
    private (BasicException Error, bool WillBeCaught)? stoppedException;
    private StopMode stopMode;
    private int stoppedDepth, nextBreakpointId, nextReference;
    private string? programPath;
    private IReadOnlyList<DebugFrame> frames = Array.Empty<DebugFrame>();
    private readonly Dictionary<int, int> frameIndices = new();
    private readonly Dictionary<int, int> localReferences = new();
    private readonly Dictionary<string, int> evaluatedReferences = new(StringComparer.OrdinalIgnoreCase);
    private enum StopMode { None, StepIn, StepOver, StepOut }

    private sealed record VariableContainer(int Count, bool Indexed,
        Func<int, int, IReadOnlyList<DebugVariable>> Read);

    private DebugAdapter(DapTransport transport) => this.transport = transport;

    public static int Run(Stream input, Stream output)
    {
        var adapter = new DebugAdapter(new DapTransport(input, output));
        try
        {
            while (true)
            {
                using var message = adapter.transport.Read();
                if (message is null || !adapter.Dispatch(message.RootElement))
                    break;
            }
            return 0;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException)
        {
            // A corrupted frame cannot safely be skipped. Keep stdout reserved for DAP messages.
            Console.Error.WriteLine($"Debug adapter protocol error: {exception.Message}");
            return 2;
        }
        finally
        {
            adapter.Cancel();
            if (adapter.worker is null)
                adapter.programInput.Dispose();
            else
            {
                try { adapter.worker.Wait(TimeSpan.FromSeconds(1)); }
                catch (AggregateException) { }
            }
        }
    }

    private bool Dispatch(JsonElement message)
    {
        if (GetString(message, "type") != "request")
            return true;
        int sequence = GetInt(message, "seq", 0);
        string command = GetString(message, "command") ?? "";
        var arguments = Property(message, "arguments");
        try
        {
            switch (command)
            {
                case "initialize":
                    linesStartAt1 = GetBool(arguments, "linesStartAt1", true);
                    columnsStartAt1 = GetBool(arguments, "columnsStartAt1", true);
                    transport.Response(sequence, command, new
                    {
                        supportsConfigurationDoneRequest = true,
                        supportsTerminateRequest = true,
                        supportsEvaluateForHovers = true,
                        supportsExceptionInfoRequest = true,
                        exceptionBreakpointFilters = new[]
                        {
                            new { filter = "all", label = "All Exceptions", @default = false },
                            new { filter = "uncaught", label = "Uncaught Exceptions", @default = true }
                        }
                    });
                    break;
                case "launch":
                    Launch(arguments);
                    transport.Response(sequence, command);
                    transport.Event("initialized");
                    break;
                case "setBreakpoints":
                    lock (gate)
                        transport.Response(sequence, command, SetBreakpoints(arguments));
                    break;
                case "setExceptionBreakpoints":
                    lock (gate)
                    {
                        var filters = Property(arguments, "filters");
                        var enabled = filters.ValueKind == JsonValueKind.Array
                            ? filters.EnumerateArray().Where(filter => filter.ValueKind == JsonValueKind.String)
                                .Select(filter => filter.GetString()).ToHashSet(StringComparer.Ordinal)
                            : [];
                        breakOnAllExceptions = enabled.Contains("all");
                        breakOnUncaughtExceptions = enabled.Contains("uncaught");
                        transport.Response(sequence, command);
                    }
                    break;
                case "configurationDone":
                    Start(sequence, command);
                    break;
                case "threads":
                    lock (gate)
                        transport.Response(sequence, command, new
                        {
                            threads = started && !finished
                                ? new[] { new { id = ThreadId, name = "BASIC program" } }
                                : []
                        });
                    break;
                case "stackTrace":
                case "scopes":
                case "variables":
                case "evaluate":
                case "exceptionInfo":
                    lock (gate)
                        transport.Response(sequence, command, Inspect(command, arguments));
                    break;
                case "continue":
                    Resume(sequence, command, StopMode.None);
                    break;
                case "next":
                    Resume(sequence, command, StopMode.StepOver);
                    break;
                case "stepIn":
                    Resume(sequence, command, StopMode.StepIn);
                    break;
                case "stepOut":
                    Resume(sequence, command, StopMode.StepOut);
                    break;
                case "pause":
                    lock (gate)
                    {
                        if (!started || finished || cancelled)
                            throw new InvalidOperationException("The program is not running.");
                        if (noDebug)
                            throw new InvalidOperationException("The program was launched without debugging.");
                        if (!paused)
                            pauseRequested = true;
                        transport.Response(sequence, command);
                    }
                    break;
                case "terminate":
                case "disconnect":
                    lock (gate)
                    {
                        transport.Response(sequence, command);
                        Cancel();
                        if (!started && !finished)
                        {
                            finished = true;
                            transport.Event("terminated");
                        }
                    }
                    return command != "disconnect";
                default:
                    transport.Error(sequence, command, $"Unsupported debug request '{command}'.");
                    break;
            }
        }
        catch (BasicException exception)
        {
            ReportBasicError(exception);
            transport.Error(sequence, command, exception.Message);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            transport.Error(sequence, command, exception.Message);
        }
        return true;
    }

    private void Launch(JsonElement arguments)
    {
        if (started || program is not null || cancelled)
            throw new InvalidOperationException("A program has already been launched.");

        string requestedPath = GetString(arguments, "program")
            ?? throw new ArgumentException("Specify a BASIC source or compiled program in 'program'.");
        string? cwd = GetString(arguments, "cwd");
        string fullPath = Path.GetFullPath(requestedPath, Path.GetFullPath(cwd ?? Directory.GetCurrentDirectory()));
        if (!Path.GetExtension(fullPath).Equals(".bas", StringComparison.OrdinalIgnoreCase) &&
            !Path.GetExtension(fullPath).Equals(".blc", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The program must be a .bas or .blc file.");
        programPath = fullPath;
        Directory.SetCurrentDirectory(Path.GetFullPath(cwd ?? Path.GetDirectoryName(fullPath)!));
        stopOnEntry = GetBool(arguments, "stopOnEntry");
        noDebug = GetBool(arguments, "noDebug");
        string? inputFile = GetString(arguments, "inputFile");
        var input = Property(arguments, "input");
        if (inputFile is not null && input.ValueKind != JsonValueKind.Undefined)
            throw new ArgumentException("Specify either 'input' or 'inputFile'.");
        var prepared = BasicEngine.PrepareDebugFile(fullPath);
        if (inputFile is not null)
            programInput = new StreamReader(Path.GetFullPath(inputFile));
        else if (input.ValueKind == JsonValueKind.Array)
        {
            var lines = input.EnumerateArray().Select(line => line.GetString()
                ?? throw new ArgumentException("Each input line must be a string."));
            programInput = new StringReader(string.Concat(lines.Select(line => line + "\n")));
        }
        else if (input.ValueKind == JsonValueKind.String)
            programInput = new StringReader(input.GetString()!);
        else if (input.ValueKind != JsonValueKind.Undefined)
            throw new ArgumentException("'input' must contain text or an array of strings.");
        program = prepared;
    }

    private object SetBreakpoints(JsonElement arguments)
    {
        string sourcePath = GetString(Property(arguments, "source"), "path")
            ?? throw new ArgumentException("The breakpoint source requires a path.");
        sourcePath = NormalizedPath(sourcePath);
        breakpoints.TryGetValue(sourcePath, out var previous);
        var replacement = new Dictionary<int, int>();
        var requested = Property(arguments, "breakpoints");
        var legacyLines = Property(arguments, "lines");
        var result = new List<object>();
        var locations = program?.Locations
            .Where(location => location.SourceName is not null && PathMatches(location.SourceName, sourcePath))
            .GroupBy(location => location.Line).ToDictionary(group => group.Key, group => group.First())
            ?? new Dictionary<int, SourceSpan>();

        if (requested.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in requested.EnumerateArray())
            {
                int line = ToBasicLine(GetInt(item, "line", -1));
                bool supported = GetString(item, "condition") is null
                    && GetString(item, "hitCondition") is null && GetString(item, "logMessage") is null;
                AddBreakpoint(line, supported);
            }
        }
        else if (legacyLines.ValueKind == JsonValueKind.Array)
        {
            foreach (var line in legacyLines.EnumerateArray())
                AddBreakpoint(ToBasicLine(line.GetInt32()), true);
        }
        breakpoints[sourcePath] = replacement;
        return new { breakpoints = result };

        void AddBreakpoint(int line, bool supported)
        {
            if (supported && locations.TryGetValue(line, out var location))
            {
                if (!replacement.TryGetValue(line, out int id))
                    id = previous is not null && previous.TryGetValue(line, out int existing)
                        ? existing : ++nextBreakpointId;
                replacement[line] = id;
                result.Add(new { id, verified = true, source = Source(sourcePath),
                    line = ToClientLine(line), column = ToClientColumn(location.Column) });
            }
            else
                result.Add(new { verified = false, line = ToClientLine(line),
                    message = supported ? "No executable BASIC statement at this line."
                        : "Conditional, hit-count and log breakpoints are not supported." });
        }
    }

    private void Start(int sequence, string command)
    {
        lock (gate)
        {
            if (program is null || started || cancelled || finished)
                throw new InvalidOperationException("Launch a program before starting its execution.");
            started = true;
            transport.Response(sequence, command);
            transport.Event("thread", new { reason = "started", threadId = ThreadId });
            worker = Task.Run(Execute);
        }
    }

    private void Execute()
    {
        int exitCode = 0;
        try
        {
            program!.Run(new DebugOutput(transport), programInput, this);
        }
        catch (OperationCanceledException) when (cancelled) { }
        catch (BasicException exception)
        {
            ReportBasicError(exception);
            exitCode = 1;
        }
        catch (Exception exception)
        {
            transport.Event("output", new { category = "stderr", output = exception.Message + "\n" });
            exitCode = 1;
        }
        finally
        {
            programInput.Dispose();
            lock (gate)
            {
                finished = true;
                paused = false;
                ClearInspection();
                transport.Event("thread", new { reason = "exited", threadId = ThreadId });
                transport.Event("exited", new { exitCode });
                transport.Event("terminated");
            }
        }
    }

    private void ReportBasicError(BasicException exception)
    {
        var span = exception.Span;
        string? path = span.SourceName ?? programPath;
        transport.Event("output", new
        {
            category = "stderr",
            output = $"{path}:{span.Line}:{span.Column}: error: {exception.Message}\n",
            source = path is null ? null : Source(path),
            line = ToClientLine(span.Line), column = ToClientColumn(span.Column)
        });
    }

    public void CheckCancellation()
    {
        lock (gate)
        {
            if (cancelled)
                throw new OperationCanceledException();
        }
    }

    public void OnStatement(SourceSpan location, int depth, Func<IReadOnlyList<DebugFrame>> getFrames)
    {
        lock (gate)
        {
            if (cancelled)
                throw new OperationCanceledException();
            if (noDebug)
                return;

            string? reason = null;
            int? breakpointId = null;
            if (stopOnEntry)
                reason = "entry";
            else if (pauseRequested)
                reason = "pause";
            else if (breakpoints.Count > 0 && location.SourceName is not null
                && breakpoints.TryGetValue(NormalizedPath(location.SourceName), out var lines)
                && lines.TryGetValue(location.Line, out int id))
            {
                reason = "breakpoint";
                breakpointId = id;
            }
            else if (stopMode == StopMode.StepIn || (stopMode == StopMode.StepOver && depth <= stoppedDepth)
                || (stopMode == StopMode.StepOut && depth < stoppedDepth))
                reason = "step";
            if (reason is null)
                return;

            Suspend(depth, getFrames, new
            {
                reason, threadId = ThreadId, allThreadsStopped = true,
                hitBreakpointIds = breakpointId.HasValue ? new[] { breakpointId.Value } : Array.Empty<int>()
            });
        }
    }

    public void OnException(BasicException error, SourceSpan location, int depth, bool willBeCaught,
        Func<IReadOnlyList<DebugFrame>> getFrames)
    {
        lock (gate)
        {
            if (cancelled)
                throw new OperationCanceledException();
            if (noDebug || (!breakOnAllExceptions && (willBeCaught || !breakOnUncaughtExceptions)))
                return;

            Suspend(depth, getFrames, new
            {
                reason = "exception", threadId = ThreadId, allThreadsStopped = true,
                description = willBeCaught ? "Exception thrown" : "Uncaught exception",
                text = error.Message
            }, (error, willBeCaught));
        }
    }

    private void Suspend(int depth, Func<IReadOnlyList<DebugFrame>> getFrames, object eventBody,
        (BasicException Error, bool WillBeCaught)? exception = null)
    {
        stopOnEntry = pauseRequested = false;
        stopMode = StopMode.None;
        stoppedDepth = depth;
        ClearInspection();
        stoppedException = exception;
        frames = getFrames();
        for (int index = 0; index < frames.Count; index++)
            frameIndices.Add(++nextReference, index);
        paused = true;
        transport.Event("stopped", eventBody);
        while (paused && !cancelled)
            Monitor.Wait(gate);
        if (cancelled)
            throw new OperationCanceledException();
    }

    private void Resume(int sequence, string command, StopMode mode)
    {
        lock (gate)
        {
            if (!paused)
                throw new InvalidOperationException("The program is not paused.");
            stopMode = mode;
            paused = false;
            ClearInspection();
            transport.Response(sequence, command, command == "continue" ? new { allThreadsContinued = true } : null);
            transport.Event("continued", new { threadId = ThreadId, allThreadsContinued = true });
            Monitor.PulseAll(gate);
        }
    }

    private void Cancel()
    {
        lock (gate)
        {
            cancelled = true;
            paused = false;
            ClearInspection();
            Monitor.PulseAll(gate);
        }
    }

    private void ClearInspection()
    {
        frames = Array.Empty<DebugFrame>();
        frameIndices.Clear();
        containers.Clear();
        childReferences.Clear();
        localReferences.Clear();
        evaluatedReferences.Clear();
        stoppedException = null;
    }

    private object Inspect(string command, JsonElement arguments)
    {
        if (!paused)
            throw new InvalidOperationException("Pause the program before inspecting its state.");
        return command switch
        {
            "stackTrace" => StackTrace(arguments),
            "scopes" => Scopes(arguments),
            "variables" => Variables(arguments),
            "evaluate" => Evaluate(arguments),
            "exceptionInfo" => ExceptionInfo(),
            _ => throw new ArgumentException($"Unsupported inspection request '{command}'.")
        };
    }

    private object ExceptionInfo()
    {
        if (stoppedException is not { } exception)
            throw new InvalidOperationException("The program is not paused on an exception.");

        var error = exception.Error;
        return new
        {
            exceptionId = "GeoBasic.Exception",
            description = error.Message,
            breakMode = exception.WillBeCaught ? "always" : "unhandled",
            details = new
            {
                message = error.Message,
                typeName = "Exception",
                fullTypeName = "Exception",
                stackTrace = string.Join(Environment.NewLine, frames.Select(frame =>
                    $"{frame.Name} ({frame.Location.SourceName ?? "<source>"}:{frame.Location.Line}:{frame.Location.Column})"))
            }
        };
    }

    private object StackTrace(JsonElement arguments)
    {
        int start = Math.Clamp(GetInt(arguments, "startFrame"), 0, frames.Count);
        int available = frames.Count - start;
        int levels = GetInt(arguments, "levels");
        int count = levels > 0 ? Math.Min(levels, available) : available;
        var stackFrames = frameIndices.OrderBy(entry => entry.Value).Skip(start).Take(count)
            .Select(entry =>
            {
                var frame = frames[entry.Value];
                return new
                {
                    id = entry.Key,
                    name = frame.Name,
                    source = frame.Location.SourceName is { } path ? Source(path) : null,
                    line = ToClientLine(frame.Location.Line),
                    column = ToClientColumn(frame.Location.Column)
                };
            }).ToArray();
        return new { stackFrames, totalFrames = frames.Count };
    }

    private object Scopes(JsonElement arguments)
    {
        int frameId = GetInt(arguments, "frameId", -1);
        var frame = GetFrame(frameId);
        if (!localReferences.TryGetValue(frameId, out int reference))
        {
            reference = ++nextReference;
            localReferences.Add(frameId, reference);
            containers.Add(reference, new VariableContainer(frame.Variables.Count, false,
                (start, count) => frame.Variables.Skip(start).Take(count).ToArray()));
        }
        return new
        {
            scopes = new[] { new { name = "Locals", presentationHint = "locals",
                variablesReference = reference, namedVariables = frame.Variables.Count, expensive = false } }
        };
    }

    private DebugFrame GetFrame(int frameId)
    {
        if (!frameIndices.TryGetValue(frameId, out int index))
            throw new ArgumentException("Unknown or expired stack frame.");
        return frames[index];
    }

    private object Variables(JsonElement arguments)
    {
        int reference = GetInt(arguments, "variablesReference", -1);
        if (!containers.TryGetValue(reference, out var container))
            throw new ArgumentException("Unknown or expired variables reference.");
        string? filter = GetString(arguments, "filter");
        if ((filter == "indexed" && !container.Indexed) || (filter == "named" && container.Indexed))
            return new { variables = Array.Empty<object>() };

        int start = Math.Clamp(GetInt(arguments, "start"), 0, container.Count);
        int available = container.Count - start;
        int requested = GetInt(arguments, "count");
        int count = requested > 0 ? Math.Min(requested, available) : available;
        var values = count == 0 ? Array.Empty<DebugVariable>() : container.Read(start, count);
        var variables = values.Select((value, index) => new
        {
            name = value.Name,
            value = value.Value,
            type = value.Type,
            variablesReference = ChildReference(reference, start + index, value),
            namedVariables = value.Indexed ? 0 : value.ChildCount,
            indexedVariables = value.Indexed ? value.ChildCount : 0
        }).ToArray();
        return new { variables };
    }

    private int ChildReference(int parent, int index, DebugVariable variable)
    {
        if (variable.ChildCount == 0 || variable.ReadChildren is null)
            return 0;
        if (!childReferences.TryGetValue((parent, index), out int reference))
        {
            reference = AddContainer(variable);
            childReferences.Add((parent, index), reference);
        }
        return reference;
    }

    private int AddContainer(DebugVariable variable)
    {
        int reference = ++nextReference;
        containers.Add(reference, new VariableContainer(variable.ChildCount, variable.Indexed, variable.ReadChildren!));
        return reference;
    }

    // Inspect stored values only. Calls and property getters could have side effects.
    private static readonly Regex NamePattern = new(@"\G\s*([\p{L}_][\p{L}\p{N}_]*)",
        RegexOptions.CultureInvariant);
    private static readonly Regex IndexPattern = new(@"\G\s*\[\s*([0-9]+)\s*\]",
        RegexOptions.CultureInvariant);

    private object Evaluate(JsonElement arguments)
    {
        int frameId = GetInt(arguments, "frameId", frameIndices.First().Key);
        var frame = GetFrame(frameId);
        string expression = GetString(arguments, "expression")
            ?? throw new ArgumentException("An expression is required.");
        var match = NamePattern.Match(expression);
        if (!match.Success)
            throw new ArgumentException("Enter a variable, field or constant array index.");
        var variable = frame.Variables.FirstOrDefault(value =>
            value.Name.Equals(match.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
        int offset = match.Length;
        while (variable is not null && offset < expression.Length)
        {
            while (offset < expression.Length && char.IsWhiteSpace(expression[offset]))
                offset++;
            if (offset == expression.Length)
                break;
            if (expression[offset] == '.')
            {
                match = NamePattern.Match(expression, offset + 1);
                if (!match.Success || variable.Indexed || variable.ReadChildren is null)
                    throw new ArgumentException("Enter a stored field name.");
                string member = match.Groups[1].Value;
                variable = variable.ReadChildren(0, variable.ChildCount).FirstOrDefault(
                    value => value.Name.Equals(member, StringComparison.OrdinalIgnoreCase));
                offset = match.Index + match.Length;
            }
            else if (expression[offset] == '[')
            {
                match = IndexPattern.Match(expression, offset);
                if (!match.Success || !variable.Indexed || variable.ReadChildren is null ||
                    !int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int index))
                    throw new ArgumentException("Enter a constant array index.");
                variable = index < variable.ChildCount
                    ? variable.ReadChildren(index, 1).FirstOrDefault() : null;
                offset = match.Index + match.Length;
            }
            else
                throw new ArgumentException("Only variable, field and constant array index inspection is supported.");
        }
        if (variable is null)
            throw new ArgumentException($"'{expression}' is not a visible stored value.");

        int reference = 0;
        if (variable.ChildCount > 0 && variable.ReadChildren is not null)
        {
            string key = $"{frameId}:{expression.Trim()}";
            if (!evaluatedReferences.TryGetValue(key, out reference))
            {
                reference = AddContainer(variable);
                evaluatedReferences.Add(key, reference);
            }
        }
        return new
        {
            result = variable.Value,
            type = variable.Type,
            variablesReference = reference,
            namedVariables = variable.Indexed ? 0 : variable.ChildCount,
            indexedVariables = variable.Indexed ? variable.ChildCount : 0
        };
    }

    private static string NormalizedPath(string path)
    {
        if (Uri.TryCreate(path, UriKind.Absolute, out Uri? uri) && uri.IsFile)
            path = uri.LocalPath;
        return Path.GetFullPath(path);
    }

    private static bool PathMatches(string first, string second) =>
        string.Equals(NormalizedPath(first), second,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static object Source(string path)
    {
        path = NormalizedPath(path);
        return new { name = Path.GetFileName(path), path };
    }

    private int ToClientLine(int line) => Math.Max(linesStartAt1 ? 1 : 0, linesStartAt1 ? line : line - 1);
    private int ToBasicLine(int line) => linesStartAt1 ? line : line + 1;
    private int ToClientColumn(int column) => Math.Max(columnsStartAt1 ? 1 : 0, columnsStartAt1 ? column : column - 1);

    private static JsonElement Property(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var result) ? result : default;
    private static string? GetString(JsonElement value, string name) =>
        Property(value, name).ValueKind == JsonValueKind.String ? Property(value, name).GetString() : null;
    private static int GetInt(JsonElement value, string name, int fallback = 0) =>
        Property(value, name).ValueKind == JsonValueKind.Number &&
        Property(value, name).TryGetInt32(out int result) ? result : fallback;
    private static bool GetBool(JsonElement value, string name, bool fallback = false) =>
        Property(value, name).ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => fallback };

    private sealed class DebugOutput(DapTransport transport) : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;
        public override void Write(char value) => Send(value.ToString());
        public override void Write(string? value)
        {
            if (!string.IsNullOrEmpty(value))
                Send(value);
        }
        public override void WriteLine(string? value) => Send(value + "\n");
        private void Send(string value) => transport.Event("output", new { category = "stdout", output = value });
    }
}
