using System.Globalization;
using System.Text.Json;

namespace GeoBasic.Core;

/// <summary>Receives synchronous execution notifications at BASIC source statements.</summary>
public interface IBasicDebugger
{
    void OnStatement(SourceSpan location, int depth, Func<IReadOnlyList<DebugFrame>> getFrames);

    void CheckCancellation() { }

    /// <summary>Creates an observer for a background execution, if supported.</summary>
    IBasicDebugger? StartWorker(string name, CancellationToken cancellation, bool canStepInto) => null;

    void EndWorker() { }

    /// <summary>Allows a debugger to pause execution while waiting for asynchronous work.</summary>
    void OnWait(int depth, Func<IReadOnlyList<DebugFrame>> getFrames) => CheckCancellation();

    void OnException(BasicException error, SourceSpan location, int depth, bool willBeCaught,
        Func<IReadOnlyList<DebugFrame>> getFrames) { }
}

/// <summary>A variable and, when expandable, a paged reader for its children while execution is paused.</summary>
public sealed record DebugVariable(string Name, string Type, string Value, int ChildCount = 0,
    bool Indexed = false, Func<int, int, IReadOnlyList<DebugVariable>>? ReadChildren = null);

public sealed record DebugFrame(string Name, SourceSpan Location, IReadOnlyList<DebugVariable> Variables);

/// <summary>A validated program ready for execution under a debugger.</summary>
public sealed class BasicDebugProgram
{
    private readonly ProgramSyntax syntax;
    private readonly BytecodeProgram? code;

    internal BasicDebugProgram(ProgramSyntax syntax, BytecodeProgram? code)
    {
        this.syntax = syntax;
        this.code = code;
        Locations = CollectLocations(syntax);
    }

    public IReadOnlyList<SourceSpan> Locations { get; }

    public void Run(TextWriter output, TextReader? input, IBasicDebugger debugger, BasicCommand? command = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(debugger);
        var execution = new Interpreter.Execution(syntax, output, input ?? TextReader.Null, command);
        execution.ConfigureDebugging(debugger, Locations);
        if (code is not null)
            execution.AddBytecode(code);
        execution.Run();
    }

