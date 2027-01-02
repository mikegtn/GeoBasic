using System.Collections.Concurrent;

namespace GeoBasic.Core;

/// <summary>A backend-neutral, immutable description of an element in a UI tree.</summary>
public sealed record UiControlSnapshot(long Id, string Kind, string Name, string Text, bool Enabled,
    bool Visible, bool Checked, string Orientation, int Width, int Height, IReadOnlyList<UiControlSnapshot> Children,
    int Row = 0, int Column = 0, int RowSpan = 1, int ColumnSpan = 1, int Spacing = 6,
    IReadOnlyList<string>? Items = null, IReadOnlyList<string>? Columns = null,
    IReadOnlyList<IReadOnlyList<string>>? Rows = null, int SelectedIndex = -1, long SelectionRevision = 0,
    IReadOnlyList<int>? EditableColumns = null, long GridRevision = 0,
    string? CanvasPng = null, long CanvasRevision = 0, int CanvasWidth = 0, int CanvasHeight = 0,
    string? CanvasWebUrl = null, string? CanvasWebHtml = null, bool TrackInput = false)
{
    /// <summary>Whether this container and the elements it holds resize with the window.</summary>
    public bool Responsive { get; init; }

    /// <summary>Whether to arrange this horizontal stack in successive rows.</summary>
    public bool Wrap { get; init; }

    /// <summary>Whether this layout contains a wrapping stack and must measure height at its assigned width.</summary>
    public bool HeightDependsOnWidth { get; init; }

    /// <summary>Whether this container needs the sizing rules below: it is responsive, or holds a container which is.</summary>
    public bool ResponsiveLayout { get; init; }

    /// <summary>Whether Width and Height are starting sizes that the layout may change.</summary>
    public bool Flexible { get; init; }

    /// <summary>This element's share of a stack's spare length. Zero keeps its own size.</summary>
    public int Grow { get; init; }

    /// <summary>Fill, Center or Top: how the element uses the height it is given. Null leaves the choice to the toolkit.</summary>
    public string? VerticalFit { get; init; }

    /// <summary>Each Grid column's share of the spare width. Zero keeps the column at its content's size.</summary>
    public IReadOnlyList<int>? ColumnWeights { get; init; }

    /// <summary>Each Grid row's share of the spare height. Zero keeps the row at its content's size.</summary>
    public IReadOnlyList<int>? RowWeights { get; init; }
}

/// <summary>The complete state supplied to a UI toolkit adapter.</summary>
public sealed record UiWindowSnapshot(string Title, int Width, int Height, UiControlSnapshot Root)
{
    public bool TrackResize { get; init; }
}

/// <summary>An event from a toolkit. Window events have no element id.</summary>
public sealed record UiBackendEvent(string Kind, long? ElementId = null, string? Text = null, bool? Checked = null,
    int? SelectedIndex = null, long? SelectionRevision = null,
    int? RowIndex = null, int? ColumnIndex = null, long? GridRevision = null,
    int? X = null, int? Y = null, long? CanvasRevision = null,
    string? Button = null, string? Key = null, bool Shift = false, bool Control = false, bool Alt = false)
{
    public double DeltaX { get; init; }
    public double DeltaY { get; init; }
    public long HoverId { get; init; }
    public int? ClientWidth { get; init; }
    public int? ClientHeight { get; init; }
}

/// <summary>Text to show while a particular canvas hover is current.</summary>
public sealed record UiTooltipRequest(long ElementId, long HoverId, string Text);

public sealed record UiDialogRequest(string Kind, string Title, string Message,
    [property: System.Text.Json.Serialization.JsonIgnore] CancellationToken Cancellation = default);

/// <summary>A single portable input-mask position. Literal positions are fixed.</summary>
public sealed record UiMaskToken(string Kind, string? Literal = null);

/// <summary>Secret input is returned solely to the requesting caller, never as a UI change event.</summary>
public sealed record UiSecretDialogRequest(string Title, string Message, IReadOnlyList<UiMaskToken> Tokens,
    bool IndividualCells = false, bool Conceal = true,
    [property: System.Text.Json.Serialization.JsonIgnore] CancellationToken Cancellation = default)
{
    public bool IsValid(string value) => UiInputMask.IsValid(Tokens, value);
}

