# GeoBasic for Visual Studio Code

This extension provides editing, IntelliSense and source-level debugging for GeoBasic `.bas` files. The packaged extension includes the GeoBasic command line runtime.

## Installation

Install Visual Studio Code 1.85 or later and the .NET 10 runtime. The 0.53 DLLs also need ASP.NET Core Runtime 10 for all commands, including checking and debugging. The .NET 10 SDK includes both runtimes. The self-contained portable and MSIX commands include their own runtimes.

In VS Code, choose **Extensions: Install from VSIX...** in the Command Palette and select the packaged GeoBasic VSIX. Alternatively, use:

```powershell
code --install-extension .\geobasic-0.53.0.vsix
```

Version 0.53.0 bundles both GeoBasic 0.53.0 compilers. The default is `runtime/geobasic.dll`, launched with `dotnet`. It uses the self-hosted compiler for source checking and compilation. The included `runtime/geobasic-cs.dll` uses the C# reference compiler. To select the reference compiler or a separately installed executable or DLL, set **GeoBasic: Runtime Path** in VS Code settings. On an Arm64 machine, use the native Arm64 .NET runtime. The Windows MSIX installer registers both `geobasic` and `geobasic-cs` execution aliases. The installed, portable and bundled extension runtimes share the central compiled-module store.

## Decimal and Data in GeoBasic 0.53

Write `0.10D` for Decimal and `0.10` for Double. `ToDecimal("12.34")` accepts invariant text. Keep monetary arithmetic in Decimal and convert to Double explicitly only if a loss of precision is acceptable. Hover over `Decimal?` for help with missing amounts. Type `values.` after a Decimal array to find `Filter`, `Map`, `Any`, `All`, `Sort`, `Sum` and `Average`.

The 0.53.0 extension bundles `modules/Data.blc`. If you override **GeoBasic Runtime Path**, use a matching 0.53 build. Run `geobasic query-modules` with that compiler to see which Data module it finds. Import completion, member hints, hover and signatures use the selected module's declarations. With checking enabled, saving a file that mixes Decimal and Double in one calculation reports the compiler diagnostic in Problems.

Start an empty `.bas` file and choose one snippet. Replace the file path and exact column heading using Tab. The defaults match the files in `tests/fixtures/m0-data` when that directory is the working directory.

| Prefix | Example |
| --- | --- |
| `datacsv` | Read `small.csv` and convert Amount to Decimal. |
| `dataexcel` | Read the Small worksheet in `tokens-1900.xlsx` with headings on row 1. |
| `datagrid` | Show the first 50 accepted rows and first 50 diagnostics in separate read-only grids. Choose Headless instead of Native to run without opening a window. |
| `datagroups` | Bind totals by Key alongside the first group's payments. Both grids show at most 50 rows. |
| `databatches` | Read a CSV in batches, sum accepted amounts in source order and close the reader in Finally. |

Each example totals **all accepted rows**. The sample subtotal is 0.30 with one unpriced row. Use `result.Diagnostics[0].Code` for its reason and `result.RejectedRow(0).Raw("Amount")` for the original token and position. Check the rejection count before indexing. `Preview` limits displayed rows after the file has been loaded. `Data.BindTable` displays a snapshot. Call it again to replace the view.

## XML and web pages in GeoBasic 0.52

The extension bundles `Xml.blc` and `HttpApi.blc` with both compilers. In an empty file, type `xmlfields` for a dictionary edit or `xmlpage` for a GET handler. The page snippet expects an HTML document written as well-formed XML in `page.xml` beside the program. Type `Xml.` for the module members and `HttpApi.` for page and service routines. To run an application that answers browser requests, use `serve` in the integrated terminal. **Run Active File** is for ordinary programs.