    internal static IReadOnlyList<SourceSpan> CollectLocations(ProgramSyntax program)
    {
        var locations = new List<SourceSpan>();
        Collect(program.Statements);
        foreach (var routine in program.Routines)
            Collect(routine.Body);
        foreach (var type in program.Classes)
        {
            foreach (var member in type.Members)
            {
                switch (member)
                {
                    case RoutineDecl routine:
                        Collect(routine.Body);
                        break;
                    case PropertyDecl property:
                        if (property.Getter is not null)
                            Collect(property.Getter);
                        if (property.Setter is not null)
                            Collect(property.Setter);
                        break;
                }
            }
        }

        return locations.OrderBy(span => span.SourceName, StringComparer.Ordinal)
            .ThenBy(span => span.Line).ThenBy(span => span.Column)
            .DistinctBy(span => (span.SourceName, span.Line)).ToList().AsReadOnly();

        void Collect(IReadOnlyList<Stmt> body)
        {
            foreach (var statement in body)
            {
                locations.Add(statement.Span);
                switch (statement)
                {
                    case IfStmt conditional:
                        Collect(conditional.Then);
                        Collect(conditional.Else);
                        break;
                    case ForStmt loop:
                        Collect(loop.Body);
                        break;
                    case ForEachStmt loop:
                        Collect(loop.Body);
                        break;
                    case WhileStmt loop:
                        Collect(loop.Body);
                        break;
                    case TransactionStmt transaction:
                        Collect(transaction.Body);
                        break;
                    case TryStmt handling:
                        Collect(handling.Body);
                        if (handling.Catch is { } catcher)
                        {
                            locations.Add(catcher.Span);
                            Collect(catcher.Body);
                        }
                        if (handling.Finally is { } finalizer)
                        {
                            locations.Add(finalizer.Span);
                            Collect(finalizer.Body);
                        }
                        break;
                }
            }
        }
    }
}

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        private sealed class ActiveDebugFrame(string name, SourceSpan location, Scope scope)
        {
            public string Name { get; } = name;
            public SourceSpan Location { get; set; } = location;
            public Scope Scope { get; set; } = scope;
        }

        private IBasicDebugger? debugger;
        private Dictionary<(string? SourceName, int Line), SourceSpan>? debugLocations;
        private Stack<ActiveDebugFrame>? debugFrames;

        internal void ConfigureDebugging(IBasicDebugger observer, IReadOnlyList<SourceSpan> locations)
        {
            debugger = observer;
            debugLocations = locations.ToDictionary(span => (span.SourceName, span.Line));
            debugFrames = new Stack<ActiveDebugFrame>();
        }

        private IDisposable? StartWorkerDebugging(Execution worker, PreparedCall sender)
        {
            RoutineDecl? routine = sender.Method?.Member?.Declaration as RoutineDecl;
            if (sender.Method is { Receiver: ObjectInstance instance, Member.Owner.IsNativeApi: true } method &&
                ApiType.UsesVirtualCall(method.Name))
            {
                // An API convenience method has no source body of its own, but
                // a user override of Call is a normal step-into target.
                routine = (RoutineDecl)instance.FindMember("Call", null).Declaration;
            }
            if (!sender.ForceBuiltin && sender.RoutineName is { } name)
                routines.TryGetValue(name, out routine);
            bool canStepInto = routine is not null && routine.Body.Count > 0;
            if (debugger?.StartWorker(sender.Name, worker.workerCancellation, canStepInto) is not { } observer)
                return null;

            worker.ConfigureDebugging(observer, debugLocations!.Values.ToArray());
            return new DebugWorkerLease(observer);
        }

        private sealed class DebugWorkerLease(IBasicDebugger observer) : IDisposable
        {
            public void Dispose() => observer.EndWorker();
        }

        private void CheckDebugWait()
        {
            if (debugger is null)
                return;
            if (debugFrames!.Count == 0)
                debugger.CheckCancellation();
            else
                debugger.OnWait(debugFrames.Count, GetDebugFrames);
        }

        private void PushDebugFrame(string name, SourceSpan location, Scope scope)
        {
            if (debugger is not null)
                debugFrames!.Push(new ActiveDebugFrame(name, location, scope));
        }

        private void PopDebugFrame()
        {
            if (debugger is not null)
                debugFrames!.Pop();
        }

        private void DebugPoint(SourceSpan location, Scope scope)
        {
            if (debugger is null)
                return;
            var frame = debugFrames!.Peek();
            frame.Location = location;
            frame.Scope = scope;
            debugger.OnStatement(location, debugFrames.Count, GetDebugFrames);
        }

        private IReadOnlyList<DebugFrame> GetDebugFrames() => debugFrames!.Select(frame =>
            new DebugFrame(frame.Name, frame.Location, frame.Scope.VisibleVariables()
                .Where(variable => !variable.Key.StartsWith('$'))
                .Select(variable => DescribeCell(variable.Key, variable.Value)).ToArray())).ToArray();

        private static string DebugRoutineName(string key)
        {
            string name = key[(key.IndexOf(':') + 1)..];
            if (key.StartsWith("getter:", StringComparison.Ordinal))
                return name + ".Get";
            if (key.StartsWith("setter:", StringComparison.Ordinal))
                return name + ".Set";
            return name;
        }

        private static DebugVariable DescribeCell(string name, Cell cell) =>
            DescribeValue(name, cell.TypeName, cell.Value);

        private static DebugVariable DescribeValue(string name, string type, object? value)
        {
            switch (value)
            {
                case BasicArray array:
                    int length = (int)array.Length;
                    return new DebugVariable(name, type, $"{array.ElementType}[{length}]", length, true,
                        (start, count) => ReadPage(length, start, count, index =>
                            DescribeCell(IndexName(index), array.ElementAt(index, default))));
                case BasicList list:
                    int itemCount = list.Count;
                    return new DebugVariable(name, type, $"{list.TypeName} ({itemCount} items)", itemCount, true,
                        (start, count) => DescribeListPage(list, start, count));
                case BasicDictionary dictionary:
                    int entryCount = dictionary.Count;
                    return new DebugVariable(name, type, $"{dictionary.TypeName} ({entryCount} entries)",
                        entryCount, true,
                        (start, count) => DescribeDictionaryPage(dictionary, start, count));
                case BasicKeyValuePair pair:
                    var fields = new[]
                    {
                        DescribeValue("Key", pair.KeyType, pair.Key),
                        DescribeValue("Value", pair.ValueType, pair.Value)
                    };
                    return new DebugVariable(name, type, pair.TypeName, fields.Length,
                        ReadChildren: (start, count) => ReadPage(fields.Length, start, count,
                            index => fields[index]));
                case ObjectInstance instance:
                    return DescribeFields(name, type, instance.TypeName, instance.DebugStorage());
                case BasicRecord record:
                    return DescribeFields(name, type, record.TypeName, record.Fields.ToArray());
                case BasicErrorValue error:
                    var properties = new[]
                    {
                        DescribeValue("Message", "String", error.Message),
                        DescribeValue("Source", "String", error.Source),
                        DescribeValue("Line", "Integer", error.Line),
                        DescribeValue("Column", "Integer", error.Column)
                    };
                    return new DebugVariable(name, type, error.Message, properties.Length,
                        ReadChildren: (start, count) => ReadPage(properties.Length, start, count,
                            index => properties[index]));
                case BasicHttpResponse response:
                    var responseProperties = new[]
                    {
                        DescribeValue("Url", "String", response.Url),
                        DescribeValue("StatusCode", "Integer", response.StatusCode),
                        DescribeValue("ReasonPhrase", "String", response.ReasonPhrase),
                        DescribeValue("Body", "String", response.Body),
                        DescribeValue("Data", McpBindings.BinaryType, response.ReadData(default)),
                        DescribeValue("IsSuccess", "Boolean", response.IsSuccess),
                        DescribeValue("Headers", BasicHttpResponse.ValuesTypeName, response.HeadersSnapshot(default))
                    };
                    return new DebugVariable(name, type, $"HttpResponse ({response.StatusCode} {response.ReasonPhrase})",
                        responseProperties.Length, ReadChildren: (start, count) => ReadPage(responseProperties.Length,
                            start, count, index => responseProperties[index]));
                case BasicProgramResult result:
                    return DescribeNativeMcpFields(name, type, $"ProgramResult (exit code {result.ExitCode})",
                        DescribeValue("ExitCode", "Integer", result.ExitCode), DescribeValue("Output", "String", result.Output),
                        DescribeValue("ErrorOutput", "String", result.ErrorOutput));
#if !GEOBASIC_BROWSER
                case BasicMcpServer server:
                    // Inspecting a remote reference must never perform MCP requests.
                    return DescribeNativeMcpFields(name, type, McpBindings.ServerType,
                        DescribeValue("Url", "String", server.Url), DescribeValue("IsClosed", "Boolean", server.IsClosed));
                case BasicInferenceConversation conversation:
                    return DescribeNativeMcpFields(name, type, InferenceBindings.ConversationType,
                        DescribeValue("Provider", "String", conversation.ReadMember("Provider", default)),
                        DescribeValue("Model", "String", conversation.ReadMember("Model", default)),
                        DescribeValue("TurnCount", "Integer", conversation.ReadMember("TurnCount", default)));
                case BasicInferenceStream stream:
                    return DescribeNativeMcpFields(name, type, InferenceBindings.StreamType,
                        DescribeValue("IsComplete", "Boolean", stream.IsComplete), DescribeValue("IsClosed", "Boolean", stream.IsClosed));
                case BasicDatabase database:
                    return DescribeNativeMcpFields(name, type, database.Driver,
                        DescribeValue("Driver", "String", database.Driver), DescribeValue("IsOpen", "Boolean", database.IsOpen));
                case DatabaseQuery query:
                    return DescribeNativeMcpFields(name, type, query.Table,
                        DescribeValue("Table", "String", query.Table));
                case DatabaseExpression expression:
                    return DescribeNativeMcpFields(name, type, expression.Kind,
                        DescribeValue("Kind", "String", expression.Kind));
                case DatabaseWindow window:
                    return DescribeNativeMcpFields(name, type, "DBWindow",
                        DescribeValue("PartitionColumns", "String[]", BasicArray.FromValues("String", window.PartitionColumns, default)),
                        DescribeValue("OrderCount", "Integer", (long)window.Orders.Count),
                        DescribeValue("HasFrame", "Boolean", window.HasFrame),
                        DescribeValue("FrameStart", "Integer?", window.Start),
                        DescribeValue("FrameEnd", "Integer?", window.End));
                case DatabaseColumn column:
                    return DescribeNativeMcpFields(name, type, $"{column.Name} As {column.Type}",
                        DescribeValue("Name", "String", column.Name),
                        DescribeValue("Type", "String", column.Type),
                        DescribeValue("Nullable", "Boolean", column.Nullable),
                        DescribeValue("Length", "Integer?", column.Length),
                        DescribeValue("HasDefault", "Boolean", column.HasDefault),
                        DescribeValue("IsIdentity", "Boolean", column.IsIdentity));
                case DatabaseTable table:
                    return DescribeNativeMcpFields(name, type, table.Name,
                        DescribeValue("Name", "String", table.Name),
                        DescribeValue("Columns", "DBColumn[]", BasicArray.FromValues(DatabaseBindings.ColumnType, table.Columns, default)));
                case DatabaseMigration migration:
                    return DescribeNativeMcpFields(name, type, $"{migration.Version}: {migration.Name}",
                        DescribeValue("Version", "Integer", migration.Version),
                        DescribeValue("Name", "String", migration.Name),
                        DescribeValue("StepCount", "Integer", (long)migration.Operations.Count));
                case DatabaseValue databaseValue:
                    return DescribeNativeMcpFields(name, type, databaseValue.Value switch
                        {
                            null => "NULL",
                            byte[] bytes => $"Blob ({bytes.Length} bytes)",
                            var scalar => Format(scalar)
                        },
                        DescribeValue("Kind", "String", databaseValue.Kind),
                        DescribeValue("IsNull", "Boolean", databaseValue.Kind == "Null"));
                case BasicMcpTool tool:
                    return DescribeNativeMcpFields(name, type, tool.Name,
                        DescribeValue("Name", "String", tool.Name), DescribeValue("Description", "String", tool.Description),
                        DescribeValue("InputSchema", "JsonValue", tool.InputSchema));
                case BasicMcpPrompt prompt:
                    return DescribeNativeMcpFields(name, type, prompt.Name,
                        DescribeValue("Name", "String", prompt.Name), DescribeValue("Description", "String", prompt.Description),
                        DescribeValue("Arguments", "JsonValue", prompt.Arguments));
                case BasicMcpResource resource:
                    return DescribeNativeMcpFields(name, type, resource.Name,
                        DescribeValue("Name", "String", resource.Name), DescribeValue("Description", "String", resource.Description),
                        DescribeValue("Uri", "String", resource.Uri), DescribeValue("MimeType", "String", resource.MimeType));
#endif
                case BasicBinaryData binary:
                    return DescribeNativeMcpFields(name, type, $"{binary.MimeType} ({binary.Length} bytes)",
                        DescribeValue("MimeType", "String", binary.MimeType), DescribeValue("Length", "Integer", binary.Length));
                case BasicUiWindow window:
                    return DescribeUiFields(name, type, (string)window.ReadMember("Title", default), UiBindings.WindowType,
                        property => window.ReadMember(property, default), ["Title", "Width", "Height", "Responsive", "TrackResize", "Root", "Backend", "IsOpen"]);
                case BasicUiElement element:
                    return DescribeUiFields(name, type, element.Name.Length == 0 ? element.Kind : element.Name,
                        UiBindings.ElementType, property => element.ReadMember(property, default),
                        ["Kind", "Name", "Text", "Enabled", "Visible", "Checked", "Width", "Height", "Orientation", "Row", "Column",
                            "RowSpan", "ColumnSpan", "Spacing", "Items", "Columns", "Data", "SelectedIndex", "SelectedText", "Children",
                            "Editable", "EditableColumns", "FormMode", "FormDirty", .. (element.Kind == "Canvas" ? new[] { "Canvas" } : Array.Empty<string>()),
                            .. (element.IsLayoutContainer ? new[] { "Responsive" } : Array.Empty<string>()),
                            .. (element.IsStackContainer ? new[] { "Wrap" } : Array.Empty<string>())]);
#if !GEOBASIC_BROWSER
                case BasicUiEvent uiEvent:
                    return DescribeUiFields(name, type, (string)uiEvent.ReadMember("Kind", default)!, UiBindings.EventType,
                        property => uiEvent.ReadMember(property, default), ["Kind", "Target", "Name", "Text", "Checked", "SelectedIndex",
                            "RowIndex", "ColumnIndex", "ColumnName", "OldText", "OldValue", "X", "Y", "CanvasRevision",
                            "Button", "Key", "Shift", "Control", "Alt", "DeltaX", "DeltaY", "ClientWidth", "ClientHeight"]);
                case BasicUiCanvas canvas:
                    return DescribeUiFields(name, type, UiBindings.CanvasType, UiBindings.CanvasType,
                        property => canvas.ReadMember(property, default), ["Width", "Height", "Revision", "IsWebPage", "WebUrl"]);
                case BasicMapView map:
                    return DescribeMapFields(name, type, map, MapBindings.ViewType,
                        ["Canvas", "Longitude", "Latitude", "Zoom", "Projection", "Basemap", "Attribution", "Background", "LayerCount", "Layers", "Selection"]);
                case BasicMapLayer layer:
                    return DescribeMapFields(name, type, layer, MapBindings.LayerType,
                        ["Name", "Visible", "Opacity", "FeatureCount", "Fill", "Stroke", "StrokeWidth", "PointRadius", "GeoJson"]);
#endif
                case JsonValue json:
                    return DescribeJson(name, json.Element);
                case CsvTable csv:
                    return new DebugVariable(name, type, $"CsvTable ({csv.Rows} rows, {csv.Columns} columns)",
                        csv.Rows, true, (start, count) => ReadPage(csv.Rows, start, count,
                            row => new DebugVariable(IndexName(row), "String[]", $"String[{csv.Columns}]",
                                csv.Columns, true, (columnStart, columnCount) => ReadPage(csv.Columns,
                                    columnStart, columnCount, column => DescribeValue(IndexName(column), "String",
                                        csv.Cell(row, column, default))))));
                default:
                    return new DebugVariable(name, type, Format(value));
            }
        }

        private static DebugVariable DescribeNativeMcpFields(string name, string type, string value, params DebugVariable[] fields) =>
            new(name, type, value, fields.Length,
                ReadChildren: (start, count) => ReadPage(fields.Length, start, count, index => fields[index]));

        // These are model properties, so debugger inspection does not call a toolkit
        // or execute a user-defined binding getter.
        private static DebugVariable DescribeUiFields(string name, string type, string value, string modelType,
            Func<string, object?> read, string[] properties) =>
            new(name, type, value, properties.Length, ReadChildren: (start, count) => ReadPage(properties.Length, start, count,
                index => DescribeValue(properties[index], UiBindings.PropertyType(modelType, properties[index])!, read(properties[index]))));

