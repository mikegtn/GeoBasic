using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using SkiaSharp;

namespace GeoBasic.Core;

/// <summary>Native Windows controls on an independent STA message-loop thread.</summary>
[SupportedOSPlatform("windows")]
internal sealed partial class Win32UiBackend : IUiBackend
{
    private const string ClassName = "GeoBasic.NativeWindow";
    private const string EditorClassName = "GeoBasic.CellEditor";
    private const string CanvasClassName = "GeoBasic.Canvas";
    private const string SecretClassName = "GeoBasic.SecretDialog";
    private const int EditorColumnId = 110, EditorValueId = 111, EditorOkId = 1, EditorCancelId = 2;
    private const uint WorkMessage = 0x8000 + 17, SelectionMessage = 0x8000 + 18;
    private const uint MouseWheel = 0x020a, MouseHorizontalWheel = 0x020e;
    private const uint WindowStyle = 0x00cf0000 | 0x02000000;
    private const int ChildStyle = 0x40000000 | 0x04000000;
    private const int TabStop = 0x00010000;
    private const int Padding = 12, ListViewFirst = 0x1000;
    private const int ShowNoActivate = 4;
    [ThreadStatic]
    private static Win32UiBackend? activeBackend;
    private static readonly WindowProcedure Procedure = DispatchWindowMessage;
    private static readonly WindowProcedure EditorProcedure = DispatchEditorMessage;
    private static readonly WindowProcedure CanvasProcedure = DispatchCanvasMessage;
    private static readonly WindowProcedure SecretProcedure = DispatchSecretMessage;

    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentQueue<WorkItem> work = new();
    private readonly BlockingCollection<PendingEvent> events = new();
    private readonly object eventGate = new();
    private PendingEvent? pendingPointerMove;
    private readonly ConcurrentDictionary<long, string> deliveredText = new();
    private readonly ConcurrentDictionary<long, bool> deliveredCheck = new();
    private readonly ConcurrentDictionary<long, int> deliveredSelection = new();
    private readonly Dictionary<long, NativeControl> controls = new();
    private readonly Dictionary<nint, NativeControl> byHandle = new();
    private readonly Dictionary<int, UiControlSnapshot> menuCommands = new();
    private readonly HashSet<long> pendingSelections = [];
    private nint nativeMenu;
    private UiControlSnapshot? lastMenu;
    private bool lastMenuEnabled;
    private Thread? uiThread;
    private nint handle;
    private UiWindowSnapshot? snapshot;
    private Exception? failure;
    private bool updating;
    private int disposed;
    private CellEditor? cellEditor;
    private SecretEditor? secretEditor;
    private WindowsUiAppearance? appearance;

    private sealed record WorkItem(Action Execute, TaskCompletionSource Completion);
    private sealed class PendingEvent(UiBackendEvent value)
    {
        public UiBackendEvent Value { get; set; } = value;
    }
    private sealed record Placement(UiControlSnapshot Element, int X, int Y, int Width, int Height, bool Enabled, bool Visible);
    private sealed record CellEditor(nint Window, nint ColumnChoice, nint Entry, long Id, long Revision,
        int Row, int[] Columns, string[] Values);
    private sealed record CanvasBitmap(int Width, int Height, byte[] Pixels);
    private sealed class CanvasPress(Point pixel, UiBackendEvent start)
    {
        public Point Pixel { get; } = pixel;
        public UiBackendEvent Start { get; } = start;
        public bool Dragging { get; set; }
    }
    private sealed class SecretEditor(nint window, UiSecretDialogRequest request, nint[] entries, nint status)
    {
        public nint Window { get; } = window;
        public UiSecretDialogRequest Request { get; } = request;
        public nint[] Entries { get; } = entries;
        public nint Status { get; } = status;
        public string? Result { get; set; }
        public bool Updating { get; set; }
        public bool Closed { get; set; }
        public Exception? Failure { get; set; }
    }
    private sealed class NativeControl(long id, string kind, nint handle)
    {
        public long Id { get; } = id;
        public string Kind { get; } = kind;
        public nint Handle { get; } = handle;
        public string? LastText { get; set; }
        public bool? LastCheck { get; set; }
        public string[]? LastItems { get; set; }
        public string[]? LastColumns { get; set; }
        public string[][]? LastRows { get; set; }
        public int LastSelection { get; set; } = -1;
        public int NativeSelection { get; set; } = -1;
        public int ColumnWidth { get; set; } = -1;
        public long GridRevision { get; set; }
        public int[] EditableColumns { get; set; } = [];
        public bool RecordActions { get; set; }
        public bool Enabled { get; set; }
        public bool Visible { get; set; }
        public string? CanvasPng { get; set; }
        public long CanvasRevision { get; set; }
        public CanvasBitmap? Canvas { get; set; }
        public bool TrackInput { get; set; }
        public string? DoubleClickButton { get; set; }
        public CanvasPress? PrimaryPress { get; set; }
        public bool SuppressPrimaryRelease { get; set; }
        public string? CanvasWebUrl { get; set; }
        public string? CanvasWebHtml { get; set; }
        public WindowsWebView? WebView { get; set; }
    }