From a GeoBasic checkout, run `geobasic serve examples/departure-board.bas --port 8080` with the 0.53 command. Open [the board](http://127.0.0.1:8080/board), select a train and press **Show departure**. The [page guide](https://github.com/mikegtn/GeoBasic/blob/v0.53.0/docs/http-server.md#updating-part-of-a-page) explains how to use the same browser script with another form.

## Editing and running

Open a `.bas` file. VS Code selects GeoBasic as the language mode.

- Case-insensitive syntax highlighting for the language's declarations, control flow, literals, comments, operators, native types and standard library calls.
- Completion (Ctrl+Space) for keywords, types, all 195 standard library routines, local variables, routines, user types and imported source and compiled module declarations.
- Member completion (type a dot) for known modules, enums, arrays, records, classes and interfaces, including inherited members, array elements and receiver-style routines.
- Contextual hover help and argument hints (Ctrl+Shift+Space) for standard library and user-defined routines.
- Colours, completion and hover help for the expressions inside text such as `$"Platform {number}"` (GeoBasic 0.48).
- Snippets for common declarations and control structures, including `Select Case` (type `selectcase`), `If` with `ElseIf` (type `ifelse`) and `Const` (type `const`).
- **GeoBasic: Run Active File** executes a saved source file in an integrated task terminal.
- **GeoBasic: Check Active File** checks syntax and types, including imported modules. Diagnostics appear in the Problems panel. Automatic checking of opened and saved files is enabled by default through `geobasic.checkOnSave`.

GeoBasic 0.42 also provides `CheckFile(path)` and `CompileFile(sourcePath, outputPath)` for checking and compiling programs from GeoBasic code. Both routines have completion and signature help. The [graphical compiler example](https://github.com/mikegtn/GeoBasic/blob/v0.53.0/examples/compiler-gui.bas) uses them from a native window.

The editor infers straightforward declarations, such as `Dim train = New Train()` and `Dim values = numbers.Append(4)`. Completion is based on a lexical index of live source and validated declaration metadata from compiled modules. Named imports prefer local compiled `.blc` files, then local source, then the central module store. Quoted imports select the exact file requested. Modules installed through `geobasic install-module` appear in Import completion and expose their compiled declarations, member help and signatures without source files. Updates and removals are reflected when completion is requested. Compiled modules and their imported dependencies can provide completion, hover help and signatures without their original source files. Incomplete or invalid imported files may be reported by the runtime in the Problems panel. Complex expression inference remains limited.

For GeoBasic 0.51, the editor recognises `Delegate Function`, `AddressOf` and anonymous functions. Inside `Function(zones) Captures(rate As Integer) As Fare`, it takes the type of `zones` from `Fare.Invoke` and shows `rate` as a read-only copy. Other locals from the enclosing routine stay outside the completion list. Type a dot after a function value for `Invoke` and its argument hints.

Routines that accept a first argument can also be called using receiver syntax. Type a dot after a known receiver to see compatible routines, including shortened array names. The receiver is omitted from the displayed parameter list.

```basic
Dim greeting = "Hello"
Print greeting.Len()
Dim numbers = New Integer[2]
Dim extended = numbers.Append(42)
Print extended.Sum()
```

The function-call forms `Len(greeting)`, `ArrayAppend(numbers, 42)` and `Sum(extended)` remain available. Existing class members take precedence.

## Optional native libraries

Use `Import Math` for numerical and statistical routines such as `Math.Hypot`, `Math.Mean`, `Math.NormalCdf` and `Math.LinearRegression`. Use `Import Inference` for `Inference.Query`, `Inference.Chat` and their endpoint and MCP-enabled variants. Use `Import Map` for geographic maps and coordinate transformations. Use `Import Credentials` for `Credentials.Read`, `Credentials.Save` and `Credentials.Remove`, which keep secrets in the credential store of the operating system (GeoBasic 0.47 or later). These modules have completion, hover help and overload signatures without separate `.bas` module files. A matching local file still takes precedence. Text and JSON inference responses retain their existing String and JsonValue member completion.

`Inference.Stream` and `StreamAt` return an `InferenceStream` with `Read()` returning String?, `Result` returning JsonValue, and `Close()`. `Inference.Conversation` and its restore and endpoint variants return an `InferenceConversation` with typed `Ask`, `AskJson`, `AskWithTools`, `Stream`, `History`, `TurnCount` and `Reset` members. `Inference.QueryJson`, `ChatJson`, `Models` and their endpoint variants return JsonValue. Completion, hover help, overload signatures and inferred member types are supported for all these routines.

Local inference is available through `Inference.LocalHardware`, `LocalPrepare`, `LocalModels`, `LocalDownload`, `LocalQuery`, `LocalChat` and `LocalStream`. Signature help exposes optional hardware selection (`Auto`, `CPU`, `GPU` or `NPU`) and the chat and stream token limits. `LocalHardware` discovers execution providers and their status. `LocalPrepare` explicitly downloads and registers available providers, including changes to installed Windows ML components. Omit its argument to prepare all available providers or pass a discovered provider name, such as `WebGpuExecutionProvider`. Registration may need to be repeated when a new inference worker starts. Model discovery includes available hardware variants and cache status. Use `LocalDownload` to cache a model explicitly before generating a response. The local chat result includes the hardware variant and execution provider selected by the backend.

These routines require a Python environment with the Foundry Local SDK (`foundry-local-sdk-winml==1.2.4` on Windows or `foundry-local-sdk==1.2.4` on other supported platforms). Set `GEOBASIC_INFERENCE_PYTHON` to that environment's Python executable before opening VS Code, and optionally set `GEOBASIC_INFERENCE_CACHE` to select the model cache directory. If the SDK is unavailable, the runtime reports the missing backend. Preparing hardware and downloading models remain explicit program operations.

`Map.Create(width, height)` and `Map.Attach(canvas)` return a `MapView`. The editor exposes typed member completion for `AddGeoJson`, `LoadGeoJson`, layer ordering, display projections, basemaps, viewport navigation, coordinate conversion, selection and rendering. `MapLayer` exposes visibility, opacity and style parameters, including per-feature overrides. `Map.Project(x, y, sourceCRS, targetCRS)` returns a `Double[]` coordinate pair. `LeafletHtml()` returns a standalone browser map and `SaveLeaflet(path)` writes it to a file. Runtime debugging can inspect stored map and layer properties.

## Generics and collections

Use `Of` to specify generic types and call arguments, for example `New Box(Of String)("Bath")`, `Identity(Of Integer)(42)` or `box.Convert(Of Integer)(42)`. When input argument types are known, the editor also infers type arguments for constructors, routines and generic instance methods, such as `New Box("Bath")`, `Identity(42)` and `box.Convert(42)`. The editor substitutes concrete types in member completions, signatures and hover help, including declarations from compiled-only modules. Inference covers straightforward known types, arrays and constructed types. List and dictionary members and index types participate in completion and contextual help. `ArrayLen(array)` and `array.Len` expose a nullable Integer length, distinguishing zero from Nothing.

Generic interfaces support constructed type arguments and inheritance. Type parameters may carry named constraints, `Class`, `Structure`, or `New`, using `Of T As IShape` or `Of T As {IShape, New}`. Completion within a generic body includes members provided by named constraints. Signature hints display constraints and specialize inherited, virtual, abstract and interface generic methods against the receiver's type. The runtime checks the constraint and dispatch rules when the source is checked or run.

Use `For Each` to traverse arrays, lists and dictionaries. The `foreach` snippet inserts the loop structure. Within the loop body the editor offers completions and hover help for the inferred iterator type, or the type specified using `As`. Dictionary iteration exposes read-only `Key` and `Value` properties on the typed entry.

```basic
Dim places = New Dictionary(Of String,Integer)()
places.Add("Bath", 42)
For Each entry In places
    Print entry.Key
    Print entry.Value
Next entry
```

## Databases and nullable text

Completion and signature hints cover `Database`, `DBQuery` and `DBValue`, including their constructors, connection capabilities, query builders and CRUD methods. Explicit result types such as `db.Select(Of Station[])(query)` and `db.Select(Of List(Of Station))(query)` provide typed member completion for projected rows, including classes declared in compiled modules. An untyped Select returns a list of row dictionaries. `String?` is recognised in declarations, type arguments and completion, and supports explicit conversions.

The bundled SQLite, PostgreSQL, MySQL and SQL Server drivers work with source and compiled programs. Select `SQLite`, `PostgreSQL`, `MySQL` or `SQLServer` when constructing a Database. Debugging can inspect typed rows and database scalar metadata, including SQL NULL and provisional values within Transaction blocks. Debugger inspection uses stored values and leaves database queries to the program. Check SupportsReturning for native inserted-row results.

The editor supports immutable `DBColumn`, `DBTable` and `DBMigration` definitions, schema operations and the `DBQuery.Alias`, `InnerJoin`, `LeftJoin` and `ProjectAs` builders. Their constructors, fluent return types, signatures and contextual documentation are available in source and compiled-module imports. The debugger can inspect stored schema definitions and migration metadata.

`DBExpr` supports completion for comparisons, Boolean composition, membership, ranges, NULL tests, aggregates and subqueries. The editor provides contextual help and signatures for grouped `DBQuery` projections, `GroupBy`, `Having`, aggregate ordering and expanded Where overloads. Explicit generic Select and SelectOne results retain their typed member completion.

Analytic query builders have completion, contextual help and signature hints for common table expressions (`DBQuery.With`), set operations (`Union`, `UnionAll`, `Intersect`, `Except`), and window functions (`DBQuery.Window`, `DBExpr.Over` and `DBExpr.Window`). The native `DBWindow` type has fluent members for partitioning, ordering and row frames. Typed projections retain member completion, and the debugger exposes stored query and window definitions. Use `db.SupportsAnalyticQueries` to check the driver's support.

The Spreadsheet driver opens or creates `.xlsx` and `.ods` files. Query worksheet tables using sanitised headers, `_Row` and `_RowTitle`, or the associated `_Cells` tables using `Address`, `Row`, `Column`, `Value`, `Formula`, `RowTitle` and `ColumnTitle`. The `_Sheets` table maps original sheet names to their query table names. Query results use the existing DBValue and typed object mapping APIs. Structured writes use `_Row` or `Address` to retain workbook coordinates and participate in `Transaction` and savepoints.

`Database.SupportsFormulaEvaluation` and `Recalculate()` have completion, contextual help and signature hints. Formula evaluation runs when a workbook opens and when cells change. Set `Formula` in the cell table through a DBValue string such as `=SUM(B2:B5)`, or set `Value` for a literal cell. The driver saves recalculated caches alongside committed edits. Unsupported formulas and invalid references produce spreadsheet error values.

Completion and signature help also cover `CreateWorksheet(name [, headers])`, `FormatRange(sheet, range, formatting)`, `SetSharedFormula(sheet, range, formula)`, `SetArrayFormula(sheet, range, formula)` and `ClearArrayFormula(sheet, range)`. Use original worksheet names and A1-style ranges. Formatting accepts a `Dictionary(Of String,String)` with portable options such as `Bold`, `FontColor`, `FillColor`, `HorizontalAlignment` and `NumberFormat`. Shared formulas adjust relative references across the specified range. Array formulas calculate a fixed rectangular output; the group must be cleared before individual output cells can be edited. These operations participate in `Transaction` and savepoints.

## Asynchronous routines

Use the `async` snippet for `Async(Sender(arguments) As Integer?, Handler)`. Completion suggests sender routines and instance methods, with signature hints for their argument lists, result types and compatible completion handlers. The sender runs on a worker, and the completion handler receives the result on the scheduling execution thread. A Sub supplies Nothing to a compatible result type. Syntax, signature help and contextual help are available in source and compiled-module imports.

The `wait` snippet provides the equivalent blocking form `Wait(Sender(arguments) As Integer?, Handler, Seconds(60))`. The optional timeout defaults to 60 seconds. Wait supplies sender and handler completion, result type hints and timeout signature help.

The `watch` snippet provides `Watch(path, Handler, Seconds(60))`, which calls a handler when a file or directory changes. Completion suggests handlers that accept a String, in this form and in `path.Watch(Handler)`. From GeoBasic 0.48, a last argument of `True` includes subdirectories.

During debugging, Async senders appear as separate threads in Call Stack. Set a breakpoint inside a sender or method, then select the suspended thread to inspect its parameters, object and local variables. Step Into at the scheduling statement can enter the sender's first source statement. Step Over, Step Into and Step Out apply to the selected thread. Sender failures propagate to the scheduling execution as runtime exceptions.

## HTTP requests

Native `HttpGet`, `HttpPut`, `HttpPost`, `HttpDelete` and `HttpRequest` routines have highlighting, completion, signature help and hover documentation, including optional content types and request header dictionaries. `HttpBasicAuth` and `HttpBearerAuth` generate Authorization header values. Use `HttpRequest` for a typed `HttpResponse` with read-only address, status, body and header properties, and the query values of its address. Completion and contextual help expose these members in ordinary code and Async completion handlers.

`JsonSerialize(value)` serialises a typed value to JSON text. `JsonDeserialize(Of T)(source)` accepts text or a JsonValue and returns the specified type. The editor provides type completion, contextual signatures and member completion on the deserialised value, including for user types imported from compiled modules.

The native `API` class provides constructor hints, typed completion and documentation for endpoint configuration, authentication, HTTP requests, OpenAPI discovery and MCP connections. Classes inheriting API receive the same member completion in source and compiled-module imports. The protected overridable `Call` member is available in derived-class contexts. `AuthToken` is a write-only property and is excluded from ordinary object mapping and stored debugger fields.

## MCP servers

The native `MCPServer`, `MCPTool`, `MCPPrompt` and `MCPResource` types support highlighting, typed member completion and signature help. The editor supplies the static discovery and invocation members, and recognises named tool calls as String-returning methods. Dynamic tool names and argument schemas are discovered by the running program from its configured server.

`BinaryData`, `MCPBinary`, `MCPBinaryCount`, `ReadBinary`, `MCPServer.CallBinary` and `MCPServer.ReadResourceBinary` provide typed help for binary media. `BinaryData.ToCanvas()` is inferred as a UICanvas, so image data received from MCP immediately exposes drawing and display methods.

## User interfaces

`UIWindow`, `UIElement` and `UIEvent` provide typed completion, constructor and method signatures, and contextual help for the abstract UI API. `UIElement.Bind` exposes its one-way and two-way binding forms through signature help. Window and element properties can be inspected while debugging. UI descriptions can be saved and edited as XML files and loaded through `UIWindow.LoadFile`. Select Windows, Tk, GTK (GNOME) or Qt (KDE) when constructing a window.

Completion, signature help and debugging also cover MenuBar, Grid, ListBox, ComboBox and DataGrid properties through UIElement, native ShowDialog calls, BindItems and BindRows collection projections, and selection events. The Python adapters require the corresponding toolkit in the runtime's Python environment. Set `GEOBASIC_PYTHON`, `GEOBASIC_GTK_PYTHON` or `GEOBASIC_QT_PYTHON` in the environment inherited by VS Code to select the appropriate Python executable.

`New UICanvas(width, height)` provides a toolkit-neutral drawing surface. Assign it to a Canvas element's `Canvas` property and call `window.Refresh()` after drawing. The editor supports drawing, transformation, image I/O and pixel inspection signatures, including inferred types for cloned canvases and the Canvas property. UIEvent exposes nullable logical `X`, `Y` and `CanvasRevision` values for canvas clicks. The native debugger exposes canvas dimensions and revision.

Web presentation is available through `LoadWebPage(url)`, `LoadHtml(html)` and `CloseWebPage()`. Completion and debugger inspection include `IsWebPage` and nullable `WebUrl`.

`UIWindow.ShowSecret(title, message [, mask [, individualCells [, conceal]]])` returns a String? value with Nothing indicating cancellation. Editor help describes the mask tokens, optional separate cells and concealment. The Password, Secret and MFA kinds are also supported by ShowDialog.

`UIElement.BindQuery` exposes completion and signatures for database-backed DataGrid, ListBox and ComboBox controls. It binds an open Database and a DBQuery with explicit projected output columns. A list or combo box requires one column.

```basic
Dim totals = New DBQuery("stations").GroupBy("region").ProjectAs("region", "Region").Aggregate("SUM", "platforms", "Platforms")
Dim ranked = New DBQuery("totals").With("totals", totals).ProjectAs("Region", "Region").ProjectAs("Platforms", "Platforms").Window("RANK", "*", "Place", New DBWindow().OrderBy("Platforms", True))
grid.BindQuery(db, ranked, Seconds(1))
```

The controls display committed query results and update when the program pumps events with NextEvent, shows the window or calls Refresh. The optional polling interval defaults to one second. Zero disables periodic polling. CRUD routines in event handlers can update the database, and the subsequent refresh displays those changes. The same binding API works with all UI backends.

### Editable database grids

`UIElement.BindEditableQuery` enables two-way database bindings through explicit cell edit proposals. Supply a `DBTable` definition that matches the physical table and its primary key. The query must project the complete primary key directly and the editable column names must match its output labels. The editor provides completion and signature help for the binding, read-only `Editable` and `EditableColumns` properties and `UIEvent` cell metadata.

```basic
Dim schema = New DBTable("stations").Column("code", "String", False, 3).Column("platforms", "Integer").PrimaryKey("code")
Dim query = New DBQuery("stations").ProjectAs("code", "Code").ProjectAs("platforms", "Platforms")
grid.BindEditableQuery(db, query, schema, Split("Platforms", ","), Seconds(1))
Dim edit = grid.ProposeEdit(0, 1, "5")
Transaction
    grid.CommitEdit(edit)
End Transaction
window.Refresh()
```

Native editing supports double-clicking an editable cell or using F2 or Enter on a selected row. A confirmed edit produces a `CellEdit` event from `NextEvent` with the proposed `Text`, `RowIndex`, `ColumnIndex`, `ColumnName`, `OldText` and typed `OldValue`. `ProposeEdit` creates the equivalent event for programmatic editing. Check the event in your handler and call `CommitEdit` to store it.

The runtime checks the primary key, types, nullability and string lengths, together with stale database values and provider constraints. The optional `DBValue` argument to `CommitEdit` supplies a typed value, including SQL NULL. Calls made in a Transaction participate in its commit and rollback. The native grid displays committed data, and the program can call Refresh after the outer transaction completes.

For spreadsheet UI bindings, define the worksheet row table with `_Row` as its primary key or define its associated cell table with `Address` as its primary key. The query must project the key and the writable fields. Cell tables support editing the `Value` and `Formula` columns. A committed change recalculates dependent values and appears in bound controls on the next refresh.

### Database record forms and master-detail controls

`BindDetail` connects query-bound controls using projected master column names and physical detail query column names. The detail query follows the selected master row, and an unselected master displays no detail rows. `BindForm` maps descendant control names to the editable DataGrid's projected output labels. A form tracks the selected record, keeps a modified draft pinned to its original record and exposes `FormMode` and `FormDirty` to the editor and debugger.

```basic
detail.BindDetail(master, Split("Id", ","), Split("route_id", ","))
Dim fields = New Dictionary(Of String,String)()
fields.Add("stationName", "Name")
editor.BindForm(detail, fields)
Transaction
    editor.CommitForm()
End Transaction
window.Refresh()
editor.ReloadForm()
```

Press Insert or Delete on an editable DataGrid to request a `RowInsert` or `RowDelete` event. Programmatic equivalents `ProposeInsert` and `ProposeDelete` return UIEvent values. `BeginInsert`, `CommitForm`, `InsertRecord` and `DeleteRecord` expose signatures and contextual help for validation, primary key and relationship protection, and transaction-aware persistence. User handlers explicitly confirm and apply proposals. Refresh committed data before discarding a saved draft with `ReloadForm`.

## Exceptions

GeoBasic provides syntax highlighting, a `try` snippet, completion and contextual help for Try, Catch, Finally and Throw. Catch variables expose the immutable Exception properties `Message`, `Source`, `Line` and `Column`. They are available only within the Catch block.

The `transaction` snippet creates a Transaction / End Transaction block. The language service highlights the keywords, provides contextual help and respects nested transaction scopes. Breakpoints inside transactions expose provisional values in source and compiled programs. Buffered Print output becomes visible after the outermost transaction commits.

## Debugging

1. Save the program and its imported source files.
2. Set breakpoints in the VS Code editor gutter or press F9 on the relevant line.
3. Open Run and Debug and select GeoBasic, or create a `launch.json` entry as shown below.
4. Start debugging with F5. Use Continue, Step Over, Step Into or Step Out. Inspect scoped variables and the call stack in the Run and Debug view. Expand stored object fields, records, arrays, lists and dictionary entries in the Variables panel.

```json
{
    "version": "0.2.0",
    "configurations": [
        {
            "type": "geobasic",
            "request": "launch",
            "name": "Debug current GeoBasic source",
            "program": "${file}",
            "cwd": "${fileDirname}",
            "stopOnEntry": true
        },
        {
            "type": "geobasic",
            "request": "launch",
            "name": "Debug compiled program",
            "program": "${workspaceFolder}/main.blc",
            "cwd": "${workspaceFolder}",
            "stopOnEntry": true,
            "input": ["Bath", "42"]
        }
    ]
}
```

Both source programs and compiled bytecode are supported, including imported modules. Set `stopOnEntry` to false to continue to the first breakpoint. The working directory controls relative file operations. Source-file imports are still resolved relative to the importing file.

Use the **All Exceptions** and **Uncaught Exceptions** checkboxes in the Breakpoints section to pause at runtime errors and explicit Throw statements. The debugger shows the exception details and the call stack at the throw point, before the handler or cleanup block runs. Breakpoints on Try, Catch and Finally headers and ordinary statements work in source and compiled code.

Program output appears in the Debug Console. Programs using `ReadLine()` can receive predetermined input through the optional `input` array (one string per line) or `inputFile` path. Use the regular Run command for interactive terminal input. Words listed in the optional `args` array, such as `"args": ["Bath Spa", "4"]`, are returned by `Arguments()` (GeoBasic 0.48 or later).

Watch expressions are limited to visible stored variables, fields and constant array indices, such as `train.Destination` or `scores[0]`. Arbitrary expression execution and changes to program variables are outside the initial debugger's scope.

## Build from the repository

From the GeoBasic repository root, run the editor tests and build the VSIX.

```powershell
Push-Location vscode-extension
npm test
Pop-Location
./scripts/Build-VSIX.ps1 -OutputDirectory artifacts/geobasic-0.53.0/editor
```

The build packages the verified three-stage bootstrap in the default compiler and includes the separate C# reference compiler. The extension uses Node's built-in modules and the VS Code Extension API.
