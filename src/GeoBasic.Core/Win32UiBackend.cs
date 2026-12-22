using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace GeoBasic.Core;

/// <summary>Native Windows controls on an independent STA message-loop thread.</summary>
internal sealed class Win32UiBackend : IUiBackend
{
    private const string ClassName = "GeoBasic.NativeWindow";
    private const uint WorkMessage = 0x8000 + 17;
    private const uint WindowStyle = 0x00cf0000 | 0x02000000;
    private const int ChildStyle = 0x40000000 | 0x04000000;
    private const int TabStop = 0x00010000;
    private const int Gap = 8, Padding = 12;
    private const int ShowNoActivate = 4;
    [ThreadStatic]
    private static Win32UiBackend? activeBackend;
    private static readonly WindowProcedure Procedure = DispatchWindowMessage;

    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentQueue<WorkItem> work = new();
    private readonly BlockingCollection<UiBackendEvent> events = new();
    private readonly ConcurrentDictionary<long, string> deliveredText = new();
    private readonly ConcurrentDictionary<long, bool> deliveredCheck = new();
    private readonly Dictionary<long, NativeControl> controls = new();
    private readonly Dictionary<nint, NativeControl> byHandle = new();
    private Thread? uiThread;
    private nint handle;
    private UiWindowSnapshot? snapshot;
    private Exception? failure;
    private bool updating;
    private int disposed;

    private sealed record WorkItem(Action Execute, TaskCompletionSource Completion);
    private sealed record Placement(UiControlSnapshot Element, int X, int Y, int Width, int Height, bool Enabled, bool Visible);
    private sealed class NativeControl(long id, string kind, nint handle)
    {
        public long Id { get; } = id;
        public string Kind { get; } = kind;
        public nint Handle { get; } = handle;
        public string? LastText { get; set; }
        public bool? LastCheck { get; set; }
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
        if (Volatile.Read(ref disposed) != 0) return null;
        bool received;
        UiBackendEvent? item;
        try
        {
            int milliseconds = timeout == Timeout.InfiniteTimeSpan ? Timeout.Infinite :
                (int)Math.Clamp(Math.Ceiling(timeout.TotalMilliseconds), 0, int.MaxValue);
            received = events.TryTake(out item, milliseconds, cancellationToken);
        }
        catch (InvalidOperationException) when (events.IsCompleted)
        {
            received = false;
            item = null;
        }
        if (!received)
        {
            if (failure is not null) throw new InvalidOperationException("The Windows UI thread stopped unexpectedly.", failure);
            return null;
        }
        if (item!.ElementId is long id)
        {
            if (item.Text is not null) deliveredText[id] = item.Text;
            if (item.Checked.HasValue) deliveredCheck[id] = item.Checked.Value;
        }
        return item;
    }