#if !GEOBASIC_BROWSER
        private static DebugVariable DescribeMapFields(string name, string type, object map, string modelType, string[] properties) =>
            new(name, type, modelType, properties.Length, ReadChildren: (start, count) => ReadPage(properties.Length, start, count,
                index => DescribeValue(properties[index], MapBindings.PropertyType(modelType, properties[index])!,
                    ReadMapMember(map, properties[index], default))));
#endif

        // Another running execution may change a shared collection. Use one stable
        // snapshot for each page instead of reading a live size and then indexing it.
        private static IReadOnlyList<DebugVariable> DescribeListPage(BasicList list, int start, int count)
        {
            var values = list.Values.ToArray();
            return ReadPage(values.Length, start, count, index =>
                DescribeValue(IndexName(index), list.ElementType, values[index]));
        }

        private static IReadOnlyList<DebugVariable> DescribeDictionaryPage(BasicDictionary dictionary,
            int start, int count)
        {
            var entries = dictionary.Entries.ToArray();
            return ReadPage(entries.Length, start, count, index =>
            {
                var entry = entries[index];
                var fields = new[]
                {
                    DescribeValue("Key", dictionary.KeyType, entry.Key),
                    DescribeCell("Value", entry.Value)
                };
                return new DebugVariable(IndexName(index), "Entry", Format(entry.Key), fields.Length,
                    ReadChildren: (childStart, childCount) => ReadPage(fields.Length, childStart, childCount,
                        child => fields[child]));
            });
        }

        private static DebugVariable DescribeFields(string name, string type, string value,
            IReadOnlyList<KeyValuePair<string, Cell>> fields) => new(name, type, value, fields.Count,
            ReadChildren: (start, count) => ReadPage(fields.Count, start, count,
                index => DescribeCell(fields[index].Key, fields[index].Value)));

        private static DebugVariable DescribeJson(string name, JsonElement value)
        {
            const string type = "JsonValue";
            if (value.ValueKind == JsonValueKind.Array)
            {
                int length = value.GetArrayLength();
                return new DebugVariable(name, type, $"JSON array ({length} items)", length, true,
                    (start, count) => ReadPage(length, start, count, index => DescribeJson(IndexName(index), value[index])));
            }
            if (value.ValueKind == JsonValueKind.Object)
            {
                var properties = value.EnumerateObject().ToArray();
                return new DebugVariable(name, type, $"JSON object ({properties.Length} properties)",
                    properties.Length, ReadChildren: (start, count) => ReadPage(properties.Length, start, count,
                        index => DescribeJson(properties[index].Name, properties[index].Value)));
            }
            return new DebugVariable(name, type, value.GetRawText());
        }

        private static string IndexName(int index) => $"[{index.ToString(CultureInfo.InvariantCulture)}]";

        private static IReadOnlyList<DebugVariable> ReadPage(int total, int start, int count,
            Func<int, DebugVariable> describe)
        {
            start = Math.Clamp(start, 0, total);
            int remaining = total - start;
            count = count > 0 ? Math.Min(count, remaining) : remaining;
            return Enumerable.Range(start, count).Select(describe).ToArray();
        }
    }
}