/// <summary>
/// A toolkit adapter. Adapters own their toolkit's event loop and never execute
/// GeoBasic code on that thread. NextEvent returns events to the program thread.
/// Open and Update receive complete snapshots; Close and Dispose must be idempotent.
/// </summary>
public interface IUiBackend : IDisposable
{
    void Open(UiWindowSnapshot window);
    void Update(UiWindowSnapshot window);
    UiBackendEvent? NextEvent(TimeSpan timeout, CancellationToken cancellationToken);
    void ShowTooltip(UiTooltipRequest request) { }
    string ShowDialog(UiDialogRequest request) => throw new NotSupportedException("This UI backend does not support dialogs.");
    string? ShowSecret(UiSecretDialogRequest request) => throw new NotSupportedException("This UI backend does not support secret dialogs.");
    void Close();
}

/// <summary>
/// Register backend factories before executing a GeoBasic program. The same
/// model and XML descriptions can then use the toolkit by its registered name.
/// </summary>
public static class UiBackends
{
#if GEOBASIC_BROWSER
    public static IReadOnlyList<string> Names => ["Headless"];

    internal static IUiBackend Create(string name) =>
        name.Equals("Headless", StringComparison.OrdinalIgnoreCase) ? new HeadlessUiBackend()
            : throw new InvalidOperationException("The browser runtime only supports Headless windows.");
#else
    private static readonly ConcurrentDictionary<string, Func<IUiBackend>> Factories =
        new(StringComparer.OrdinalIgnoreCase);

    static UiBackends()
    {
        Factories["Headless"] = () => new HeadlessUiBackend();
        Factories["Terminal"] = () => new TerminalUiBackend();
        Factories["Tk"] = () => new TkUiBackend();
        Factories["GTK"] = PythonUiBackend.Gtk;
        Factories["GNOME"] = PythonUiBackend.Gtk;
        Factories["Qt"] = PythonUiBackend.Qt;
        Factories["KDE"] = PythonUiBackend.Qt;
        if (OperatingSystem.IsWindows())
            Factories["Windows"] = () => OperatingSystem.IsWindows() ? new Win32UiBackend() : throw new PlatformNotSupportedException();
    }

    public static IReadOnlyList<string> Names => Factories.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray();

    public static void Register(string name, Func<IUiBackend> factory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(factory);
        if (name.Equals("Native", StringComparison.OrdinalIgnoreCase) || !Factories.TryAdd(name, factory))
            throw new ArgumentException($"A UI backend named '{name}' is already registered.", nameof(name));
    }

    internal static string Resolve(string name)
    {
        if (name.Equals("Native", StringComparison.OrdinalIgnoreCase))
        {
            if (OperatingSystem.IsWindows()) return "Windows";
            if (Factories.ContainsKey("Tk")) return "Tk";
            throw new InvalidOperationException("No native UI backend is registered on this platform. Select a registered backend explicitly.");
        }
        return Factories.Keys.FirstOrDefault(candidate => candidate.Equals(name, StringComparison.OrdinalIgnoreCase)) ??
            throw new InvalidOperationException($"UI backend '{name}' is not registered on this platform.");
    }

    internal static IUiBackend Create(string name) => Factories[Resolve(name)]();
#endif

    private sealed class HeadlessUiBackend : IUiBackend
    {
        private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Open(UiWindowSnapshot window) { }
        public void Update(UiWindowSnapshot window) { }
        public string ShowDialog(UiDialogRequest request) => request.Kind switch
        {
            "Message" => "OK",
            "Confirm" => "Cancel",
            _ => string.Empty
        };
        public string? ShowSecret(UiSecretDialogRequest request) => null;

        public UiBackendEvent? NextEvent(TimeSpan timeout, CancellationToken cancellationToken)
        {
            try { closed.Task.WaitAsync(timeout, cancellationToken).GetAwaiter().GetResult(); }
            catch (TimeoutException) { }
            return null;
        }

        public void Close() => closed.TrySetResult();
        public void Dispose() => Close();
    }
}