    public void Close()
    {
        RunOnUiThread(() =>
        {
            var window = Volatile.Read(ref handle);
            if (window != 0 && !DestroyWindow(window)) throw new Win32Exception(Marshal.GetLastWin32Error());
        });
        if (uiThread is { IsAlive: true } && !ReferenceEquals(Thread.CurrentThread, uiThread) &&
            !uiThread.Join(TimeSpan.FromSeconds(5)))
            throw new InvalidOperationException("The Windows UI thread did not close within five seconds.");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0) Close();
    }

    private void ThreadMain(UiWindowSnapshot initial)
    {
        activeBackend = this;
        try
        {
            nint module = GetModuleHandleW(null);
            var windowClass = new WindowClass
            {
                Size = (uint)Marshal.SizeOf<WindowClass>(),
                Procedure = Procedure,
                Instance = module,
                Cursor = LoadCursorW(0, (nint)32512),
                Background = (nint)6, // COLOR_WINDOW + 1
                Class = ClassName
            };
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
                var current = Volatile.Read(ref handle);
                if (current != 0 && IsDialogMessageW(current, ref message)) continue;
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
            activeBackend = null;
        }
    }

    private void RunOnUiThread(Action execute)
    {
        if (ReferenceEquals(Thread.CurrentThread, uiThread)) { execute(); return; }
        var window = Volatile.Read(ref handle);
        if (window == 0)
        {
            if (failure is not null) throw new InvalidOperationException("The Windows UI thread failed.", failure);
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
        completion.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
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
                if (snapshot is not null && !updating && Volatile.Read(ref handle) != 0) ApplyLayout(snapshot);
                return 0;
            case 0x0111: // WM_COMMAND
                if (!updating && byHandle.TryGetValue(lParam, out var control))
                {
                    int notification = (int)((unchecked((ulong)wParam) >> 16) & 0xffff);
                    if (control.Kind == "TextBox" && notification == 0x0300) // EN_CHANGE
                        events.Add(new UiBackendEvent("Change", control.Id, GetText(control.Handle)));
                    else if (notification == 0 && control.Kind == "Button") // BN_CLICKED
                        events.Add(new UiBackendEvent("Click", control.Id, GetText(control.Handle)));
                    else if (notification == 0 && control.Kind == "CheckBox")
                        events.Add(new UiBackendEvent("Change", control.Id, Checked: SendMessageW(control.Handle, 0x00f0, 0, 0) == 1));
                }
                return 0;
            case 0x0010: // WM_CLOSE
                DestroyWindow(window);
                return 0;
            case 0x0002: // WM_DESTROY
                Volatile.Write(ref handle, 0);
                events.Add(new UiBackendEvent("Close"));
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
        if (previous?.Width != current.Width || previous?.Height != current.Height)
        {
            var dimensions = ClientDimensions(current);
            SetWindowPos(window, 0, 0, 0, dimensions.Width, dimensions.Height, 0x0002 | 0x0004 | 0x0010);
        }
        ApplyLayout(current);
    }

    private static (int Width, int Height) ClientDimensions(UiWindowSnapshot window)
    {
        Rect bounds = new() { Right = window.Width, Bottom = window.Height };
        if (!AdjustWindowRectEx(ref bounds, WindowStyle, false, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return (bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
    }

    private void ApplyLayout(UiWindowSnapshot window)
    {
        nint parent = Volatile.Read(ref handle);
        if (parent == 0 || !GetClientRect(parent, out var rect)) return;
        updating = true;
        try
        {
            var placements = new List<Placement>();
            Arrange(window.Root, Padding, Padding, Math.Max(0, rect.Right - 2 * Padding),
                Math.Max(0, rect.Bottom - 2 * Padding), true, true, placements);
            var ids = placements.Select(item => item.Element.Id).ToHashSet();
            foreach (var control in controls.Values.Where(control => !ids.Contains(control.Id)).ToArray())
            {
                controls.Remove(control.Id);
                byHandle.Remove(control.Handle);
                deliveredText.TryRemove(control.Id, out _);
                deliveredCheck.TryRemove(control.Id, out _);
                DestroyWindow(control.Handle);
            }

            nint previousControl = 0;
            foreach (var placement in placements)
            {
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

    private static NativeControl CreateControl(nint parent, Placement placement)
    {
        var element = placement.Element;
        string nativeClass = element.Kind switch
        {
            "Label" => "STATIC",
            "TextBox" => "EDIT",
            "Button" or "CheckBox" => "BUTTON",
            _ => throw new InvalidOperationException($"The Windows UI backend cannot render '{element.Kind}'.")
        };
        uint style = (uint)(ChildStyle | (element.Kind == "Label" ? 0 : TabStop) | (element.Kind switch
        {
            "TextBox" => 0x0080, // ES_AUTOHSCROLL
            "CheckBox" => 0x0003, // BS_AUTOCHECKBOX
            _ => 0
        }));
        uint extendedStyle = element.Kind == "TextBox" ? 0x00000200u : 0; // WS_EX_CLIENTEDGE
        var control = CreateWindowExW(extendedStyle, nativeClass, element.Text, style, placement.X, placement.Y,
            placement.Width, placement.Height, parent, 0, GetModuleHandleW(null), 0);
        if (control == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        SendMessageW(control, 0x0030, GetStockObject(17), 1); // WM_SETFONT / DEFAULT_GUI_FONT
        if (element.Kind == "TextBox") SendMessageW(control, 0x00c5, 1_000_000, 0); // EM_SETLIMITTEXT
        return new NativeControl(element.Id, element.Kind, control);
    }

    private void ApplyControl(NativeControl control, Placement placement, nint previousControl)
    {
        var element = placement.Element;
        if (control.LastText != element.Text)
        {
            // Do not overwrite more recent native input when the interpreter
            // acknowledges an earlier queued change event.
            bool acknowledgement = control.Kind == "TextBox" && deliveredText.TryRemove(control.Id, out var input) && input == element.Text;
            if (!acknowledgement) SetWindowTextW(control.Handle, element.Text);
            control.LastText = element.Text;
        }
        if (element.Kind == "CheckBox" && control.LastCheck != element.Checked)
        {
            bool acknowledgement = deliveredCheck.TryRemove(control.Id, out bool input) && input == element.Checked;
            if (!acknowledgement) SendMessageW(control.Handle, 0x00f1, element.Checked ? 1 : 0, 0); // BM_SETCHECK
            control.LastCheck = element.Checked;
        }
        EnableWindow(control.Handle, placement.Enabled);
        SetWindowPos(control.Handle, previousControl, placement.X, placement.Y, placement.Width, placement.Height,
            0x0010 | (placement.Visible ? 0x0040u : 0x0080u)); // SWP_NOACTIVATE / SHOW/HIDEWINDOW
    }

    private static bool IsContainer(UiControlSnapshot element) => element.Kind is "Panel" or "StackPanel";

    private static void Arrange(UiControlSnapshot element, int x, int y, int width, int height,
        bool enabled, bool visible, List<Placement> output)
    {
        enabled &= element.Enabled;
        visible &= element.Visible;
        if (!IsContainer(element))
        {
            output.Add(new Placement(element, x, y, width, height, enabled, visible));
            return;
        }

        bool horizontal = element.Orientation == "Horizontal";
        int available = horizontal ? width : height;
        var visibleChildren = element.Children.Where(child => child.Visible).ToArray();
        int gaps = Math.Max(0, visibleChildren.Length - 1) * Gap;
        int preferred = visibleChildren.Sum(child => horizontal ? PreferredWidth(child) : PreferredHeight(child));
        int remaining = Math.Max(0, available - gaps - preferred);
        int automaticWidths = horizontal ? visibleChildren.Count(child => child.Width == 0) : 0;
        int cursor = 0;
        foreach (var child in element.Children)
        {
            int childWidth = horizontal ? PreferredWidth(child) + (child.Width == 0 && automaticWidths > 0 ? remaining / automaticWidths : 0) :
                child.Width > 0 ? Math.Min(child.Width, width) : width;
            int childHeight = horizontal ? Math.Min(child.Height > 0 ? child.Height : PreferredHeight(child), height) : PreferredHeight(child);
            if (horizontal) childWidth = Math.Max(0, Math.Min(childWidth, width - cursor));
            else childHeight = Math.Max(0, Math.Min(childHeight, height - cursor));
            Arrange(child, horizontal ? x + cursor : x, horizontal ? y : y + cursor,
                childWidth, childHeight, enabled, visible, output);
            if (child.Visible) cursor += (horizontal ? childWidth : childHeight) + Gap;
        }
    }

    private static int PreferredWidth(UiControlSnapshot element)
    {
        if (element.Width > 0) return element.Width;
        if (!IsContainer(element)) return element.Kind == "TextBox" ? 160 : 100;
        var visible = element.Children.Where(child => child.Visible).ToArray();
        if (visible.Length == 0) return 0;
        return element.Orientation == "Horizontal" ? visible.Sum(PreferredWidth) + Gap * (visible.Length - 1) : visible.Max(PreferredWidth);
    }

    private static int PreferredHeight(UiControlSnapshot element)
    {
        if (element.Height > 0) return element.Height;
        if (!IsContainer(element)) return element.Kind == "Label" ? 24 : 30;
        var visible = element.Children.Where(child => child.Visible).ToArray();
        if (visible.Length == 0) return 0;
        return element.Orientation == "Horizontal" ? visible.Max(PreferredHeight) : visible.Sum(PreferredHeight) + Gap * (visible.Length - 1);
    }

    private static string GetText(nint window)
    {
        var text = new StringBuilder(GetWindowTextLengthW(window) + 1);
        GetWindowTextW(window, text, text.Capacity);
        return text.ToString();
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint WindowProcedure(nint window, uint message, nint wParam, nint lParam);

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
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nint WParam, LParam;
        public uint Time;
        public int X, Y;
        public uint Reserved;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint GetModuleHandleW(string? name);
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
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool EnableWindow(nint window, bool enabled);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowTextW(nint window, string text);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLengthW(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint window, StringBuilder text, int capacity);
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nint LoadCursorW(nint instance, nint resource);
    [DllImport("gdi32.dll")] private static extern nint GetStockObject(int index);
}
