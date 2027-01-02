namespace GeoBasic.Core;

/// <summary>
/// Scope a single synchronous invocation of a reviewed form in a worker.
/// A fresh invocation reconstructs the bound tree before polling one input.
/// The host is responsible for rejecting events from earlier page revisions.
/// </summary>
public sealed class BrowserUi : IDisposable
{
    [ThreadStatic] private static BrowserUi? current;
    private readonly string name, kind;
    private readonly int index, x, y;
    private UiWindowSnapshot? latest;
    private bool attached;

    private BrowserUi(string name, string kind, int index, int x, int y)
    {
        this.name = name;
        this.kind = kind;
        this.index = index;
        this.x = x;
        this.y = y;
    }

    internal static bool Active => current is not null;
    public bool Consumed { get; private set; }
    public UiWindowSnapshot Window => latest ?? throw new InvalidOperationException("No Browser window was shown.");

    public static BrowserUi Begin(string controlName = "", string kind = "", int selectedIndex = -1,
        int x = -1, int y = -1)
    {
        if (Active) throw new InvalidOperationException("A Browser form is already running.");
        if (controlName is null || controlName.Length > 128 || controlName.Any(char.IsControl) ||
            !((x == -1 && y == -1) || (kind == "Click" && x >= 0 && y >= 0)) ||
            !((controlName == "" && kind == "" && selectedIndex == -1) ||
              (controlName != "" && kind == "Click" && selectedIndex == -1) ||
              (controlName != "" && kind == "Change" && selectedIndex >= 0)))
            throw new ArgumentException("Expected no input, a button or canvas click, or a grid selection.");
        return current = new BrowserUi(controlName, kind, selectedIndex, x, y);
    }

    internal static IUiBackend CreateBackend(string backend)
    {
        if (!backend.Equals("Browser", StringComparison.OrdinalIgnoreCase) || current is not { attached: false } run)
            throw new InvalidOperationException("A Browser invocation supports one window.");
        run.attached = true;
        return new Adapter(run);
    }

    public void Dispose()
    {
        if (current == this) current = null;
    }

    // Search only interactive subtrees. Names are unique within a GeoBasic window.
    private UiControlSnapshot? Find(UiControlSnapshot node)
    {
        if (!node.Enabled || !node.Visible) return null;
        if (node.Name == name) return node;
        foreach (var child in node.Children)
            if (Find(child) is { } match) return match;
        return null;
    }

    private UiControlSnapshot Target(UiWindowSnapshot window)
    {
        if (Find(window.Root) is { } target &&
            (kind == "Click" && target.Kind == "Button" && x == -1 ||
             kind == "Click" && target.Kind == "Canvas" && x >= 0 && x < target.Width && y < target.Height ||
             kind == "Change" && target.Kind == "DataGrid" && target.Rows is { } rows && index < rows.Count))
            return target;
        throw new InvalidOperationException("The Browser input has no matching enabled control or row.");
    }

    private sealed class Adapter(BrowserUi run) : IUiBackend
    {
        private UiControlSnapshot? original;

        public void Open(UiWindowSnapshot window)
        {
            if (run.kind != "") original = run.Target(window);
            run.latest = window;
        }

        public void Update(UiWindowSnapshot window) => run.latest = window;

        public UiBackendEvent? NextEvent(TimeSpan timeout, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (current != run || run.Consumed || timeout != TimeSpan.Zero)
                throw new InvalidOperationException("This Browser input is no longer available.");
            if (original is null) return null;
            // Refresh can replace or disable a control between Show and NextEvent.
            // Never apply the old position to a different row.
            var target = run.Target(run.Window);
            if (target.Id != original.Id || target.GridRevision != original.GridRevision ||
                target.Kind == "Canvas" && (target.Width != original.Width || target.Height != original.Height) ||
                run.kind == "Change" && target.GridRevision == 0 &&
                (!target.Columns!.SequenceEqual(original.Columns!) ||
                 !target.Rows![run.index].SequenceEqual(original.Rows![run.index])))
                throw new InvalidOperationException("The Browser input refers to an outdated control or row.");
            run.Consumed = true;
            if (target.Kind == "Canvas")
                return new UiBackendEvent("Click", target.Id, X: run.x, Y: run.y);
            return run.kind == "Click" ? new UiBackendEvent("Click", target.Id)
                : new UiBackendEvent("Change", target.Id, SelectedIndex: run.index,
                    SelectionRevision: target.SelectionRevision + 1, GridRevision: target.GridRevision);
        }

        public void Close() => original = null;
        public void Dispose() => Close();
    }
}

internal sealed partial class BasicUiWindow
{
    // Only the scoped Browser adapter may poll. Headless windows cannot wait in a worker.
    internal BasicUiEvent? PollBrowserEvent(TimeSpan timeout, CancellationToken cancellation,
        IUiBindingContext context, SourceSpan span)
    {
        if (timeout != TimeSpan.Zero || !requestedBackend.Equals("Browser", StringComparison.OrdinalIgnoreCase))
            throw BrowserHost.Unavailable(span);
        cancellation.ThrowIfCancellationRequested();
        if (backend is not { } active) return null;
        Refresh(context, span);
        UiBackendEvent? item = null;
        InvokeBackend(() => item = active.NextEvent(TimeSpan.Zero, cancellation), span);
        if (item is null) return null;
        if (item.ElementId is not long id || Root.Find(id) is not { } target)
            throw new BasicException(span, "The Browser input target is no longer present.");
        if (item.SelectedIndex is int index)
        {
            if (item.SelectionRevision is long revision) target.AcknowledgeSelection(revision);
            target.ApplyInput("SelectedIndex", (long)index, context, span);
        }
        var result = new BasicUiEvent(item.Kind, target,
            (string)target.ReadMember(target.IsSelectionControl ? "SelectedText" : "Text", span)!,
            (bool)target.ReadMember("Checked", span)!, item.SelectedIndex ?? -1, x: item.X, y: item.Y);
        Refresh(context, span);
        return result;
    }
}
