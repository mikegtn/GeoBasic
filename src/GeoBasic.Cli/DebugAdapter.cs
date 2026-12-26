using GeoBasic.Core;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GeoBasic.Cli;

internal sealed class DebugAdapter
{
    private const int MainThreadId = 1;
    private readonly DapTransport transport;
    private readonly object gate = new();
    private readonly Dictionary<string, Dictionary<int, int>> breakpoints =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly Dictionary<int, DebugThread> threads = new();
    private BasicDebugProgram? program;
    private BasicCommand programCommand = new();
    private TextReader programInput = TextReader.Null;
    private Task? worker;
    private bool stopOnEntry, noDebug, started, cancelled, finished;
    private bool linesStartAt1 = true, columnsStartAt1 = true;
    private bool breakOnAllExceptions, breakOnUncaughtExceptions;
    private int nextBreakpointId, nextReference, nextThreadId = MainThreadId;
    private string? programPath;
    private enum StopMode { None, StepIn, StepOver, StepOut }

    private sealed record VariableContainer(int Count, bool Indexed,
        Func<int, int, IReadOnlyList<DebugVariable>> Read);

    // Each interpreter execution maintains its own frames and suspension state.
    // All state exposed to the protocol is protected by the adapter gate.
    private sealed class DebugThread(DebugAdapter owner, int id, string name, CancellationToken cancellation)
        : IBasicDebugger
    {
        public int Id { get; } = id;
        public string Name { get; } = name;
        public CancellationToken Cancellation { get; } = cancellation;
        public bool StopOnEntry { get; set; }
        public bool PauseRequested { get; set; }
        public bool Paused { get; set; }
        public StopMode StopMode { get; set; }
        public int StoppedDepth { get; set; }
        public (BasicException Error, bool WillBeCaught)? StoppedException { get; set; }
        public IReadOnlyList<DebugFrame> Frames { get; set; } = Array.Empty<DebugFrame>();
        public Dictionary<int, int> FrameIndices { get; } = new();
        public Dictionary<int, VariableContainer> Containers { get; } = new();
        public Dictionary<(int Reference, int Index), int> ChildReferences { get; } = new();
        public Dictionary<int, int> LocalReferences { get; } = new();
        public Dictionary<string, int> EvaluatedReferences { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void ClearInspection()
        {
            Frames = Array.Empty<DebugFrame>();
            FrameIndices.Clear();
            Containers.Clear();
            ChildReferences.Clear();
            LocalReferences.Clear();
            EvaluatedReferences.Clear();
            StoppedException = null;
        }

        public void OnStatement(SourceSpan location, int depth, Func<IReadOnlyList<DebugFrame>> getFrames) =>
            owner.OnStatement(this, location, depth, getFrames);

        public void OnException(BasicException error, SourceSpan location, int depth, bool willBeCaught,
            Func<IReadOnlyList<DebugFrame>> getFrames) =>
            owner.OnException(this, error, depth, willBeCaught, getFrames);

        public void CheckCancellation() => owner.CheckCancellation(this);

        public void OnWait(int depth, Func<IReadOnlyList<DebugFrame>> getFrames) =>
            owner.OnWait(this, depth, getFrames);

        public IBasicDebugger? StartWorker(string workerName, CancellationToken workerCancellation, bool canStepInto) =>
            owner.StartWorker(this, workerName, workerCancellation, canStepInto);

        public void EndWorker() => owner.EndWorker(this);
    }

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
                        supportsSingleThreadExecutionRequests = true,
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
                            threads = threads.Values.Select(thread => new { id = thread.Id, name = thread.Name }).ToArray()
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
                    Resume(sequence, command, arguments, StopMode.None);
                    break;
                case "next":
                    Resume(sequence, command, arguments, StopMode.StepOver);
                    break;
                case "stepIn":
                    Resume(sequence, command, arguments, StopMode.StepIn);
                    break;
                case "stepOut":
                    Resume(sequence, command, arguments, StopMode.StepOut);
                    break;
                case "pause":
                    lock (gate)
                    {
                        if (!started || finished || cancelled)
                            throw new InvalidOperationException("The program is not running.");
                        if (noDebug)
                            throw new InvalidOperationException("The program was launched without debugging.");
                        var target = GetThread(arguments);
                        if (!target.Paused)
                            target.PauseRequested = true;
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
        var given = Property(arguments, "args");
        if (given.ValueKind == JsonValueKind.Array)
            programCommand = new BasicCommand([.. given.EnumerateArray().Select(argument =>
                argument.ValueKind == JsonValueKind.String ? argument.GetString()!
                    : throw new ArgumentException("Each program argument in 'args' must be a string."))]);
        else if (given.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            throw new ArgumentException("'args' must be an array of strings.");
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
            var main = new DebugThread(this, MainThreadId, "BASIC program", CancellationToken.None)
            {
                StopOnEntry = stopOnEntry
            };
            threads.Add(main.Id, main);
            transport.Event("thread", new { reason = "started", threadId = main.Id });
            worker = Task.Run(() => Execute(main));
        }
    }

    private void Execute(DebugThread main)
    {
        int exitCode = 0;
        try
        {
            program!.Run(new DebugOutput(transport), programInput, main, programCommand);
            exitCode = programCommand.ExitCode;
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
                foreach (var thread in threads.Values)
                {
                    thread.Paused = false;
                    thread.ClearInspection();
                    transport.Event("thread", new { reason = "exited", threadId = thread.Id });
                }
                threads.Clear();
                Monitor.PulseAll(gate);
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

    private DebugThread StartWorker(DebugThread parent, string name, CancellationToken cancellation, bool canStepInto)
    {
        lock (gate)
        {
            ThrowIfCancelled(parent);
            var thread = new DebugThread(this, ++nextThreadId, $"Async: {name}", cancellation);
            if (canStepInto && parent.StopMode == StopMode.StepIn)
            {
                // F11 on the scheduling statement enters the new worker's first source statement.
                parent.StopMode = StopMode.None;
                thread.StopMode = StopMode.StepIn;
            }
            threads.Add(thread.Id, thread);
            transport.Event("thread", new { reason = "started", threadId = thread.Id });
            return thread;
        }
    }

    private void EndWorker(DebugThread thread)
    {
        lock (gate)
        {
            if (!threads.Remove(thread.Id))
                return;
            thread.Paused = false;
            thread.ClearInspection();
            transport.Event("thread", new { reason = "exited", threadId = thread.Id });
            Monitor.PulseAll(gate);
        }
    }

    private void ThrowIfCancelled(DebugThread thread)
    {
        if (cancelled || finished)
            throw new OperationCanceledException();
        thread.Cancellation.ThrowIfCancellationRequested();
    }

    private void CheckCancellation(DebugThread thread)
    {
        lock (gate)
            ThrowIfCancelled(thread);
    }

    private void OnStatement(DebugThread thread, SourceSpan location, int depth,
        Func<IReadOnlyList<DebugFrame>> getFrames)
    {
        lock (gate)
        {
            ThrowIfCancelled(thread);
            if (noDebug)
                return;

            string? reason = null;
            int? breakpointId = null;
            if (thread.StopOnEntry)
                reason = "entry";
            else if (thread.PauseRequested)
                reason = "pause";
            else if (breakpoints.Count > 0 && location.SourceName is not null
                && breakpoints.TryGetValue(NormalizedPath(location.SourceName), out var lines)
                && lines.TryGetValue(location.Line, out int id))
            {
                reason = "breakpoint";
                breakpointId = id;
            }
            else if (thread.StopMode == StopMode.StepIn ||
                (thread.StopMode == StopMode.StepOver && depth <= thread.StoppedDepth) ||
                (thread.StopMode == StopMode.StepOut && depth < thread.StoppedDepth))
                reason = "step";
            if (reason is not null)
                Suspend(thread, depth, getFrames, reason, breakpointId);
        }
    }

    private void OnWait(DebugThread thread, int depth, Func<IReadOnlyList<DebugFrame>> getFrames)
    {
        lock (gate)
        {
            ThrowIfCancelled(thread);
            if (!noDebug && thread.PauseRequested)
                Suspend(thread, depth, getFrames, "pause");
        }
    }

    private void OnException(DebugThread thread, BasicException error, int depth, bool willBeCaught,
        Func<IReadOnlyList<DebugFrame>> getFrames)
    {
        lock (gate)
        {
            ThrowIfCancelled(thread);
            // An error that escapes a worker is delivered to its parent execution.
            // Only the parent can determine whether the delivered error is uncaught.
            bool handledOrForwarded = willBeCaught || thread.Id != MainThreadId;
            if (noDebug || (!breakOnAllExceptions && (handledOrForwarded || !breakOnUncaughtExceptions)))
                return;

            Suspend(thread, depth, getFrames, "exception", exception: (error, handledOrForwarded));
        }
    }

    private void Suspend(DebugThread thread, int depth, Func<IReadOnlyList<DebugFrame>> getFrames,
        string reason, int? breakpointId = null,
        (BasicException Error, bool WillBeCaught)? exception = null)
    {
        thread.StopOnEntry = thread.PauseRequested = false;
        thread.StopMode = StopMode.None;
        thread.StoppedDepth = depth;
        thread.ClearInspection();
        thread.StoppedException = exception;
        thread.Frames = getFrames();
        for (int index = 0; index < thread.Frames.Count; index++)
            thread.FrameIndices.Add(++nextReference, index);
        thread.Paused = true;
        transport.Event("stopped", new
        {
            reason, threadId = thread.Id, allThreadsStopped = threads.Values.All(other => other.Paused),
            hitBreakpointIds = breakpointId.HasValue ? new[] { breakpointId.Value } : Array.Empty<int>(),
            description = exception.HasValue
                ? (exception.Value.WillBeCaught ? "Exception thrown" : "Uncaught exception") : null,
            text = exception?.Error.Message
        });
        // A parent execution may cancel this sender while it is suspended. A bounded wait
        // observes that cancellation without requiring a request from the debug client.
        while (thread.Paused && !cancelled && !finished && !thread.Cancellation.IsCancellationRequested)
            Monitor.Wait(gate, TimeSpan.FromMilliseconds(50));
        ThrowIfCancelled(thread);
    }

    private DebugThread GetThread(JsonElement arguments)
    {
        int id = GetInt(arguments, "threadId", MainThreadId);
        if (!threads.TryGetValue(id, out var thread))
            throw new ArgumentException("Unknown or exited thread.");
        return thread;
    }

    private void Resume(int sequence, string command, JsonElement arguments, StopMode mode)
    {
        lock (gate)
        {
            var target = GetThread(arguments);
            if (!target.Paused)
                throw new InvalidOperationException("The thread is not paused.");
            bool singleThread = GetBool(arguments, "singleThread");
            var resumed = singleThread ? [target] : threads.Values.Where(thread => thread.Paused).ToArray();
            foreach (var thread in resumed)
            {
                thread.StopMode = thread == target ? mode : StopMode.None;
                thread.Paused = false;
                thread.ClearInspection();
            }
            bool allContinued = threads.Values.All(thread => !thread.Paused);
            transport.Response(sequence, command, command == "continue" ? new { allThreadsContinued = allContinued } : null);
            foreach (var thread in resumed)
                transport.Event("continued", new { threadId = thread.Id, allThreadsContinued = allContinued });
            Monitor.PulseAll(gate);
        }
    }

    private void Cancel()
    {
        lock (gate)
        {
            cancelled = true;
            foreach (var thread in threads.Values)
            {
                thread.Paused = false;
                thread.ClearInspection();
            }
            Monitor.PulseAll(gate);
        }
    }

    private DebugThread ThreadForFrame(int frameId) =>
        threads.Values.FirstOrDefault(thread => thread.FrameIndices.ContainsKey(frameId)) ??
            throw new ArgumentException("Unknown or expired stack frame.");

    private DebugThread ThreadForVariable(int reference) =>
        threads.Values.FirstOrDefault(thread => thread.Containers.ContainsKey(reference)) ??
            throw new ArgumentException("Unknown or expired variables reference.");

    private object Inspect(string command, JsonElement arguments)
    {
        int frameId = GetInt(arguments, "frameId", -1);
        DebugThread thread = command switch
        {
            "stackTrace" or "exceptionInfo" => GetThread(arguments),
            "scopes" => ThreadForFrame(GetInt(arguments, "frameId", -1)),
            "variables" => ThreadForVariable(GetInt(arguments, "variablesReference", -1)),
            "evaluate" when frameId != -1 =>
                ThreadForFrame(frameId),
            "evaluate" => threads.Values.FirstOrDefault(other => other.Paused) ??
                throw new InvalidOperationException("Pause a thread before inspecting its state."),
            _ => throw new ArgumentException($"Unsupported inspection request '{command}'.")
        };
        if (!thread.Paused && command != "stackTrace")
            throw new InvalidOperationException("Pause the thread before inspecting its state.");
        return command switch
        {
            "stackTrace" => StackTrace(thread, arguments),
            "scopes" => Scopes(thread, arguments),
            "variables" => Variables(thread, arguments),
            "evaluate" => Evaluate(thread, arguments),
            "exceptionInfo" => ExceptionInfo(thread),
            _ => throw new ArgumentException($"Unsupported inspection request '{command}'.")
        };
    }

    private object ExceptionInfo(DebugThread thread)
    {
        if (thread.StoppedException is not { } exception)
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
                stackTrace = string.Join(Environment.NewLine, thread.Frames.Select(frame =>
                    $"{frame.Name} ({frame.Location.SourceName ?? "<source>"}:{frame.Location.Line}:{frame.Location.Column})"))
            }
        };
    }

    private object StackTrace(DebugThread thread, JsonElement arguments)
    {
        int start = Math.Clamp(GetInt(arguments, "startFrame"), 0, thread.Frames.Count);
        int available = thread.Frames.Count - start;
        int levels = GetInt(arguments, "levels");
        int count = levels > 0 ? Math.Min(levels, available) : available;
        var stackFrames = thread.FrameIndices.OrderBy(entry => entry.Value).Skip(start).Take(count)
            .Select(entry =>
            {
                var frame = thread.Frames[entry.Value];
                return new
                {
                    id = entry.Key,
                    name = frame.Name,
                    source = frame.Location.SourceName is { } path ? Source(path) : null,
                    line = ToClientLine(frame.Location.Line),
                    column = ToClientColumn(frame.Location.Column)
                };
            }).ToArray();
        return new { stackFrames, totalFrames = thread.Frames.Count };
    }

    private object Scopes(DebugThread thread, JsonElement arguments)
    {
        int frameId = GetInt(arguments, "frameId", -1);
        var frame = GetFrame(thread, frameId);
        if (!thread.LocalReferences.TryGetValue(frameId, out int reference))
        {
            reference = ++nextReference;
            thread.LocalReferences.Add(frameId, reference);
            thread.Containers.Add(reference, new VariableContainer(frame.Variables.Count, false,
                (start, count) => frame.Variables.Skip(start).Take(count).ToArray()));
        }
        return new
        {
            scopes = new[] { new { name = "Locals", presentationHint = "locals",
                variablesReference = reference, namedVariables = frame.Variables.Count, expensive = false } }
        };
    }

    private DebugFrame GetFrame(DebugThread thread, int frameId)
    {
        if (!thread.FrameIndices.TryGetValue(frameId, out int index))
            throw new ArgumentException("Unknown or expired stack frame.");
        return thread.Frames[index];
    }

    private object Variables(DebugThread thread, JsonElement arguments)
    {
        int reference = GetInt(arguments, "variablesReference", -1);
        if (!thread.Containers.TryGetValue(reference, out var container))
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
            variablesReference = ChildReference(thread, reference, start + index, value),
            namedVariables = value.Indexed ? 0 : value.ChildCount,
            indexedVariables = value.Indexed ? value.ChildCount : 0
        }).ToArray();
        return new { variables };
    }

    private int ChildReference(DebugThread thread, int parent, int index, DebugVariable variable)
    {
        if (variable.ChildCount == 0 || variable.ReadChildren is null)
            return 0;
        if (!thread.ChildReferences.TryGetValue((parent, index), out int reference))
        {
            reference = AddContainer(thread, variable);
            thread.ChildReferences.Add((parent, index), reference);
        }
        return reference;
    }

    private int AddContainer(DebugThread thread, DebugVariable variable)
    {
        int reference = ++nextReference;
        thread.Containers.Add(reference, new VariableContainer(variable.ChildCount, variable.Indexed, variable.ReadChildren!));
        return reference;
    }

    // Inspect stored values only. Calls and property getters could have side effects.
    private static readonly Regex NamePattern = new(@"\G\s*([\p{L}_][\p{L}\p{N}_]*)",
        RegexOptions.CultureInvariant);
    private static readonly Regex IndexPattern = new(@"\G\s*\[\s*([0-9]+)\s*\]",
        RegexOptions.CultureInvariant);

    private object Evaluate(DebugThread thread, JsonElement arguments)
    {
        int frameId = GetInt(arguments, "frameId", thread.FrameIndices.First().Key);
        var frame = GetFrame(thread, frameId);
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
            if (!thread.EvaluatedReferences.TryGetValue(key, out reference))
            {
                reference = AddContainer(thread, variable);
                thread.EvaluatedReferences.Add(key, reference);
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