    public void Open(UiWindowSnapshot window)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The Windows UI backend requires Windows.");
        if (uiThread is not null) throw new InvalidOperationException("The UI backend has already been opened.");
        uiThread = new Thread(() => ThreadMain(window)) { IsBackground = true, Name = "GeoBasic Windows UI" };
        uiThread.SetApartmentState(ApartmentState.STA);
        uiThread.Start();
        ready.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
    }

    public void Update(UiWindowSnapshot window) => RunOnUiThread(() => UpdateWindow(window));

    public UiBackendEvent? NextEvent(TimeSpan timeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (failure is { } error) throw new InvalidOperationException(error.Message, error);
        if (Volatile.Read(ref disposed) != 0) return null;
        bool received;
        PendingEvent? pending;
        try
        {
            int milliseconds = timeout == Timeout.InfiniteTimeSpan ? Timeout.Infinite :
                (int)Math.Clamp(Math.Ceiling(timeout.TotalMilliseconds), 0, int.MaxValue);
            received = events.TryTake(out pending, milliseconds, cancellationToken);
        }
        catch (InvalidOperationException) when (events.IsCompleted)
        {
            received = false;
            pending = null;
        }
        if (failure is { } failed) throw new InvalidOperationException(failed.Message, failed);
        if (!received)
        {
            if (failure is not null) throw new InvalidOperationException("The Windows UI thread stopped unexpectedly.", failure);
            return null;
        }
        UiBackendEvent item;
        lock (eventGate)
        {
            if (ReferenceEquals(pendingPointerMove, pending)) pendingPointerMove = null;
            item = pending!.Value;
        }
        if (item.ElementId is long id)
        {
            if (item.Text is not null && item.Kind == "Change") deliveredText[id] = item.Text;
            if (item.Checked.HasValue) deliveredCheck[id] = item.Checked.Value;
            if (item.SelectedIndex.HasValue) deliveredSelection[id] = item.SelectedIndex.Value;
        }
        return item;
    }

    private void QueueEvent(UiBackendEvent item)
    {
        lock (eventGate)
        {
            bool move = item.Kind is "PointerMove" or "DragMove";
            if (move && pendingPointerMove is { } previous && previous.Value.Kind == item.Kind &&
                previous.Value.ElementId == item.ElementId)
            {
                previous.Value = item;
                return;
            }
            var pending = new PendingEvent(item);
            pendingPointerMove = move ? pending : null;
            events.Add(pending);
        }
    }

    public void Close()
    {
        RunOnUiThread(() =>
        {
            var window = Volatile.Read(ref handle);
            if (window != 0 && !DestroyWindow(window)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }, allowClosed: true);
        if (uiThread is { IsAlive: true } && !ReferenceEquals(Thread.CurrentThread, uiThread) &&
            !uiThread.Join(TimeSpan.FromSeconds(5)))
            throw new InvalidOperationException("The Windows UI thread did not close within five seconds.");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0) Close();
    }

    public string ShowDialog(UiDialogRequest request)
    {
        request.Cancellation.ThrowIfCancellationRequested();
        string result = request.Kind is "OpenFile" or "SaveFile" ? string.Empty : "Cancel";
        RunOnUiThread(() =>
        {
            if (secretEditor is not null) throw new InvalidOperationException("A secret dialog is already open.");
            CancelCanvasHover();
            result = ShowCancelableDialog(handle, request);
        }, modal: true);
        request.Cancellation.ThrowIfCancellationRequested();
        return result;
    }

    public string? ShowSecret(UiSecretDialogRequest request)
    {
        request.Cancellation.ThrowIfCancellationRequested();
        string? result = null;
        RunOnUiThread(() =>
        {
            CancelCanvasHover();
            result = ShowNativeSecretDialog(request);
        }, modal: true);
        request.Cancellation.ThrowIfCancellationRequested();
        return result;
    }

    private void ThreadMain(UiWindowSnapshot initial)
    {
        activeBackend = this;
        bool comInitialised = false;
        try
        {
            int comResult = CoInitializeEx(0, 2); // COINIT_APARTMENTTHREADED
            if (comResult < 0) Marshal.ThrowExceptionForHR(comResult);
            comInitialised = true;
            appearance = new WindowsUiAppearance();
            var commonControls = new CommonControls { Size = (uint)Marshal.SizeOf<CommonControls>(), Classes = 0x40ff };
            if (!InitCommonControlsEx(ref commonControls))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            nint module = GetModuleHandleW(null);
            var windowClass = new WindowClass
            {
                Size = (uint)Marshal.SizeOf<WindowClass>(),
                Procedure = Procedure,
                Instance = module,
                Cursor = LoadCursorW(0, (nint)32512),
                Background = (nint)16, // COLOR_BTNFACE + 1
                Class = ClassName
            };
            if (RegisterClassExW(ref windowClass) == 0 && Marshal.GetLastWin32Error() != 1410)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            windowClass.Class = EditorClassName;
            windowClass.Procedure = EditorProcedure;
            windowClass.Background = (nint)16; // COLOR_BTNFACE + 1
            if (RegisterClassExW(ref windowClass) == 0 && Marshal.GetLastWin32Error() != 1410)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            windowClass.Class = CanvasClassName;
            windowClass.Procedure = CanvasProcedure;
            windowClass.Background = (nint)6; // COLOR_WINDOW + 1
            windowClass.Style = 0x0008; // CS_DBLCLKS
            if (RegisterClassExW(ref windowClass) == 0 && Marshal.GetLastWin32Error() != 1410)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            windowClass.Class = SecretClassName;
            windowClass.Procedure = SecretProcedure;
            windowClass.Background = (nint)16; // COLOR_BTNFACE + 1
            windowClass.Style = 0;
            if (RegisterClassExW(ref windowClass) == 0 && Marshal.GetLastWin32Error() != 1410)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            var dimensions = ClientDimensions(initial);
            nint window = CreateWindowExW(0, ClassName, initial.Title, WindowStyle, unchecked((int)0x80000000),
                unchecked((int)0x80000000), dimensions.Width, dimensions.Height, 0, 0, module, 0);
            if (window == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            Volatile.Write(ref handle, window);
            snapshot = initial;
            ApplyLayout(initial);
            ShowWindow(window, ShowNoActivate);
            NativeUpdateWindow(window);
            ready.TrySetResult();

            int result;
            while ((result = GetMessageW(out var message, 0, 0, 0)) > 0)
            {
                if (ProcessCellEditorKey(ref message)) continue;
                if (cellEditor is { } editor && IsDialogMessageW(editor.Window, ref message)) continue;
                var current = Volatile.Read(ref handle);
                if (message.Id is MouseWheel or MouseHorizontalWheel &&
                    ForwardCanvasWheel(current, message.Window, message.Id, message.WParam, message.LParam)) continue;
                if (current != 0 && !WebViewOwnsMessage(message.Window) && IsDialogMessageW(current, ref message)) continue;
                TranslateMessage(ref message);
                DispatchMessageW(ref message);
            }
            if (result < 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        catch (Exception error)
        {
            failure = error;
            ready.TrySetException(error);
        }
        finally
        {
            var window = Volatile.Read(ref handle);
            if (window != 0) DestroyWindow(window);
            Volatile.Write(ref handle, 0);
            while (work.TryDequeue(out var item))
            {
                if (failure is null) item.Completion.TrySetResult();
                else item.Completion.TrySetException(failure);
            }
            events.CompleteAdding();
            appearance?.Dispose();
            appearance = null;
            activeBackend = null;
            if (comInitialised) CoUninitialize();
        }
    }

    private bool WebViewOwnsMessage(nint window) =>
        controls.Values.Any(control => control.WebView is not null && IsChild(control.Handle, window));

    private void RunOnUiThread(Action execute, bool modal = false, bool allowClosed = false)
    {
        if (ReferenceEquals(Thread.CurrentThread, uiThread)) { execute(); return; }
        var window = Volatile.Read(ref handle);
        if (window == 0)
        {
            if (!allowClosed && failure is { } error) throw new InvalidOperationException(error.Message, error);
            return;
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        work.Enqueue(new WorkItem(execute, completion));
        if (!PostMessageW(window, WorkMessage, 0, 0))
        {
            // Native closure may race a queued model update.
            if (Volatile.Read(ref handle) == 0) return;
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        if (modal) completion.Task.GetAwaiter().GetResult();
        else completion.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
    }

    private static nint DispatchWindowMessage(nint window, uint message, nint wParam, nint lParam)
    {
        try { return activeBackend?.WindowMessage(window, message, wParam, lParam) ?? DefWindowProcW(window, message, wParam, lParam); }
        catch (Exception error)
        {
            // Never let a managed exception propagate through a native window callback.
            if (activeBackend is { } backend)
            {
                backend.failure = error;
                DestroyWindow(window);
            }
            return 0;
        }
    }

    private nint WindowMessage(nint window, uint message, nint wParam, nint lParam)
    {
        switch (message)
        {
            case WorkMessage:
                while (work.TryDequeue(out var item))
                {
                    try { item.Execute(); item.Completion.TrySetResult(); }
                    catch (Exception error) { item.Completion.TrySetException(error); }
                }
                return 0;
            case 0x0005: // WM_SIZE
                CancelCanvasHover();
                if (snapshot is not null && !updating && Volatile.Read(ref handle) != 0) ApplyLayout(snapshot);
                return 0;
            case 0x0003: // WM_MOVE
                CancelCanvasHover();
                foreach (var moved in controls.Values) moved.WebView?.NotifyPositionChanged();
                return 0;
            case 0x0006 when ((long)wParam & 0xffff) == 0: // WM_ACTIVATE / WA_INACTIVE
                CancelCanvasHover();
                return DefWindowProcW(window, message, wParam, lParam);
            case 0x001a: // WM_SETTINGCHANGE
                RefreshSystemFont();
                return DefWindowProcW(window, message, wParam, lParam);
            case MouseWheel or MouseHorizontalWheel when ForwardCanvasWheel(window, window, message, wParam, lParam):
                return 0;
            case 0x0111: // WM_COMMAND
                if (updating) return 0;
                int notification = (int)((unchecked((ulong)wParam) >> 16) & 0xffff);
                if (byHandle.TryGetValue(lParam, out var control))
                {
                    if (control.Kind == "TextBox" && notification == 0x0300) // EN_CHANGE
                        QueueEvent(new UiBackendEvent("Change", control.Id, GetText(control.Handle),
                            GridRevision: control.GridRevision == 0 ? null : control.GridRevision));
                    else if (notification == 0 && control.Kind == "Button") // BN_CLICKED
                        QueueEvent(new UiBackendEvent("Click", control.Id, GetText(control.Handle)));
                    else if (notification == 0 && control.Kind == "CheckBox")
                        QueueEvent(new UiBackendEvent("Change", control.Id, Checked: SendMessageW(control.Handle, 0x00f0, 0, 0) == 1,
                            GridRevision: control.GridRevision == 0 ? null : control.GridRevision));
                    else if (notification == 1 && control.Kind is "ListBox" or "ComboBox") // LBN_SELCHANGE / CBN_SELCHANGE
                        CaptureSelection(control);
                }
                else if (lParam == 0 && notification == 0 &&
                    menuCommands.TryGetValue((int)(unchecked((ulong)wParam) & 0xffff), out var item) && item.Enabled)
                    QueueEvent(new UiBackendEvent("Click", item.Id, item.Text));
                return 0;
            case 0x004e: // WM_NOTIFY
                if (!updating && lParam != 0)
                {
                    var header = Marshal.PtrToStructure<NotificationHeader>(lParam);
                    if (byHandle.TryGetValue(header.Window, out var grid) && grid.Kind == "DataGrid")
                    {
                        if (header.Code == -3) // NM_DBLCLK
                        {
                            var cell = Marshal.PtrToStructure<ListViewNotification>(lParam);
                            StartCellEdit(grid, cell.Item, cell.SubItem);
                        }
                        else if (header.Code == -101)
                        {
                            var change = Marshal.PtrToStructure<ListViewNotification>(lParam);
                            bool wasSelected = (change.OldState & 2) != 0;
                            bool isSelected = (change.NewState & 2) != 0;
                            if (change.Item >= 0 && isSelected && !wasSelected)
                            {
                                pendingSelections.Remove(grid.Id);
                                CaptureSelection(grid, change.Item);
                            }
                            else if (wasSelected && !isSelected && pendingSelections.Add(grid.Id))
                            {
                                // A single selection change may deselect the previous row
                                // before selecting the next one. Defer only a possible clear.
                                PostMessageW(window, SelectionMessage, 0, 0);
                            }
                        }
                    }
                }
                return 0;
            case SelectionMessage:
                foreach (long id in pendingSelections)
                    if (controls.TryGetValue(id, out var selected)) CaptureSelection(selected);
                pendingSelections.Clear();
                return 0;
            case 0x0010: // WM_CLOSE
                DestroyWindow(window);
                return 0;
            case 0x0002: // WM_DESTROY
                CancelCanvasHover();
                if (secretEditor is { } secret) CloseSecretEditor(secret);
                CloseCellEditor();
                foreach (var closing in controls.Values) closing.WebView?.Dispose();
                controls.Clear();
                byHandle.Clear();
                nativeMenu = 0; // DestroyWindow owns the attached menu.
                Volatile.Write(ref handle, 0);
                QueueEvent(new UiBackendEvent("Close"));
                PostQuitMessage(0);
                return 0;
            default:
                return DefWindowProcW(window, message, wParam, lParam);
        }
    }

    private void UpdateWindow(UiWindowSnapshot current)
    {
        var window = Volatile.Read(ref handle);
        if (window == 0) return;
        var previous = snapshot;
        snapshot = current;
        if (previous?.Title != current.Title) SetWindowTextW(window, current.Title);
        if (previous?.Width != current.Width || previous?.Height != current.Height ||
            (previous is not null && HasMenu(previous) != HasMenu(current)))
        {
            var dimensions = ClientDimensions(current);
            SetWindowPos(window, 0, 0, 0, dimensions.Width, dimensions.Height, 0x0002 | 0x0004 | 0x0010);
        }
        ApplyLayout(current);
    }

    private static (int Width, int Height) ClientDimensions(UiWindowSnapshot window)
    {
        Rect bounds = new() { Right = Scale(window.Width), Bottom = Scale(window.Height) };
        if (!AdjustWindowRectEx(ref bounds, WindowStyle, HasMenu(window), 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return (bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
    }

    private void ApplyLayout(UiWindowSnapshot window)
    {
        nint parent = Volatile.Read(ref handle);
        if (parent == 0) return;
        updating = true;
        try
        {
            ApplyMenu(parent, window);
            if (!GetClientRect(parent, out var rect)) return;
            var placements = new List<Placement>();
            int logicalWidth = appearance?.Unscale(rect.Right) ?? rect.Right;
            int logicalHeight = appearance?.Unscale(rect.Bottom) ?? rect.Bottom;
            Arrange(window.Root, Padding, Padding, Math.Max(0, logicalWidth - 2 * Padding),
                Math.Max(0, logicalHeight - 2 * Padding), true, true, placements);
            var ids = placements.Select(item => item.Element.Id).ToHashSet();
            foreach (var control in controls.Values.Where(control => !ids.Contains(control.Id)).ToArray())
            {
                if (cellEditor?.Id == control.Id) CloseCellEditor();
                CancelCanvasHover(control);
                CancelCanvasPress(control);
                controls.Remove(control.Id);
                byHandle.Remove(control.Handle);
                deliveredText.TryRemove(control.Id, out _);
                deliveredCheck.TryRemove(control.Id, out _);
                deliveredSelection.TryRemove(control.Id, out _);
                pendingSelections.Remove(control.Id);
                control.WebView?.Dispose();
                DestroyWindow(control.Handle);
            }

            nint previousControl = 0;
            foreach (var logical in placements)
            {
                int x = Scale(logical.X), y = Scale(logical.Y);
                var placement = logical with
                {
                    X = x, Y = y,
                    Width = Scale(logical.X + logical.Width) - x,
                    Height = Scale(logical.Y + logical.Height) - y
                };
                if (!controls.TryGetValue(placement.Element.Id, out var control))
                {
                    control = CreateControl(parent, placement);
                    controls.Add(control.Id, control);
                    byHandle.Add(control.Handle, control);
                }
                ApplyControl(control, placement, previousControl);
                previousControl = control.Handle;
            }
        }
        finally { updating = false; }
    }

    private static UiControlSnapshot? VisibleMenu(UiWindowSnapshot window) => window.Root.Visible
        ? window.Root.Children.FirstOrDefault(child => child.Kind == "MenuBar" && child.Visible) : null;

    private static bool HasMenu(UiWindowSnapshot window) => VisibleMenu(window) is not null;

    private static bool SameMenu(UiControlSnapshot? left, UiControlSnapshot? right)
    {
        if (left is null || right is null) return left is null && right is null;
        return left.Id == right.Id && left.Kind == right.Kind && left.Text == right.Text &&
            left.Enabled == right.Enabled && left.Visible == right.Visible &&
            left.Children.Count == right.Children.Count && left.Children.Zip(right.Children).All(pair => SameMenu(pair.First, pair.Second));
    }

    private void ApplyMenu(nint window, UiWindowSnapshot current)
    {
        var menu = VisibleMenu(current);
        bool enabled = current.Root.Enabled;
        if (SameMenu(lastMenu, menu) && lastMenuEnabled == enabled) return;
        var commands = new Dictionary<int, UiControlSnapshot>();
        var nextMenu = menu is null ? 0 : BuildMenu(menu, false, enabled, commands);
        if (!SetMenu(window, nextMenu))
        {
            if (nextMenu != 0) DestroyMenu(nextMenu);
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        if (nativeMenu != 0) DestroyMenu(nativeMenu);
        nativeMenu = nextMenu;
        lastMenu = menu;
        lastMenuEnabled = enabled;
        menuCommands.Clear();
        foreach (var pair in commands) menuCommands.Add(pair.Key, pair.Value);
        DrawMenuBar(window);
    }

    private static nint BuildMenu(UiControlSnapshot control, bool popup, bool enabled, Dictionary<int, UiControlSnapshot> commands)
    {
        var menu = popup ? CreatePopupMenu() : CreateMenu();
        if (menu == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            enabled &= control.Enabled;
            foreach (var child in control.Children.Where(child => child.Visible))
            {
                uint flags = enabled && child.Enabled ? 0u : 0x0003u; // MF_DISABLED | MF_GRAYED
                switch (child.Kind)
                {
                    case "Menu":
                        var submenu = BuildMenu(child, true, enabled, commands);
                        if (!AppendMenuW(menu, flags | 0x0010u, (nuint)submenu, child.Text)) // MF_POPUP
                        {
                            DestroyMenu(submenu);
                            throw new Win32Exception(Marshal.GetLastWin32Error());
                        }
                        break;
                    case "MenuItem":
                        int command = commands.Count + 1;
                        if (!AppendMenuW(menu, flags, (nuint)command, child.Text))
                            throw new Win32Exception(Marshal.GetLastWin32Error());
                        commands.Add(command, child with { Enabled = enabled && child.Enabled });
                        break;
                    case "Separator":
                        if (!AppendMenuW(menu, 0x0800u, 0, null)) // MF_SEPARATOR
                            throw new Win32Exception(Marshal.GetLastWin32Error());
                        break;
                }
            }
            return menu;
        }
        catch
        {
            DestroyMenu(menu);
            throw;
        }
    }

    private static NativeControl CreateControl(nint parent, Placement placement)
    {
        var element = placement.Element;
        string nativeClass = element.Kind switch
        {
            "Label" => "STATIC",
            "TextBox" => "EDIT",
            "Button" or "CheckBox" => "BUTTON",
            "ListBox" => "LISTBOX",
            "ComboBox" => "COMBOBOX",
            "DataGrid" => "SysListView32",
            "Canvas" => CanvasClassName,
            _ => throw new InvalidOperationException($"The Windows UI backend cannot render '{element.Kind}'.")
        };
        uint style = (uint)(ChildStyle | (element.Kind == "Label" ? 0 : TabStop) | (element.Kind switch
        {
            "TextBox" => 0x0080, // ES_AUTOHSCROLL
            "CheckBox" => 0x0003, // BS_AUTOCHECKBOX
            "ListBox" => 0x00200101, // WS_VSCROLL | LBS_NOINTEGRALHEIGHT | LBS_NOTIFY
            "ComboBox" => 0x00200403, // WS_VSCROLL | CBS_NOINTEGRALHEIGHT | CBS_DROPDOWNLIST
            "DataGrid" => 0x0000800d, // LVS_NOSORTHEADER | LVS_SHOWSELALWAYS | LVS_SINGLESEL | LVS_REPORT
            "Canvas" => 0x02000000, // WS_CLIPCHILDREN protects the windowed browser surface.
            _ => 0
        }));
        uint extendedStyle = element.Kind is "TextBox" or "ListBox" or "DataGrid" ? 0x00000200u : 0; // WS_EX_CLIENTEDGE
        var control = CreateWindowExW(extendedStyle, nativeClass, element.Text, style, placement.X, placement.Y,
            placement.Width, placement.Height, parent, 0, GetModuleHandleW(null), 0);
        if (control == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        SendMessageW(control, 0x0030, SystemFont, 1); // WM_SETFONT
        if (element.Kind == "TextBox") SendMessageW(control, 0x00c5, 1_000_000, 0); // EM_SETLIMITTEXT
        if (element.Kind == "DataGrid")
        {
            SetWindowTheme(control, "Explorer", null);
            SendMessageW(control, ListViewFirst + 54, 0, 0x10021); // LVS_EX_DOUBLEBUFFER | LVS_EX_FULLROWSELECT | LVS_EX_GRIDLINES
        }
        return new NativeControl(element.Id, element.Kind, control);
    }

    private void ApplyControl(NativeControl control, Placement placement, nint previousControl)
    {
        var element = placement.Element;
        control.Enabled = placement.Enabled;
        control.Visible = placement.Visible;
        bool inputReset = control.GridRevision != element.GridRevision && element.Kind is "TextBox" or "CheckBox";
        control.GridRevision = element.GridRevision;
        if (element.Kind == "DataGrid")
        {
            control.EditableColumns = (element.EditableColumns ?? [])
                .Where(index => index >= 0 && index < (element.Columns?.Count ?? 0)).ToArray();
            control.RecordActions = element.EditableColumns is not null;
            if (cellEditor?.Id == control.Id &&
                (!control.Enabled || !control.Visible || control.EditableColumns.Length == 0))
                CloseCellEditor();
        }
        if (!IsSelectionControl(element.Kind) && (control.LastText != element.Text || inputReset))
        {
            // Do not overwrite more recent native input when the interpreter
            // acknowledges an earlier queued change event.
            bool acknowledgement = control.Kind == "TextBox" && deliveredText.TryRemove(control.Id, out var input) && input == element.Text;
            if (!acknowledgement || inputReset) SetWindowTextW(control.Handle, element.Text);
            control.LastText = element.Text;
        }
        if (element.Kind == "CheckBox" && (control.LastCheck != element.Checked || inputReset))
        {
            bool acknowledgement = deliveredCheck.TryRemove(control.Id, out bool input) && input == element.Checked;
            if (!acknowledgement || inputReset) SendMessageW(control.Handle, 0x00f1, element.Checked ? 1 : 0, 0); // BM_SETCHECK
            control.LastCheck = element.Checked;
        }
        if (IsSelectionControl(element.Kind)) ApplySelectionControl(control, placement);
        EnableWindow(control.Handle, placement.Enabled);
        // The combobox's window height also specifies the dropdown list height.
        int height = element.Kind == "ComboBox" ? Math.Max(Scale(160), placement.Height + Scale(120)) : placement.Height;
        SetWindowPos(control.Handle, previousControl, placement.X, placement.Y, placement.Width, height,
            0x0010 | (placement.Visible ? 0x0040u : 0x0080u)); // SWP_NOACTIVATE / SHOW/HIDEWINDOW
        if (element.Kind == "Canvas") ApplyCanvas(control, element);
    }

    private static bool IsSelectionControl(string kind) => kind is "ListBox" or "ComboBox" or "DataGrid";

    private static int Scale(int value) => activeBackend?.appearance?.Scale(value) ?? value;
    private static nint SystemFont => activeBackend?.appearance?.Font ?? GetStockObject(17);

    private void RefreshSystemFont()
    {
        if (appearance is null) return;
        nint previous = appearance.ReplaceFont();
        try
        {
            foreach (var control in controls.Values)
                if (control.Kind != "Canvas") SendMessageW(control.Handle, 0x0030, SystemFont, 1);
            foreach (nint dialog in new[] { cellEditor?.Window ?? 0, secretEditor?.Window ?? 0 })
                if (dialog != 0)
                    EnumChildWindows(dialog, (child, _) => { SendMessageW(child, 0x0030, SystemFont, 1); return true; }, 0);
        }
        finally { WindowsUiAppearance.ReleaseFont(previous); }
    }

    private void ApplyCanvas(NativeControl control, UiControlSnapshot element)
    {
        control.TrackInput = element.TrackInput;
        if (!control.TrackInput || !control.Enabled || !control.Visible || element.CanvasPng is null ||
            element.CanvasWebUrl is not null || element.CanvasWebHtml is not null)
        {
            CancelCanvasHover(control);
            CancelCanvasPress(control);
        }
        if (!control.TrackInput || element.CanvasPng is null) control.DoubleClickButton = null;
        if (element.CanvasWebUrl is not null || element.CanvasWebHtml is not null)
        {
            if (control.WebView is null)
            {
                var browser = new WindowsWebView(control.Handle, error =>
                {
                    failure = error;
                    PostMessageW(handle, 0x0010, 0, 0);
                });
                try
                {
                    control.WebView = browser;
                    browser.Navigate(element.CanvasWebUrl, element.CanvasWebHtml);
                }
                catch
                {
                    control.WebView = null;
                    browser.Dispose();
                    throw;
                }
            }
            else if (control.CanvasRevision != element.CanvasRevision || control.CanvasWebUrl != element.CanvasWebUrl ||
                control.CanvasWebHtml != element.CanvasWebHtml)
                control.WebView.Navigate(element.CanvasWebUrl, element.CanvasWebHtml);
            control.WebView.SetVisible(control.Visible);
            ResizeWebView(control);
            control.Canvas = null;
            control.CanvasPng = null;
            control.CanvasWebUrl = element.CanvasWebUrl;
            control.CanvasWebHtml = element.CanvasWebHtml;
            control.CanvasRevision = element.CanvasRevision;
            InvalidateRect(control.Handle, 0, false);
            return;
        }
        if (control.WebView is not null)
        {
            control.WebView.Dispose();
            control.WebView = null;
            control.CanvasWebUrl = null;
            control.CanvasWebHtml = null;
        }
        if (control.CanvasRevision == element.CanvasRevision && control.CanvasPng == element.CanvasPng) return;
        CancelCanvasHover(control);
        CanvasBitmap? bitmap = null;
        if (element.CanvasPng is not null)
        {
            if (element.CanvasWidth is < 1 or > 8192 || element.CanvasHeight is < 1 or > 8192 ||
                (long)element.CanvasWidth * element.CanvasHeight > 8_388_608 || element.CanvasPng.Length > 89_478_488)
                throw new InvalidOperationException("The Windows canvas received a raster snapshot exceeding its size limits.");
            byte[] encoded = Convert.FromBase64String(element.CanvasPng);
            using var encodedStream = new MemoryStream(encoded, writable: false);
            using var codec = SKCodec.Create(encodedStream);
            if (codec is null || codec.Info.Width != element.CanvasWidth || codec.Info.Height != element.CanvasHeight)
                throw new InvalidOperationException("The Windows canvas received an invalid raster snapshot.");
            using var decoded = SKBitmap.Decode(codec);
            if (decoded is null) throw new InvalidOperationException("The Windows canvas received an invalid raster snapshot.");
            // Flatten on the standard native window background and convert once.
            // GDI consumes top-down, opaque BGRA pixels without an allocated HBITMAP.
            using var native = new SKBitmap(decoded.Width, decoded.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using (var drawing = new SKCanvas(native))
            {
                drawing.Clear(SKColors.White);
                drawing.DrawBitmap(decoded, 0, 0);
            }
            bitmap = new CanvasBitmap(native.Width, native.Height, native.Bytes);
        }
        control.Canvas = bitmap;
        control.CanvasPng = element.CanvasPng;
        control.CanvasRevision = element.CanvasRevision;
        InvalidateRect(control.Handle, 0, false);
    }

    private static void ResizeWebView(NativeControl control)
    {
        if (control.WebView is { } browser && GetClientRect(control.Handle, out var client))
            browser.Resize(client.Left, client.Top, client.Right, client.Bottom);
    }

    private static Rect CanvasBounds(Rect client, CanvasBitmap bitmap)
    {
        int width = client.Right - client.Left, height = client.Bottom - client.Top;
        if (width <= 0 || height <= 0) return default;
        if ((long)width * bitmap.Height > (long)height * bitmap.Width)
            width = Math.Max(1, (int)((long)height * bitmap.Width / bitmap.Height));
        else
            height = Math.Max(1, (int)((long)width * bitmap.Height / bitmap.Width));
        int left = client.Left + (client.Right - client.Left - width) / 2;
        int top = client.Top + (client.Bottom - client.Top - height) / 2;
        return new Rect { Left = left, Top = top, Right = left + width, Bottom = top + height };
    }

    private static void PaintCanvas(NativeControl control, nint dc)
    {
        if (!GetClientRect(control.Handle, out var client)) return;
        FillRect(dc, ref client, (nint)6); // COLOR_WINDOW + 1
        if (control.Canvas is not { } bitmap) return;
        var destination = CanvasBounds(client, bitmap);
        int width = destination.Right - destination.Left, height = destination.Bottom - destination.Top;
        if (width <= 0 || height <= 0) return;
        var information = new BitmapInformation
        {
            Size = 40, Width = bitmap.Width, Height = -bitmap.Height, Planes = 1, BitCount = 32
        };
        SetStretchBltMode(dc, 4); // HALFTONE
        SetBrushOrgEx(dc, 0, 0, 0);
        StretchDIBits(dc, destination.Left, destination.Top, width, height, 0, 0, bitmap.Width, bitmap.Height,
            bitmap.Pixels, ref information, 0, 0x00cc0020); // DIB_RGB_COLORS / SRCCOPY
    }

    private static nint DispatchCanvasMessage(nint window, uint message, nint wParam, nint lParam)
    {
        try
        {
            if (activeBackend is { } backend && backend.byHandle.TryGetValue(window, out var canvas))
            {
                bool rasterInput = !backend.updating && canvas.Enabled && canvas.Visible && canvas.Canvas is not null;
                bool tracked = rasterInput && canvas.TrackInput;
                switch (message)
                {
                    case 0x0014: return 1; // WM_ERASEBKGND; WM_PAINT fills the entire client.
                    case 0x0005: // WM_SIZE
                        backend.CancelCanvasHover(canvas);
                        ResizeWebView(canvas);
                        InvalidateRect(window, 0, false);
                        return 0;
                    case 0x0003: // WM_MOVE
                        backend.CancelCanvasHover(canvas);
                        canvas.WebView?.NotifyPositionChanged();
                        return 0;
                    case 0x0007: // WM_SETFOCUS
                        canvas.WebView?.Focus();
                        return 0;
                    case 0x000f: // WM_PAINT
                        nint dc = BeginPaint(window, out var paint);
                        try { if (dc != 0) PaintCanvas(canvas, dc); }
                        finally { EndPaint(window, ref paint); }
                        return 0;
                    case 0x0318: // WM_PRINTCLIENT
                        if (wParam != 0) PaintCanvas(canvas, wParam);
                        return 0;
                    case 0x0087 when tracked: // WM_GETDLGCODE
                        // Keep Tab with the dialog manager. Other keys belong to the focused canvas.
                        return lParam != 0 && wParam != 0x09 ? 0x0004 : 0; // DLGC_WANTMESSAGE
                    case 0x0100 or 0x0104 when tracked && wParam != 0x09 && GetFocus() == window: // WM_KEYDOWN / WM_SYSKEYDOWN
                        backend.CancelCanvasHover(canvas);
                        backend.QueueEvent(new UiBackendEvent("KeyDown", canvas.Id, Key: CanvasKeyName((int)wParam),
                            Shift: GetKeyState(0x10) < 0, Control: GetKeyState(0x11) < 0,
                            Alt: GetKeyState(0x12) < 0 || ((long)lParam & (1L << 29)) != 0));
                        return message == 0x0104 ? DefWindowProcW(window, message, wParam, lParam) : 0;
                    case 0x0102 when tracked: // WM_CHAR is the translation of a key already reported.
                        return 0;
                    case 0x001f or 0x0215: // WM_CANCELMODE / WM_CAPTURECHANGED
                        backend.CancelCanvasHover(canvas);
                        backend.CancelCanvasPress(canvas);
                        break;
                    case 0x02a1 when tracked: // WM_MOUSEHOVER
                        backend.ReportCanvasHover(canvas, MessagePoint(lParam), wParam);
                        return 0;
                    case 0x02a3: // WM_MOUSELEAVE
                        backend.CancelCanvasHover(canvas);
                        break;
                    case MouseWheel or MouseHorizontalWheel when tracked:
                        if (backend.QueueCanvasWheel(canvas, message, wParam, lParam)) return 0;
                        break;
                    case >= 0x0200 and <= 0x0209 when tracked || (message == 0x0202 && rasterInput):
                        backend.QueueCanvasPointer(canvas, message, wParam, lParam);
                        return 0;
                    case 0x0201 or 0x0203: // A fresh untracked primary press starts a new click.
                        canvas.SuppressPrimaryRelease = false;
                        break;
                }
            }
            return DefWindowProcW(window, message, wParam, lParam);
        }
        catch (Exception error)
        {
            if (activeBackend is { } backend)
            {
                backend.failure = error;
                PostMessageW(backend.handle, 0x0010, 0, 0);
            }
            return 0;
        }
    }

    private void QueueCanvasPointer(NativeControl canvas, uint message, nint wParam, nint lParam)
    {
        var pixel = MessagePoint(lParam);
        var point = LogicalCanvasPoint(canvas, pixel);
        if (message == 0x0200 && point.HasValue && canvas.PrimaryPress is null && ((long)wParam & MouseButtonMask) == 0)
            TrackCanvasHover(canvas, pixel);
        else
            CancelCanvasHover(canvas);
        string? button = message switch
        {
            0x0201 or 0x0202 or 0x0203 => "Left",
            0x0204 or 0x0205 or 0x0206 => "Right",
            0x0207 or 0x0208 or 0x0209 => "Middle",
            _ => null
        };
        if (message is 0x0201 or 0x0203) // WM_LBUTTONDOWN / WM_LBUTTONDBLCLK
        {
            CancelCanvasPress(canvas);
            canvas.SuppressPrimaryRelease = false;
            if (point.HasValue)
            {
                SetFocus(canvas.Handle);
                canvas.PrimaryPress = new CanvasPress(pixel, CanvasPointerEvent(canvas, "DragStart", point, "Left", wParam));
                SetCapture(canvas.Handle);
            }
        }
        if (message is 0x0201 or 0x0204 or 0x0207)
        {
            if (canvas.DoubleClickButton == button) canvas.DoubleClickButton = null;
            return;
        }
        if (message is 0x0203 or 0x0206 or 0x0209)
        {
            canvas.DoubleClickButton = button;
            return;
        }
        bool doubleClick = button is not null && canvas.DoubleClickButton == button;
        if (doubleClick) canvas.DoubleClickButton = null;

        if (message == 0x0200 && canvas.PrimaryPress is { } moving)
        {
            if ((wParam & 0x0001) == 0) CancelCanvasPress(canvas); // MK_LBUTTON
            else if (StartCanvasDrag(moving, pixel))
            {
                if (point.HasValue) QueueEvent(CanvasPointerEvent(canvas, "DragMove", point, "Left", wParam));
                return;
            }
        }
        if (message == 0x0202) // WM_LBUTTONUP
        {
            if (canvas.SuppressPrimaryRelease)
            {
                canvas.SuppressPrimaryRelease = false;
                return;
            }
            if (canvas.PrimaryPress is { } releasing)
            {
                bool dragged = StartCanvasDrag(releasing, pixel);
                ReleaseCanvasPress(canvas);
                if (dragged)
                {
                    QueueEvent(CanvasPointerEvent(canvas, point.HasValue ? "Drop" : "DragCancel", point, "Left", wParam));
                    return;
                }
            }
        }

        if (point is null) return;
        if (button is not null) SetFocus(canvas.Handle);
        string kind = doubleClick ? "DoubleClick" : button switch
        {
            "Left" => "Click",
            "Right" => "RightClick",
            "Middle" => "MiddleClick",
            _ => "PointerMove"
        };
        QueueEvent(CanvasPointerEvent(canvas, kind, point, button, wParam));
    }

    private bool StartCanvasDrag(CanvasPress press, Point pixel)
    {
        if (!press.Dragging && (Math.Abs(pixel.X - press.Pixel.X) >= Math.Max(1, GetSystemMetrics(68)) || // SM_CXDRAG
            Math.Abs(pixel.Y - press.Pixel.Y) >= Math.Max(1, GetSystemMetrics(69)))) // SM_CYDRAG
        {
            press.Dragging = true;
            QueueEvent(press.Start);
        }
        return press.Dragging;
    }

    private static void ReleaseCanvasPress(NativeControl canvas)
    {
        // ReleaseCapture can send WM_CAPTURECHANGED synchronously.
        canvas.PrimaryPress = null;
        if (GetCapture() == canvas.Handle) ReleaseCapture();
    }

    private void CancelCanvasPress(NativeControl canvas)
    {
        if (canvas.PrimaryPress is not { } press) return;
        canvas.SuppressPrimaryRelease = true;
        if (canvas.DoubleClickButton == "Left") canvas.DoubleClickButton = null;
        ReleaseCanvasPress(canvas);
        if (press.Dragging)
            QueueEvent(new UiBackendEvent("DragCancel", canvas.Id, Button: "Left"));
    }

    private bool ForwardCanvasWheel(nint owner, nint source, uint message, nint wParam, nint lParam)
    {
        if (owner == 0 || !IsWindowEnabled(owner) || source != owner && !IsChild(owner, source)) return false;
        // Windows may deliver wheel messages to the focused control instead of the hovered one.
        return byHandle.TryGetValue(WindowFromPoint(MessagePoint(lParam)), out var hovered) &&
            QueueCanvasWheel(hovered, message, wParam, lParam);
    }

    private bool QueueCanvasWheel(NativeControl canvas, uint message, nint wParam, nint lParam)
    {
        if (updating || !canvas.TrackInput || !canvas.Enabled || !canvas.Visible || canvas.Canvas is null) return false;
        CancelCanvasHover(canvas);
        var pixel = MessagePoint(lParam);
        if (!ScreenToClient(canvas.Handle, ref pixel) || LogicalCanvasPoint(canvas, pixel) is not { } point) return false;
        double delta = unchecked((short)(((long)wParam >> 16) & 0xffff)) / 120.0; // WHEEL_DELTA
        if (delta != 0)
            QueueEvent(CanvasPointerEvent(canvas, "Scroll", point, null, wParam) with
            {
                DeltaX = message == MouseHorizontalWheel ? delta : 0,
                DeltaY = message == MouseWheel ? delta : 0
            });
        return true;
    }

    private static Point MessagePoint(nint lParam) => new()
    {
        X = unchecked((short)((long)lParam & 0xffff)),
        Y = unchecked((short)(((long)lParam >> 16) & 0xffff))
    };

    private static (int X, int Y)? LogicalCanvasPoint(NativeControl canvas, Point pixel)
    {
        if (canvas.Canvas is not { } bitmap || !GetClientRect(canvas.Handle, out var client)) return null;
        var bounds = CanvasBounds(client, bitmap);
        if (pixel.X < bounds.Left || pixel.X >= bounds.Right || pixel.Y < bounds.Top || pixel.Y >= bounds.Bottom) return null;
        return ((int)((long)(pixel.X - bounds.Left) * bitmap.Width / (bounds.Right - bounds.Left)),
            (int)((long)(pixel.Y - bounds.Top) * bitmap.Height / (bounds.Bottom - bounds.Top)));
    }

    private static UiBackendEvent CanvasPointerEvent(NativeControl canvas, string kind, (int X, int Y)? point,
        string? button, nint wParam) =>
        new(kind, canvas.Id, X: point?.X, Y: point?.Y,
            CanvasRevision: point.HasValue ? canvas.CanvasRevision : null, Button: canvas.TrackInput ? button : null,
            Shift: canvas.TrackInput && (wParam & 0x0004) != 0,
            Control: canvas.TrackInput && (wParam & 0x0008) != 0,
            Alt: canvas.TrackInput && GetKeyState(0x12) < 0);

    private static string CanvasKeyName(int key) => key switch
    {
        >= 'A' and <= 'Z' or >= '0' and <= '9' => ((char)key).ToString(),
        0x10 or 0xa0 or 0xa1 => "Shift",
        0x11 or 0xa2 or 0xa3 => "Control",
        0x12 or 0xa4 or 0xa5 => "Alt",
        0x20 => "Space",
        0x25 => "Left",
        0x26 => "Up",
        0x27 => "Right",
        0x28 => "Down",
        _ => Enum.GetName((ConsoleKey)key) ?? $"VK_{key:X2}"
    };

    private static int ReadSelection(NativeControl control) => (int)SendMessageW(control.Handle, control.Kind switch
    {
        "ListBox" => 0x0188, // LB_GETCURSEL
        "ComboBox" => 0x0147, // CB_GETCURSEL
        _ => ListViewFirst + 12 // LVM_GETNEXTITEM
    }, control.Kind == "DataGrid" ? -1 : 0, control.Kind == "DataGrid" ? 2 : 0); // LVNI_SELECTED

    private void CaptureSelection(NativeControl control, int? selection = null)
    {
        int index = selection ?? ReadSelection(control);
        if (control.NativeSelection == index) return;
        control.NativeSelection = index;
        QueueEvent(new UiBackendEvent("Change", control.Id, SelectedIndex: index));
    }

    private void ApplySelectionControl(NativeControl control, Placement placement)
    {
        var element = placement.Element;
        bool rebuilt = element.Kind == "DataGrid"
            ? PopulateGrid(control, element, placement.Width)
            : PopulateList(control, element);
        if (rebuilt)
        {
            pendingSelections.Remove(control.Id);
            deliveredSelection.TryRemove(control.Id, out _);
        }
        int input = -1;
        bool delivered = !rebuilt && deliveredSelection.TryRemove(control.Id, out input);
        if (!rebuilt && !delivered && control.LastSelection == element.SelectedIndex) return;
        bool acknowledgement = delivered && input == element.SelectedIndex;
        if (!acknowledgement)
        {
            int index = element.SelectedIndex;
            if (element.Kind == "DataGrid")
            {
                SendStructure(control.Handle, ListViewFirst + 43, -1, new ListViewItem { StateMask = 3 });
                if (index >= 0)
                {
                    SendStructure(control.Handle, ListViewFirst + 43, index, new ListViewItem { StateMask = 3, State = 3 });
                    SendMessageW(control.Handle, ListViewFirst + 19, index, 0); // LVM_ENSUREVISIBLE
                }
            }
            else SendMessageW(control.Handle, element.Kind == "ListBox" ? 0x0186u : 0x014eu, index, 0);
            control.NativeSelection = ReadSelection(control);
        }
        control.LastSelection = element.SelectedIndex;
    }

    private static bool PopulateList(NativeControl control, UiControlSnapshot element)
    {
        var items = element.Items ?? [];
        if (control.LastItems is not null && control.LastItems.SequenceEqual(items)) return false;
        bool list = control.Kind == "ListBox";
        SendMessageW(control.Handle, list ? 0x0184u : 0x014bu, 0, 0); // LB_RESETCONTENT / CB_RESETCONTENT
        foreach (string item in items)
        {
            var text = Marshal.StringToHGlobalUni(item);
            try
            {
                if (SendMessageW(control.Handle, list ? 0x0180u : 0x0143u, 0, text) < 0)
                    throw new InvalidOperationException("Cannot insert a UI list item.");
            }
            finally { Marshal.FreeHGlobal(text); }
        }
        control.LastItems = items.ToArray();
        return true;
    }

    private static bool PopulateGrid(NativeControl control, UiControlSnapshot element, int width)
    {
        var columns = element.Columns ?? [];
        var rows = element.Rows ?? [];
        bool changed = control.LastColumns is null || !control.LastColumns.SequenceEqual(columns) ||
            control.LastRows is null || control.LastRows.Length != rows.Count ||
            !control.LastRows.Zip(rows).All(pair => pair.First.SequenceEqual(pair.Second));
        if (changed)
        {
            SendMessageW(control.Handle, ListViewFirst + 9, 0, 0); // LVM_DELETEALLITEMS
            int oldCount = control.LastColumns?.Length ?? 0;
            for (int i = oldCount - 1; i >= 0; i--)
                SendMessageW(control.Handle, ListViewFirst + 28, i, 0); // LVM_DELETECOLUMN
            for (int i = 0; i < columns.Count; i++)
            {
                var text = Marshal.StringToHGlobalUni(columns[i]);
                try
                {
                    var column = new ListViewColumn { Mask = 0x000e, Width = 100, Text = text, SubItem = i };
                    if (SendStructure(control.Handle, ListViewFirst + 97, i, column) < 0)
                        throw new InvalidOperationException("Cannot insert a data grid column.");
                }
                finally { Marshal.FreeHGlobal(text); }
            }
            for (int row = 0; row < rows.Count; row++)
            {
                if (columns.Count == 0) break;
                for (int column = 0; column < columns.Count; column++)
                {
                    string value = column < rows[row].Count ? rows[row][column] : string.Empty;
                    var text = Marshal.StringToHGlobalUni(value);
                    try
                    {
                        var item = new ListViewItem { Mask = 1, Item = row, SubItem = column, Text = text };
                        var result = column == 0
                            ? SendStructure(control.Handle, ListViewFirst + 77, 0, item) // LVM_INSERTITEMW
                            : SendStructure(control.Handle, ListViewFirst + 116, row, item); // LVM_SETITEMTEXTW
                        if (column == 0 ? result < 0 : result == 0)
                            throw new InvalidOperationException("Cannot insert a data grid cell.");
                    }
                    finally { Marshal.FreeHGlobal(text); }
                }
            }
            control.LastColumns = columns.ToArray();
            control.LastRows = rows.Select(row => row.ToArray()).ToArray();
        }
        int columnWidth = Math.Max(80, (width - 4) / Math.Max(1, columns.Count));
        if (changed || control.ColumnWidth != columnWidth)
        {
            for (int i = 0; i < columns.Count; i++)
                SendMessageW(control.Handle, ListViewFirst + 30, i, columnWidth); // LVM_SETCOLUMNWIDTH
            control.ColumnWidth = columnWidth;
        }
        return changed;
    }

    private static nint SendStructure<T>(nint window, uint message, nint parameter, T value) where T : struct
    {
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<T>());
        try
        {
            Marshal.StructureToPtr(value, pointer, false);
            return SendMessageW(window, message, parameter, pointer);
        }
        finally { Marshal.FreeHGlobal(pointer); }
    }

    private bool ProcessCellEditorKey(ref Message message)
    {
        if (message.Id != 0x0100) return false; // WM_KEYDOWN
        if (cellEditor is { } editor && (message.Window == editor.Window || IsChild(editor.Window, message.Window)))
        {
            // The open drop-down consumes Return/Escape itself.
            bool choosing = message.Window == editor.ColumnChoice &&
                SendMessageW(editor.ColumnChoice, 0x0157, 0, 0) != 0; // CB_GETDROPPEDSTATE
            if (choosing) return false;
            if (message.WParam == 0x0d) { SubmitCellEdit(); return true; }
            if (message.WParam == 0x1b) { CloseCellEditor(); return true; }
        }
        if (byHandle.TryGetValue(message.Window, out var grid) && grid.Kind == "DataGrid" &&
            grid.Enabled && grid.Visible)
        {
            if (grid.RecordActions && cellEditor is null && message.WParam == 0x2d) // Insert
            {
                QueueEvent(new UiBackendEvent("RowInsert", grid.Id, GridRevision: grid.GridRevision));
                return true;
            }
            int row = ReadSelection(grid);
            if (grid.RecordActions && cellEditor is null && message.WParam == 0x2e && row >= 0) // Delete
            {
                QueueEvent(new UiBackendEvent("RowDelete", grid.Id, RowIndex: row, GridRevision: grid.GridRevision));
                return true;
            }
            if ((message.WParam == 0x71 || message.WParam == 0x0d) && grid.EditableColumns.Length > 0 && row >= 0)
            {
                StartCellEdit(grid, row, grid.EditableColumns[0]);
                return true;
            }
        }
        return false;
    }

    private void StartCellEdit(NativeControl grid, int row, int column)
    {
        if (!grid.Enabled || !grid.Visible || grid.LastRows is not { } rows ||
            grid.LastColumns is not { } headings || row < 0 || row >= rows.Length ||
            !grid.EditableColumns.Contains(column))
            return;
        CloseCellEditor();

        const uint style = 0x80c80000; // WS_POPUP | WS_CAPTION | WS_SYSMENU
        const uint extendedStyle = 0x00010001; // WS_EX_CONTROLPARENT | WS_EX_DLGMODALFRAME
        var bounds = new Rect { Right = Scale(440), Bottom = Scale(134) };
        if (!AdjustWindowRectEx(ref bounds, style, false, extendedStyle) || !GetWindowRect(handle, out var owner))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
        nint dialog = CreateWindowExW(extendedStyle, EditorClassName, "Edit data grid cell", style,
            owner.Left + (owner.Right - owner.Left - width) / 2,
            owner.Top + (owner.Bottom - owner.Top - height) / 2,
            width, height, handle, 0, GetModuleHandleW(null), 0);
        if (dialog == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            CreateEditorControl(dialog, "STATIC", "&Column", 0, 0, 12, 16, 72, 22, 0);
            var choice = CreateEditorControl(dialog, "COMBOBOX", "", 0, TabStop | 0x00200403,
                92, 12, 336, 160, EditorColumnId);
            CreateEditorControl(dialog, "STATIC", "&Value", 0, 0, 12, 51, 72, 22, 0);
            var entry = CreateEditorControl(dialog, "EDIT", "", 0x200, TabStop | 0x80,
                92, 46, 336, 26, EditorValueId);
            CreateEditorControl(dialog, "BUTTON", "OK", 0, TabStop | 1, 254, 88, 82, 30, EditorOkId);
            CreateEditorControl(dialog, "BUTTON", "Cancel", 0, TabStop, 346, 88, 82, 30, EditorCancelId);
            foreach (int index in grid.EditableColumns)
            {
                var text = Marshal.StringToHGlobalUni(headings[index]);
                try { SendMessageW(choice, 0x0143, 0, text); } // CB_ADDSTRING
                finally { Marshal.FreeHGlobal(text); }
            }
            SendMessageW(choice, 0x014e, Array.IndexOf(grid.EditableColumns, column), 0); // CB_SETCURSEL
            SendMessageW(entry, 0x00c5, 1_000_000, 0); // EM_SETLIMITTEXT
            cellEditor = new CellEditor(dialog, choice, entry, grid.Id, grid.GridRevision,
                row, grid.EditableColumns, rows[row]);
            LoadCellEditorValue();
            ShowWindow(dialog, 5);
            SetFocus(entry);
        }
        catch
        {
            cellEditor = null;
            DestroyWindow(dialog);
            throw;
        }
    }

    private static nint CreateEditorControl(nint dialog, string type, string text, uint extendedStyle, int style,
        int x, int y, int width, int height, int id)
    {
        nint child = CreateWindowExW(extendedStyle, type, text, (uint)(ChildStyle | 0x10000000 | style),
            Scale(x), Scale(y), Scale(width), Scale(height), dialog, id, GetModuleHandleW(null), 0);
        if (child == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        SendMessageW(child, 0x0030, SystemFont, 1); // WM_SETFONT
        return child;
    }

    private void LoadCellEditorValue()
    {
        if (cellEditor is not { } editor) return;
        int selected = (int)SendMessageW(editor.ColumnChoice, 0x0147, 0, 0); // CB_GETCURSEL
        if (selected < 0 || selected >= editor.Columns.Length) return;
        int column = editor.Columns[selected];
        SetWindowTextW(editor.Entry, column < editor.Values.Length ? editor.Values[column] : string.Empty);
        SendMessageW(editor.Entry, 0x00b1, 0, -1); // EM_SETSEL
    }

    private void SubmitCellEdit()
    {
        if (cellEditor is not { } editor) return;
        int index = (int)SendMessageW(editor.ColumnChoice, 0x0147, 0, 0);
        if (index < 0 || index >= editor.Columns.Length) return;
        string value = GetText(editor.Entry);
        CloseCellEditor();
        QueueEvent(new UiBackendEvent("CellEdit", editor.Id, value, RowIndex: editor.Row,
            ColumnIndex: editor.Columns[index], GridRevision: editor.Revision));
    }

    private void CloseCellEditor()
    {
        if (cellEditor is not { } editor) return;
        cellEditor = null;
        DestroyWindow(editor.Window);
    }

    private static nint DispatchEditorMessage(nint window, uint message, nint wParam, nint lParam)
    {
        try
        {
            if (activeBackend is { } backend && backend.cellEditor?.Window == window)
            {
                if (message == 0x0111) // WM_COMMAND
                {
                    int id = (int)((ulong)wParam & 0xffff), notification = (int)(((ulong)wParam >> 16) & 0xffff);
                    if (id == EditorOkId && notification == 0) backend.SubmitCellEdit();
                    else if (id == EditorCancelId && notification == 0) backend.CloseCellEditor();
                    else if (id == EditorColumnId && notification == 1) backend.LoadCellEditorValue();
                    return 0;
                }
                if (message == 0x0010) // WM_CLOSE
                {
                    backend.CloseCellEditor();
                    return 0;
                }
                if (message == 0x0002) backend.cellEditor = null; // WM_DESTROY
            }
            return DefWindowProcW(window, message, wParam, lParam);
        }
        catch (Exception error)
        {
            // An unmanaged callback must never unwind through Windows.
            if (activeBackend is { } backend)
            {
                backend.failure = error;
                backend.CloseCellEditor();
                PostMessageW(backend.handle, 0x0010, 0, 0);
            }
            return 0;
        }
    }

    private static bool IsContainer(UiControlSnapshot element) => element.Kind is "Panel" or "StackPanel" or "Grid";

    private string? ShowNativeSecretDialog(UiSecretDialogRequest request)
    {
        if (secretEditor is not null) throw new InvalidOperationException("A secret dialog is already open.");
        request.Cancellation.ThrowIfCancellationRequested();
        nint owner = Volatile.Read(ref handle);
        if (owner == 0) return null;

        const int panelWidth = 620, columns = 20, cellWidth = 29, cellHeight = 34, margin = 12;
        const uint style = 0x80c80000; // WS_POPUP | WS_CAPTION | WS_SYSMENU
        const uint exStyle = 0x00010001; // WS_EX_CONTROLPARENT | WS_EX_DLGMODALFRAME
        int messageHeight = Math.Clamp((request.Message.Length / 84 + request.Message.Count(c => c == '\n') + 1) * 20, 40, 100);
        int inputTop = margin + messageHeight + 6;
        bool cells = request.IndividualCells && request.Tokens.Count > 0;
        int rows = cells ? (request.Tokens.Count + columns - 1) / columns : 1;
        int statusTop = inputTop + rows * cellHeight + 6;
        var bounds = new Rect { Right = Scale(panelWidth), Bottom = Scale(statusTop + 70) };
        if (!AdjustWindowRectEx(ref bounds, style, false, exStyle) || !GetWindowRect(owner, out var ownerBounds))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
        nint dialog = CreateWindowExW(exStyle, SecretClassName, request.Title, style,
            ownerBounds.Left + (ownerBounds.Right - ownerBounds.Left - width) / 2,
            ownerBounds.Top + (ownerBounds.Bottom - ownerBounds.Top - height) / 2,
            width, height, owner, 0, GetModuleHandleW(null), 0);
        if (dialog == 0) throw new Win32Exception(Marshal.GetLastWin32Error());

        SecretEditor? editor = null;
        nint previousFocus = GetFocus();
        bool ownerWasEnabled = IsWindowEnabled(owner);
        nint existingCellEditor = cellEditor?.Window ?? 0;
        bool cellEditorWasEnabled = existingCellEditor != 0 && IsWindowEnabled(existingCellEditor);
        try
        {
            CreateEditorControl(dialog, "STATIC", request.Message, 0, 0x0080,
                margin, margin, panelWidth - 2 * margin, messageHeight, 0); // SS_NOPREFIX
            var entries = new List<nint>();
            int editStyle = TabStop | 0x0080 | (request.Conceal ? 0x0020 : 0); // ES_AUTOHSCROLL | ES_PASSWORD
            if (cells)
            {
                for (int i = 0; i < request.Tokens.Count; i++)
                {
                    var token = request.Tokens[i];
                    int x = margin + i % columns * cellWidth, y = inputTop + i / columns * cellHeight;
                    if (token.Kind == "Literal")
                        CreateEditorControl(dialog, "STATIC", token.Literal!, 0, 0x0281,
                            x, y, cellWidth - 4, 26, 0); // SS_CENTER | SS_CENTERIMAGE | SS_NOPREFIX
                    else
                    {
                        nint entry = CreateEditorControl(dialog, "EDIT", "", 0x0200, editStyle | 1,
                            x, y, cellWidth - 4, 26, 100 + entries.Count);
                        SendMessageW(entry, 0x00c5, 1, 0); // EM_SETLIMITTEXT
                        entries.Add(entry);
                    }
                }
            }
            else
            {
                nint entry = CreateEditorControl(dialog, "EDIT", "", 0x0200, editStyle,
                    margin, inputTop, panelWidth - 2 * margin, 26, 100);
                SendMessageW(entry, 0x00c5, request.Tokens.Count > 0 ? request.Tokens.Count : 4096, 0);
                entries.Add(entry);
            }
            string hint = request.Tokens.Count == 0 ? string.Empty : "Format: " + string.Concat(request.Tokens.Select(token => token.Kind switch
            {
                "Digit" => "#", "Letter" => "@", "Alphanumeric" => "?", "Any" => "*", _ => token.Literal
            }));
            if (hint.Length > 105) hint = "Enter a response matching the required format.";
            nint status = CreateEditorControl(dialog, "STATIC", hint, 0, 0x0080,
                margin, statusTop, panelWidth - 2 * margin, 28, 0);
            nint ok = CreateEditorControl(dialog, "BUTTON", "OK", 0, TabStop | 1,
                panelWidth - 186, statusTop + 28, 82, 30, EditorOkId);
            CreateEditorControl(dialog, "BUTTON", "Cancel", 0, TabStop,
                panelWidth - 94, statusTop + 28, 82, 30, EditorCancelId);
            editor = new SecretEditor(dialog, request, entries.ToArray(), status);
            secretEditor = editor;
            EnableWindow(owner, false);
            if (cellEditorWasEnabled) EnableWindow(existingCellEditor, false);
            ShowWindow(dialog, 5); // SW_SHOW
            SetFocus(entries.Count > 0 ? entries[0] : ok);
            using var registration = request.Cancellation.Register(() => PostMessageW(dialog, 0x0010, 0, 0));
            while (!editor.Closed)
            {
                int received = GetMessageW(out var message, 0, 0, 0);
                if (received < 0) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (received == 0)
                {
                    PostQuitMessage((int)message.WParam);
                    break;
                }
                if (ProcessSecretEditorKey(editor, ref message) || IsDialogMessageW(dialog, ref message)) continue;
                TranslateMessage(ref message);
                DispatchMessageW(ref message);
            }
            if (editor.Failure is not null) throw editor.Failure;
            request.Cancellation.ThrowIfCancellationRequested();
            return editor.Result;
        }
        finally
        {
            if (editor is not null) CloseSecretEditor(editor);
            else if (IsWindow(dialog)) DestroyWindow(dialog);
            secretEditor = null;
            if (IsWindow(owner) && ownerWasEnabled) EnableWindow(owner, true);
            if (cellEditorWasEnabled && IsWindow(existingCellEditor)) EnableWindow(existingCellEditor, true);
            if (previousFocus != 0 && IsWindow(previousFocus)) SetFocus(previousFocus);
        }
    }

    private static void CloseSecretEditor(SecretEditor editor)
    {
        if (editor.Closed) return;
        editor.Closed = true;
        editor.Updating = true;
        foreach (nint entry in editor.Entries)
            if (IsWindow(entry)) SetWindowTextW(entry, string.Empty);
        if (IsWindow(editor.Window)) DestroyWindow(editor.Window);
    }

    private static void SubmitSecret(SecretEditor editor)
    {
        string value;
        if (!editor.Request.IndividualCells || editor.Request.Tokens.Count == 0)
            value = GetText(editor.Entries[0]);
        else
        {
            var formatted = new StringBuilder();
            int index = 0;
            foreach (var token in editor.Request.Tokens)
                formatted.Append(token.Kind == "Literal" ? token.Literal : GetText(editor.Entries[index++]));
            value = formatted.ToString();
        }
        if (!editor.Request.IsValid(value))
        {
            SetWindowTextW(editor.Status, "The response does not match the required format.");
            if (editor.Entries.Length > 0)
            {
                SetFocus(editor.Entries[0]);
                SendMessageW(editor.Entries[0], 0x00b1, 0, -1); // EM_SETSEL
            }
            return;
        }
        editor.Result = value;
        CloseSecretEditor(editor);
    }

    private static void AdvanceSecretEntry(SecretEditor editor, nint entry)
    {
        if (editor.Updating || editor.Closed) return;
        int index = Array.IndexOf(editor.Entries, entry);
        if (editor.Request.IndividualCells && index >= 0 && index < editor.Entries.Length - 1 &&
            GetWindowTextLengthW(entry) == 1 && GetFocus() == entry)
        {
            SetFocus(editor.Entries[index + 1]);
            SendMessageW(editor.Entries[index + 1], 0x00b1, 0, -1);
        }
    }

    private static bool ProcessSecretEditorKey(SecretEditor editor, ref Message message)
    {
        if (message.Id != 0x0100 || (message.Window != editor.Window && !IsChild(editor.Window, message.Window))) return false; // WM_KEYDOWN
        if (message.WParam == 0x0d) { SubmitSecret(editor); return true; }
        if (message.WParam == 0x1b) { CloseSecretEditor(editor); return true; }
        if (editor.Request.IndividualCells)
        {
            int entryIndex = Array.IndexOf(editor.Entries, message.Window);
            if (entryIndex >= 0 && message.WParam == 'V' && GetKeyState(0x11) < 0 && TryPasteSecret(editor)) // Ctrl+V
                return true;
            if (entryIndex > 0 && message.WParam == 0x08 && GetWindowTextLengthW(message.Window) == 0)
            {
                SetFocus(editor.Entries[entryIndex - 1]);
                SendMessageW(editor.Entries[entryIndex - 1], 0x00b1, 0, -1);
                return true;
            }
        }
        return false;
    }

    private static bool TryPasteSecret(SecretEditor editor)
    {
        // The user explicitly requested paste. Accept either the complete
        // formatted mask or its editable characters and fill the native cells.
        if (editor.Request.Tokens.Count == 0 || ReadClipboardText(editor.Window) is not { } input) return false;
        string formatted = input;
        if (!editor.Request.IsValid(formatted) && input.Length == editor.Entries.Length)
        {
            var withLiterals = new StringBuilder();
            int source = 0;
            foreach (var token in editor.Request.Tokens)
            {
                if (token.Kind == "Literal") withLiterals.Append(token.Literal);
                else withLiterals.Append(input[source++]);
            }
            formatted = withLiterals.ToString();
        }
        if (!editor.Request.IsValid(formatted)) return false;

        editor.Updating = true;
        try
        {
            int cell = 0;
            for (int position = 0; position < editor.Request.Tokens.Count; position++)
                if (editor.Request.Tokens[position].Kind != "Literal")
                    SetWindowTextW(editor.Entries[cell++], formatted[position].ToString());
            if (editor.Entries.Length > 0) SetFocus(editor.Entries[^1]);
        }
        finally { editor.Updating = false; }
        return true;
    }

    private static string? ReadClipboardText(nint owner)
    {
        if (!OpenClipboard(owner)) return null;
        try
        {
            nint data = GetClipboardData(13); // CF_UNICODETEXT
            if (data == 0) return null;
            nuint size = GlobalSize(data);
            if (size is < 2 or > 8194) return null;
            nint text = GlobalLock(data);
            if (text == 0) return null;
            try
            {
                int length = 0;
                while (length < (int)size / 2 && Marshal.ReadInt16(text, length * 2) != 0) length++;
                return Marshal.PtrToStringUni(text, length);
            }
            finally { GlobalUnlock(data); }
        }
        finally { CloseClipboard(); }
    }

    private static nint DispatchSecretMessage(nint window, uint message, nint wParam, nint lParam)
    {
        try
        {
            if (activeBackend?.secretEditor is { } editor && editor.Window == window)
            {
                if (message == 0x0111) // WM_COMMAND
                {
                    int id = (int)((ulong)wParam & 0xffff), notification = (int)(((ulong)wParam >> 16) & 0xffff);
                    if (id == EditorOkId && notification == 0) SubmitSecret(editor);
                    else if (id == EditorCancelId && notification == 0) CloseSecretEditor(editor);
                    else if (notification == 0x0300) AdvanceSecretEntry(editor, lParam); // EN_CHANGE
                    return 0;
                }
                if (message == 0x0010) { CloseSecretEditor(editor); return 0; } // WM_CLOSE
                if (message == 0x0002) editor.Closed = true; // WM_DESTROY
            }
            return DefWindowProcW(window, message, wParam, lParam);
        }
        catch (Exception)
        {
            if (activeBackend?.secretEditor is { } editor)
            {
                editor.Failure = new InvalidOperationException("The Windows secret dialog failed.");
                CloseSecretEditor(editor);
            }
            return 0;
        }
    }

    private static bool IsMenu(UiControlSnapshot element) => element.Kind is "MenuBar" or "Menu" or "MenuItem" or "Separator";

    private static IEnumerable<UiControlSnapshot> LayoutChildren(UiControlSnapshot element) =>
        element.Children.Where(child => !IsMenu(child));

    private static void Arrange(UiControlSnapshot element, int x, int y, int width, int height,
        bool enabled, bool visible, List<Placement> output)
    {
        enabled &= element.Enabled;
        visible &= element.Visible;
        if (IsMenu(element)) return;
        if (!IsContainer(element))
        {
            output.Add(new Placement(element, x, y, width, height, enabled, visible));
            return;
        }

        if (element.Kind == "Grid")
        {
            ArrangeGrid(element, x, y, width, height, enabled, visible, output);
            return;
        }
        bool horizontal = element.Orientation == "Horizontal";
        int available = horizontal ? width : height;
        var children = LayoutChildren(element).ToArray();
        var visibleChildren = children.Where(child => child.Visible).ToArray();
        int gaps = Math.Max(0, visibleChildren.Length - 1) * element.Spacing;
        int preferred = visibleChildren.Sum(child => horizontal ? PreferredWidth(child) : PreferredHeight(child));
        int remaining = Math.Max(0, available - gaps - preferred);
        int automaticWidths = horizontal ? visibleChildren.Count(child => child.Width == 0) : 0;
        int automaticHeights = horizontal ? 0 : visibleChildren.Count(ExpandsVertically);
        int cursor = 0;
        foreach (var child in children)
        {
            int childWidth = horizontal ? PreferredWidth(child) + (child.Width == 0 && automaticWidths > 0 ? remaining / automaticWidths : 0) :
                child.Width > 0 ? Math.Min(child.Width, width) : width;
            int childHeight = horizontal ? Math.Min(child.Height > 0 ? child.Height : PreferredHeight(child), height) :
                PreferredHeight(child) + (ExpandsVertically(child) && automaticHeights > 0 ? remaining / automaticHeights : 0);
            if (horizontal) childWidth = Math.Max(0, Math.Min(childWidth, width - cursor));
            else childHeight = Math.Max(0, Math.Min(childHeight, height - cursor));
            Arrange(child, horizontal ? x + cursor : x, horizontal ? y : y + cursor,
                childWidth, childHeight, enabled, visible, output);
            if (child.Visible) cursor += (horizontal ? childWidth : childHeight) + element.Spacing;
        }
    }

    private static bool ExpandsVertically(UiControlSnapshot element) =>
        element.Height == 0 && element.Kind is "Grid" or "DataGrid" or "ListBox" or "Canvas";

    private static void ArrangeGrid(UiControlSnapshot element, int x, int y, int width, int height,
        bool enabled, bool visible, List<Placement> output)
    {
        var columns = PreferredTracks(element, true);
        var rows = PreferredTracks(element, false);
        int columnGap = FitTracks(columns, width, element.Spacing);
        int rowGap = FitTracks(rows, height, element.Spacing);
        foreach (var child in LayoutChildren(element))
        {
            int left = columns.Take(child.Column).Sum() + columnGap * child.Column;
            int top = rows.Take(child.Row).Sum() + rowGap * child.Row;
            int cellWidth = columns.Skip(child.Column).Take(child.ColumnSpan).Sum() + columnGap * (child.ColumnSpan - 1);
            int cellHeight = rows.Skip(child.Row).Take(child.RowSpan).Sum() + rowGap * (child.RowSpan - 1);
            int childWidth = child.Width > 0 ? Math.Min(cellWidth, child.Width) : cellWidth;
            int childHeight = child.Height > 0 ? Math.Min(cellHeight, child.Height) :
                child.Kind == "ComboBox" ? Math.Min(cellHeight, PreferredHeight(child)) : cellHeight;
            Arrange(child, x + left, y + top, childWidth, childHeight, enabled, visible, output);
        }
    }

    private static int[] PreferredTracks(UiControlSnapshot grid, bool horizontal)
    {
        var children = LayoutChildren(grid).ToArray();
        if (children.Length == 0) return [];
        var tracks = new int[children.Max(child => horizontal ? child.Column + child.ColumnSpan : child.Row + child.RowSpan)];
        foreach (var child in children.Where(child => child.Visible))
        {
            int first = horizontal ? child.Column : child.Row;
            int span = horizontal ? child.ColumnSpan : child.RowSpan;
            int desired = horizontal ? PreferredWidth(child) : PreferredHeight(child);
            int perTrack = (Math.Max(0, desired - grid.Spacing * (span - 1)) + span - 1) / span;
            for (int i = first; i < first + span; i++) tracks[i] = Math.Max(tracks[i], perTrack);
        }
        return tracks;
    }

    // Return the actual gap, keeping all tracks inside the available client area
    // even when the user shrinks the window below the preferred dimensions.
    private static int FitTracks(int[] tracks, int available, int spacing)
    {
        if (tracks.Length == 0) return 0;
        int gap = tracks.Length > 1 ? Math.Min(spacing, available / (tracks.Length - 1)) : 0;
        int area = Math.Max(0, available - gap * (tracks.Length - 1));
        int required = tracks.Sum();
        int allocated = 0;
        for (int i = 0; i < tracks.Length; i++)
        {
            int size = required > area
                ? (int)((long)tracks[i] * area / required)
                : tracks[i] + (area - required) / tracks.Length;
            tracks[i] = size;
            allocated += size;
        }
        tracks[^1] += area - allocated;
        return gap;
    }

    private static int PreferredWidth(UiControlSnapshot element)
    {
        if (element.Width > 0) return element.Width;
        if (!IsContainer(element)) return element.Kind switch
        {
            "TextBox" or "ComboBox" or "ListBox" => 160,
            "DataGrid" => 320,
            "Canvas" => element.CanvasWidth > 0 ? element.CanvasWidth : 320,
            _ => 100
        };
        if (element.Kind == "Grid")
        {
            var tracks = PreferredTracks(element, true);
            return tracks.Sum() + Math.Max(0, tracks.Length - 1) * element.Spacing;
        }
        var visible = LayoutChildren(element).Where(child => child.Visible).ToArray();
        if (visible.Length == 0) return 0;
        return element.Orientation == "Horizontal" ? visible.Sum(PreferredWidth) + element.Spacing * (visible.Length - 1) : visible.Max(PreferredWidth);
    }

    private static int PreferredHeight(UiControlSnapshot element)
    {
        if (element.Height > 0) return element.Height;
        if (!IsContainer(element)) return element.Kind switch
        {
            "Label" => 24,
            "ListBox" => 120,
            "DataGrid" => 180,
            "Canvas" => element.CanvasHeight > 0 ? element.CanvasHeight : 180,
            _ => 30
        };
        if (element.Kind == "Grid")
        {
            var tracks = PreferredTracks(element, false);
            return tracks.Sum() + Math.Max(0, tracks.Length - 1) * element.Spacing;
        }
        var visible = LayoutChildren(element).Where(child => child.Visible).ToArray();
        if (visible.Length == 0) return 0;
        return element.Orientation == "Horizontal" ? visible.Max(PreferredHeight) : visible.Sum(PreferredHeight) + element.Spacing * (visible.Length - 1);
    }

    private static string GetText(nint window)
    {
        var text = new StringBuilder(GetWindowTextLengthW(window) + 1);
        GetWindowTextW(window, text, text.Capacity);
        return text.ToString();
    }

    private static string ShowNativeDialog(nint owner, UiDialogRequest request)
    {
        switch (request.Kind)
        {
            case "Message":
                if (MessageBoxW(owner, request.Message, request.Title, 0x0040u) == 0)
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                return "OK";
            case "Confirm":
                return MessageBoxW(owner, request.Message, request.Title, 0x0023u) switch
                {
                    6 => "Yes",
                    7 => "No",
                    2 => "Cancel",
                    _ => throw new Win32Exception(Marshal.GetLastWin32Error())
                };
            case "OpenFile":
            case "SaveFile":
                return SelectFile(owner, request, request.Kind == "SaveFile");
            default:
                throw new InvalidOperationException($"Unsupported Windows dialog kind '{request.Kind}'.");
        }
    }

    private static string ShowCancelableDialog(nint owner, UiDialogRequest request)
    {
        request.Cancellation.ThrowIfCancellationRequested();
        if (!request.Cancellation.CanBeCanceled) return ShowNativeDialog(owner, request);

        uint thread = GetCurrentThreadId();
        var gate = new object();
        bool active = true;
        // A cancellation can occur before the native dialog creates its HWND.
        // Retry until the modal loop exits, targeting only this STA's owned dialogs.
        using var timer = new Timer(_ =>
        {
            lock (gate)
            {
                if (!active) return;
                EnumThreadWindows(thread, (window, _) =>
                {
                    var type = new StringBuilder(32);
                    GetClassNameW(window, type, type.Capacity);
                    if (type.ToString() == "#32770")
                    {
                        for (nint parent = GetWindow(window, 4); parent != 0; parent = GetWindow(parent, 4)) // GW_OWNER
                        {
                            if (parent != owner) continue;
                            PostMessageW(window, 0x0010, 0, 0); // WM_CLOSE
                            break;
                        }
                    }
                    return true;
                }, 0);
            }
        }, null, Timeout.Infinite, Timeout.Infinite);
        using var registration = request.Cancellation.Register(() => timer.Change(0, 25));
        try
        {
            request.Cancellation.ThrowIfCancellationRequested();
            string result = ShowNativeDialog(owner, request);
            request.Cancellation.ThrowIfCancellationRequested();
            return result;
        }
        finally
        {
            lock (gate) active = false;
        }
    }

    private static string SelectFile(nint owner, UiDialogRequest request, bool save)
    {
        const int capacity = 32768;
        string initial = request.Message;
        bool isDirectory = Directory.Exists(initial);
        string directory = isDirectory ? Path.GetFullPath(initial) : Path.GetDirectoryName(initial) ?? string.Empty;
        string filename = isDirectory ? string.Empty : Path.GetFileName(initial);
        // Specify the directory independently from the filename. Explorer may
        // otherwise keep the previously used directory when a full file path
        // is supplied for a subsequent Open or Save dialog.
        if (directory.Length != 0) directory = Path.GetFullPath(directory);
        if (filename.Length >= capacity) throw new ArgumentException("The initial file path is too long.");

        var buffer = Marshal.AllocHGlobal(capacity * sizeof(char));
        var filter = Marshal.StringToHGlobalUni("All files (*.*)\0*.*\0\0");
        var title = Marshal.StringToHGlobalUni(request.Title);
        var initialDirectory = directory.Length > 0 ? Marshal.StringToHGlobalUni(directory) : 0;
        try
        {
            char[] file = (filename + '\0').ToCharArray();
            Marshal.Copy(file, 0, buffer, file.Length);
            var parameters = new OpenFileName
            {
                Size = (uint)Marshal.SizeOf<OpenFileName>(),
                Owner = owner,
                Filter = filter,
                FilterIndex = 1,
                File = buffer,
                MaxFile = capacity,
                Title = title,
                InitialDir = initialDirectory,
                Flags = 0x0008080cu | (save ? 0x0002u : 0x1000u) // EXPLORER, PATHMUSTEXIST, NOCHANGEDIR, HIDEREADONLY
            };
            bool accepted = save ? GetSaveFileNameW(ref parameters) : GetOpenFileNameW(ref parameters);
            if (accepted) return Marshal.PtrToStringUni(buffer) ?? string.Empty;
            uint error = CommDlgExtendedError();
            if (error != 0) throw new InvalidOperationException($"Windows file dialog failed (0x{error:x}).");
            return string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(initialDirectory);
            Marshal.FreeHGlobal(title);
            Marshal.FreeHGlobal(filter);
            Marshal.FreeHGlobal(buffer);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint WindowProcedure(nint window, uint message, nint wParam, nint lParam);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate bool EnumWindowProcedure(nint window, nint parameter);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Size, Style;
        public WindowProcedure Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? Menu;
        public string Class;
        public nint SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PaintInfo
    {
        public nint Dc;
        public int Erase;
        public Rect Area;
        public int Restore, IncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInformation
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, ImageSize;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ColorsUsed, ColorsImportant, Color;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nint WParam, LParam;
        public uint Time;
        public int X, Y;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CommonControls { public uint Size, Classes; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NotificationHeader
    {
        public nint Window;
        public nuint Id;
        public int Code;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ListViewNotification
    {
        public NotificationHeader Header;
        public int Item, SubItem;
        public uint NewState, OldState, Changed;
        public int X, Y;
        public nint Parameter;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ListViewColumn
    {
        public uint Mask;
        public int Format, Width;
        public nint Text;
        public int TextLength, SubItem, Image, Order, MinWidth, DefaultWidth, IdealWidth;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ListViewItem
    {
        public uint Mask;
        public int Item, SubItem;
        public uint State, StateMask;
        public nint Text;
        public int TextLength, Image;
        public nint Parameter;
        public int Indent, Group;
        public uint ColumnCount;
        public nint Columns, ColumnFormats;
        public int GroupIndex;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenFileName
    {
        public uint Size;
        public nint Owner, Instance, Filter, CustomFilter;
        public uint MaxCustomFilter, FilterIndex;
        public nint File;
        public uint MaxFile;
        public nint FileTitle;
        public uint MaxFileTitle;
        public nint InitialDir, Title;
        public uint Flags;
        public ushort FileOffset, FileExtension;
        public nint DefaultExtension, CustomData, Hook, Template, ReservedPointer;
        public uint Reserved, FlagsEx;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint GetModuleHandleW(string? name);
    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint concurrencyModel);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint memory);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WindowClass windowClass);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern nint CreateWindowExW(uint exStyle, string className, string name, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint args);
    [DllImport("user32.dll")] private static extern nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern int GetMessageW(out Message message, nint window, uint first, uint last);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll")] private static extern nint DispatchMessageW(ref Message message);
    [DllImport("user32.dll")] private static extern bool IsDialogMessageW(nint window, ref Message message);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll", EntryPoint = "UpdateWindow")] private static extern bool NativeUpdateWindow(nint window);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool AdjustWindowRectEx(ref Rect bounds, uint style, bool menu, uint exStyle);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out Rect bounds);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(nint window, nint bounds, bool erase);
    [DllImport("user32.dll")] private static extern nint BeginPaint(nint window, out PaintInfo paint);
    [DllImport("user32.dll")] private static extern bool EndPaint(nint window, ref PaintInfo paint);
    [DllImport("user32.dll")] private static extern int FillRect(nint dc, ref Rect bounds, nint brush);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(nint dc, int mode);
    [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(nint dc, int x, int y, nint previous);
    [DllImport("gdi32.dll")] private static extern int StretchDIBits(nint dc, int xDest, int yDest, int destWidth, int destHeight,
        int xSrc, int ySrc, int srcWidth, int srcHeight, [In] byte[] pixels, ref BitmapInformation info, uint usage, uint operation);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowRect(nint window, out Rect bounds);
    [DllImport("user32.dll")] private static extern bool IsChild(nint parent, nint window);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] private static extern nint GetFocus();
    [DllImport("user32.dll")] private static extern short GetKeyState(int key);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern nint SetCapture(nint window);
    [DllImport("user32.dll")] private static extern nint GetCapture();
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(nint window, ref Point point);
    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern nint SetFocus(nint window);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool EnableWindow(nint window, bool enabled);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowTextW(nint window, string text);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLengthW(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint window, StringBuilder text, int capacity);
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("comctl32.dll", SetLastError = true)] private static extern bool InitCommonControlsEx(ref CommonControls controls);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint CreateMenu();
    [DllImport("user32.dll", SetLastError = true)] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool AppendMenuW(nint menu, uint flags, nuint item, string? text);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetMenu(nint window, nint menu);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] private static extern bool DrawMenuBar(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern int MessageBoxW(nint owner, string text, string title, uint flags);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, EnumWindowProcedure callback, nint parameter);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint window, EnumWindowProcedure callback, nint parameter);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] private static extern int SetWindowTheme(nint window, string? subAppName, string? subIdList);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint window, StringBuilder text, int capacity);
    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode)] private static extern bool GetOpenFileNameW(ref OpenFileName parameters);
    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode)] private static extern bool GetSaveFileNameW(ref OpenFileName parameters);
    [DllImport("comdlg32.dll")] private static extern uint CommDlgExtendedError();
    [DllImport("user32.dll")] private static extern nint LoadCursorW(nint instance, nint resource);
    [DllImport("gdi32.dll")] private static extern nint GetStockObject(int index);
}
