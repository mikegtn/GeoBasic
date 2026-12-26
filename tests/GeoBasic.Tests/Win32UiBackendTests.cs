using System.Runtime.InteropServices;
using System.Net;
using System.Net.Sockets;
using System.Text;
using GeoBasic.Core;
using SkiaSharp;

internal static class Win32UiBackendTests
{
    // Opt-in: the native fixture sends messages only to its own controls.
    public static void NativeFixture()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var type = typeof(UiBackends).Assembly.GetType("GeoBasic.Core.Win32UiBackend", throwOnError: true)!;
        using var backend = (IUiBackend)Activator.CreateInstance(type, nonPublic: true)!;
        var menu = Control(1, "Menu", "File") with
        {
            Children = [Control(2, "MenuItem", "Open"), Control(3, "Separator"), Control(4, "MenuItem", "Unavailable") with { Enabled = false }]
        };
        var bar = Control(5, "MenuBar") with { Children = [menu] };
        var list = Control(6, "ListBox") with { Items = ["Bath Spa", "Bristol", "Cardiff"], SelectedIndex = 1 };
        var combo = Control(7, "ComboBox") with { Column = 1, Items = ["Local", "Express"], SelectedIndex = 0 };
        var data = Control(8, "DataGrid") with
        {
            Row = 1, ColumnSpan = 2, Columns = ["Station", "Code"],
            Rows = [["Bath Spa", "BTH"], ["Bristol", "BRI"]], SelectedIndex = 0
        };
        var grid = Control(9, "Grid") with { Spacing = 12, Children = [list, combo, data] };
        var root = Control(10, "StackPanel") with { Children = [bar, grid] };
        var window = new UiWindowSnapshot("GeoBasic Windows fixture " + Guid.NewGuid().ToString("N"), 600, 400, root);
        backend.Open(window);
        nint owner = FindWindowW("GeoBasic.NativeWindow", window.Title);
        Require(owner != 0, "Native window not found.");
        nint listHandle = Child(owner, "LISTBOX");
        nint comboHandle = Child(owner, "COMBOBOX");
        nint tableHandle = Child(owner, "SysListView32");
        nint font = SendMessageW(listHandle, 0x0031, 0, 0); // WM_GETFONT
        Require(font != 0 && SendMessageW(comboHandle, 0x0031, 0, 0) == font &&
            SendMessageW(tableHandle, 0x0031, 0, 0) == font, "Native controls did not share the system UI font.");
        var gridModule = new StringBuilder(512);
        nint classModule = nint.Size == 8 ? GetClassLongPtrW(tableHandle, -16) : (nint)GetClassLongW(tableHandle, -16);
        Require(GetModuleFileNameW(classModule, gridModule, gridModule.Capacity) != 0 &&
            System.Diagnostics.FileVersionInfo.GetVersionInfo(gridModule.ToString()).FileMajorPart >= 6,
            "The native grid did not use visual-style-capable Common Controls v6.");
        Require((SendMessageW(tableHandle, 0x1037, 0, 0) & 0x10000) != 0, "Native grid did not enable double buffering.");
        Require(SendMessageW(listHandle, 0x018b, 0, 0) == 3, "Wrong ListBox count.");
        Require(SendMessageW(comboHandle, 0x0146, 0, 0) == 2, "Wrong ComboBox count.");
        Require(SendMessageW(tableHandle, 0x1004, 0, 0) == 2, "Wrong DataGrid row count.");
        var header = SendMessageW(tableHandle, 0x101f, 0, 0);
        Require(header != 0 && SendMessageW(header, 0x1200, 0, 0) == 2, "Wrong DataGrid column count.");
        Require(SendMessageW(listHandle, 0x0188, 0, 0) == 1, "Wrong initial ListBox selection.");
        Require(SendMessageW(comboHandle, 0x0147, 0, 0) == 0, "Wrong initial ComboBox selection.");
        Require(SendMessageW(tableHandle, 0x100c, -1, 2) == 0, "Wrong initial DataGrid selection.");
        Require(GetWindowRect(listHandle, out var first) && GetWindowRect(comboHandle, out var second) &&
            GetWindowRect(tableHandle, out var table) && first.Right < second.Left &&
            table.Top > first.Top && table.Left == first.Left && table.Right >= second.Right, "Grid layout/span failed.");

        nint fileMenu = GetSubMenu(GetMenu(owner), 0);
        Require(fileMenu != 0 && GetMenuItemCount(fileMenu) == 3, "Native menu not populated.");
        Require((GetMenuState(fileMenu, 2, 0x0400) & 0x0003) != 0, "Disabled menu item is enabled.");
        SendMessageW(owner, 0x0111, (nint)GetMenuItemID(fileMenu, 0), 0);
        Require(backend.NextEvent(TimeSpan.FromSeconds(2), default) is { Kind: "Click", ElementId: 2 }, "Menu click not delivered.");

        Select(owner, listHandle, 0x0186, 2);
        Select(owner, listHandle, 0x0186, 0);
        Require(backend.NextEvent(TimeSpan.FromSeconds(2), default) is { Kind: "Change", ElementId: 6, SelectedIndex: 2 }, "First ListBox selection not delivered.");
        backend.Update(window with { Root = root with { Children = [bar, grid with { Children = [list with { SelectedIndex = 2 }, combo, data] }] } });
        Require(SendMessageW(listHandle, 0x0188, 0, 0) == 0, "Acknowledgement erased newer ListBox selection.");
        Require(backend.NextEvent(TimeSpan.FromSeconds(2), default) is { Kind: "Change", ElementId: 6, SelectedIndex: 0 }, "Second ListBox selection not delivered.");
        Select(owner, comboHandle, 0x014e, 1);
        Require(backend.NextEvent(TimeSpan.FromSeconds(2), default) is { Kind: "Change", ElementId: 7, SelectedIndex: 1 }, "ComboBox selection not delivered.");
        SelectGridRow(tableHandle, 1);
        Require(backend.NextEvent(TimeSpan.FromSeconds(2), default) is { Kind: "Change", ElementId: 8, SelectedIndex: 1 }, "DataGrid selection not delivered.");

        backend.Update(window with
        {
            Width = 720,
            Root = root with
            {
                Children = [bar with { Visible = false }, grid with
                {
                    Children = [
                        list with { Items = ["Tiverton", "Taunton"], SelectedIndex = 1 },
                        combo with { SelectedIndex = 0, Enabled = false },
                        data with { Rows = [["Taunton", "TAU"]], SelectedIndex = -1 }
                    ]
                }]
            }
        });
        Require(GetMenu(owner) == 0, "Hidden menu still attached.");
        Require(SendMessageW(listHandle, 0x018b, 0, 0) == 2 &&
            SendMessageW(listHandle, 0x0188, 0, 0) == 1, "ListBox refresh failed.");
        Require(!IsWindowEnabled(comboHandle) && SendMessageW(comboHandle, 0x0147, 0, 0) == 0, "ComboBox refresh failed.");
        Require(SendMessageW(tableHandle, 0x1004, 0, 0) == 1 &&
            SendMessageW(tableHandle, 0x100c, -1, 2) == -1, "DataGrid refresh failed.");
        Require(backend.NextEvent(TimeSpan.FromMilliseconds(100), default) is null, "Programmatic refresh generated a native event.");

        VerifyGridEdits(backend, window, owner, tableHandle, root, bar, grid, list, combo, data);
        var formInput = Control(9, "TextBox", "Committed") with { GridRevision = 201 };
        void ApplyField(UiControlSnapshot field) => backend.Update(window with { Root = root with { Children = [field] } });
        ApplyField(formInput);
        nint fieldHandle = Child(owner, "EDIT");
        Require(SetWindowTextW(fieldHandle, "stale draft"), "Could not type into form input.");
        ApplyField(formInput with { GridRevision = 202 });
        Require(ReadText(fieldHandle) == "Committed", "A previous form generation retained stale native text.");
        Require(backend.NextEvent(TimeSpan.FromSeconds(2), default) is
            { Kind: "Change", ElementId: 9, Text: "stale draft", GridRevision: 201 }, "Form input lost its original revision.");
        Require(SetWindowTextW(fieldHandle, "new draft"), "Could not type into the new form generation.");
        Require(backend.NextEvent(TimeSpan.FromSeconds(2), default) is
            { Kind: "Change", ElementId: 9, Text: "new draft", GridRevision: 202 }, "Form input lost the new revision.");

        Require(RespondToDialog(backend, "Confirm", "Confirm selection?", 6) == "Yes", "Unexpected confirmation response.");
        Require(RespondToDialog(backend, "Message", "Selection saved", 1) == "OK", "Unexpected message response.");
        string fileToOpen = Path.Combine(AppContext.BaseDirectory, "GeoBasic.Tests.dll");
        if (!File.Exists(fileToOpen)) fileToOpen = Environment.ProcessPath!;
        Require(string.Equals(RespondToDialog(backend, "OpenFile", fileToOpen, 1), fileToOpen, StringComparison.OrdinalIgnoreCase),
            "Open file dialog did not return the selected path.");
        string fileToSave = Path.Combine(Path.GetTempPath(), "GeoBasic-" + Guid.NewGuid().ToString("N") + ".txt");
        string chosen = RespondToDialog(backend, "SaveFile", fileToSave, 1);
        Require(string.Equals(chosen, fileToSave, StringComparison.OrdinalIgnoreCase),
            $"Save file dialog returned '{chosen}' instead of '{fileToSave}'.");
        Require(!File.Exists(fileToSave), "File selection should not create a file.");
        CancelDialog(backend, "Confirm");
        CancelDialog(backend, "OpenFile");
        VerifyResponsive(backend, window, owner, root);
        VerifyCanvas(backend, window, owner, root);
        VerifyWebPage(backend, window, owner, root);
        VerifySecretDialogs(backend, owner);
        backend.Close();
        Console.WriteLine("PASS native Win32 menus, layouts, selection controls, editable data grid, canvas, secret dialogs and cancellation");
    }

    private static void VerifyResponsive(IUiBackend backend, UiWindowSnapshot window, nint owner, UiControlSnapshot root)
    {
        // The long label proves that text beside a growing control is measured with the native font.
        var caption = Control(60, "Label", "A label which is much wider than the usual hundred pixels");
        var query = Control(61, "TextBox");
        var go = Control(62, "Button", "Find") with { Width = 90 };
        var search = Control(63, "StackPanel") with { Orientation = "Horizontal", Children = [caption, query, go] };
        var table = Control(64, "DataGrid") with { Columns = ["Station", "Code"], Rows = [["Bath Spa", "BTH"]], Height = 80 };
        var close = Control(65, "Button", "Close");
        var resolved = UiResponsiveLayout.Resolve(root with { Responsive = true, Children = [
            search with { Responsive = true }, table, close] });
        backend.Update(window with { Width = 700, Height = 400, Root = resolved });
        nint entry = Child(owner, "EDIT"), grid = Child(owner, "SysListView32"), label = Child(owner, "STATIC");

        (int Width, int Height) Size(nint control)
        {
            Require(GetWindowRect(control, out var bounds), "A responsive control has no bounds.");
            return (bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
        }

        var before = (Owner: Size(owner), Entry: Size(entry), Grid: Size(grid), Label: Size(label));
        int Column(int index) => (int)SendMessageW(grid, 0x101d, index, 0); // LVM_GETCOLUMNWIDTH
        int columnBefore = Column(0);
        Require(before.Label.Width > 250, $"The label is {before.Label.Width} pixels wide, which truncates its text.");
        // Resize the native window as a user does, without a new snapshot from the program.
        Require(SetWindowPos(owner, 0, 0, 0, before.Owner.Width + 240, before.Owner.Height + 160, 0x0002 | 0x0004 | 0x0010),
            "Could not resize the native window.");
        var after = (Entry: Size(entry), Grid: Size(grid), Label: Size(label));
        Require(Math.Abs(after.Entry.Width - before.Entry.Width - 240) <= 3 && after.Entry.Height == before.Entry.Height &&
            after.Label == before.Label, $"The text box went from {before.Entry} to {after.Entry} in a window 240 pixels wider.");
        Require(Math.Abs(after.Grid.Width - before.Grid.Width - 240) <= 3 && Math.Abs(after.Grid.Height - before.Grid.Height - 160) <= 3,
            $"The table went from {before.Grid} to {after.Grid} in a window 240 by 160 pixels larger.");
        Require(Column(0) > columnBefore + 100, "The table's columns did not use its new width.");
        Require(backend.NextEvent(TimeSpan.FromMilliseconds(50), default) is null, "Resizing generated an input event.");

        var tracking = window with { Width = 700, Height = 400, Root = resolved, TrackResize = true };
        backend.Update(tracking);
        Require(backend.NextEvent(TimeSpan.FromMilliseconds(50), default) is null, "Enabling resize tracking generated an initial event.");
        backend.Update(tracking with { Width = 710 });
        backend.Update(tracking with { Width = 720 });
        Require(backend.NextEvent(TimeSpan.FromSeconds(2), default) is
            { Kind: "Resize", ElementId: null, ClientWidth: 720, ClientHeight: 400 },
            "Programmatic resizing did not report the latest client dimensions.");
        Require(backend.NextEvent(TimeSpan.Zero, default) is null, "A second consecutive resize was not coalesced.");
        var ownerSize = Size(owner);
        Require(SetWindowPos(owner, 0, 0, 0, ownerSize.Width + 80, ownerSize.Height + 40, 0x0002 | 0x0004 | 0x0010),
            "Could not resize the tracked native window.");
        Require(backend.NextEvent(TimeSpan.FromSeconds(2), default) is
            { Kind: "Resize", ElementId: null, ClientWidth: > 720, ClientHeight: > 400 },
            "Native resizing did not report new client dimensions.");

        // A table with more rows than fit keeps its columns clear of the vertical scroll bar.
        table = table with { Rows = [.. Enumerable.Range(1, 60).Select(row => new[] { "Station " + row, "S" + row })] };
        resolved = UiResponsiveLayout.Resolve(root with { Responsive = true, Children = [
            search with { Responsive = true }, table, close] });
        backend.Update(window with { Width = 700, Height = 400, Root = resolved });
        long scrollBars = GetWindowLongPtrW(grid, -16) & 0x00300000; // WS_VSCROLL | WS_HSCROLL
        Require(scrollBars == 0x00200000, $"A long table has scroll bars 0x{scrollBars:X}, rather than only a vertical one.");
    }

    private static string CanvasImage(SKColor color)
    {
        using var bitmap = new SKBitmap(40, 20);
        bitmap.Erase(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return Convert.ToBase64String(data.ToArray());
    }

    private static void VerifyCanvas(IUiBackend backend, UiWindowSnapshot window, nint owner, UiControlSnapshot root)
    {
        var canvas = Control(21, "Canvas") with
        {
            Width = 200, Height = 180, CanvasWidth = 40, CanvasHeight = 20,
            CanvasPng = CanvasImage(SKColors.Red), CanvasRevision = 5
        };
        void Apply(UiControlSnapshot value) => backend.Update(window with { Root = root with { Children = [value] } });
        Apply(canvas);
        nint control = Child(owner, "GeoBasic.Canvas");
        Require(GetClientRect(control, out var bounds) && bounds.Right > 0 && bounds.Bottom > 0, "Canvas has no layout area.");
        int centerX = bounds.Right / 2, centerY = bounds.Bottom / 2;
        Require(CanvasPixel(control, centerX, centerY) == 0x0000ff, "Native canvas did not render its red raster.");
        Require(CanvasPixel(control, centerX, 0) == 0xffffff, "Canvas did not letterbox its image.");
        SendMessageW(control, 0x0202, 0, centerX | (centerY << 16)); // WM_LBUTTONUP
        Require(backend.NextEvent(TimeSpan.FromSeconds(2), default) is { Kind: "Click", ElementId: 21, X: 20, Y: 10, CanvasRevision: 5 },
            "Canvas click lost its logical coordinates or revision.");
        SendMessageW(control, 0x0202, 0, centerX);
        Require(backend.NextEvent(TimeSpan.FromMilliseconds(100), default) is null, "Letterbox click was delivered as a canvas hit.");

        Apply(canvas with { CanvasPng = CanvasImage(SKColors.Blue), CanvasRevision = 6, TrackInput = true });
        Require(control == Child(owner, "GeoBasic.Canvas") && CanvasPixel(control, centerX, centerY) == 0xff0000,
            "Native canvas refresh did not update the raster in place.");
        VerifyCanvasGestures(backend, control, bounds);
        VerifyCanvasHover(backend, owner, control, centerX, centerY);
        Apply(canvas with { CanvasPng = null, CanvasRevision = 0, CanvasWidth = 0, CanvasHeight = 0 });
        Require(CanvasPixel(control, centerX, centerY) == 0xffffff, "Clearing the canvas retained its previous raster.");
    }

    private static void VerifyCanvasGestures(IUiBackend backend, nint canvas, Rect bounds)
    {
        int x = bounds.Right / 2, y = bounds.Bottom / 2;
        int moveX = x + bounds.Right / 8, dropX = x + bounds.Right / 4;
        static nint Coordinates(int x, int y) => unchecked((nint)((uint)(ushort)x | ((uint)(ushort)y << 16)));
        UiBackendEvent? Read() => backend.NextEvent(TimeSpan.FromSeconds(2), default);

        SendMessageW(canvas, 0x0201, 1, Coordinates(x, y)); // WM_LBUTTONDOWN
        SendMessageW(canvas, 0x0200, 1, Coordinates(moveX, y)); // WM_MOUSEMOVE
        SendMessageW(canvas, 0x0200, 1, Coordinates(dropX, y));
        SendMessageW(canvas, 0x0202, 0, Coordinates(dropX, y)); // WM_LBUTTONUP
        Require(Read() is { Kind: "DragStart", X: 20, Y: 10, Button: "Left", CanvasRevision: 6 },
            "Drag start did not retain the original logical coordinates.");
        Require(Read() is { Kind: "DragMove", X: var moved } && moved == dropX * 40 / bounds.Right,
            "The latest logical drag position was not delivered.");
        Require(Read() is { Kind: "Drop", X: var dropped } && dropped == dropX * 40 / bounds.Right,
            "Drop did not retain the final logical coordinates.");
        Require(backend.NextEvent(TimeSpan.Zero, default) is null, "A completed drag must not click.");

        SendMessageW(canvas, 0x0201, 1, Coordinates(x, y));
        SendMessageW(canvas, 0x0200, 1, Coordinates(moveX, y));
        SendMessageW(canvas, 0x0202, 0, Coordinates(moveX, -1));
        Require(Read() is { Kind: "DragStart" } && Read() is { Kind: "DragMove" } &&
            Read() is { Kind: "DragCancel", X: null, Y: null, Button: "Left" },
            "Release outside the raster did not cancel the drag.");

        SendMessageW(canvas, 0x0201, 1, Coordinates(x, y));
        SendMessageW(canvas, 0x0200, 1, Coordinates(moveX, y));
        SendMessageW(canvas, 0x001f, 0, 0); // WM_CANCELMODE
        SendMessageW(canvas, 0x0202, 0, Coordinates(moveX, y));
        Require(Read() is { Kind: "DragStart" } && Read() is { Kind: "DragMove" } &&
            Read() is { Kind: "DragCancel" } && backend.NextEvent(TimeSpan.Zero, default) is null,
            "Native cancellation emitted an extra click or drop.");

        var displayPoint = new ScreenPoint { X = x, Y = y };
        Require(ClientToScreen(canvas, ref displayPoint), "Could not find the canvas screen position.");
        nint wheelPosition = Coordinates(displayPoint.X, displayPoint.Y);
        SendMessageW(canvas, 0x020a, (60 << 16) | 4, wheelPosition); // WM_MOUSEWHEEL, Shift
        Require(Read() is { Kind: "Scroll", X: 20, Y: 10, DeltaX: 0, DeltaY: 0.5, Shift: true, CanvasRevision: 6 },
            "Vertical wheel input lost its fractional delta, position, or modifier.");
        SendMessageW(canvas, 0x020e, -60 << 16, wheelPosition); // WM_MOUSEHWHEEL
        Require(Read() is { Kind: "Scroll", DeltaX: -0.5, DeltaY: 0 },
            "Horizontal wheel input lost its sign or fractional delta.");
    }

    private static void VerifyCanvasHover(IUiBackend backend, nint owner, nint canvas, int x, int y)
    {
        // Send the native messages in a single UI-thread work item so the real pointer
        // can stay wherever it is without interleaving an unrelated WM_MOUSELEAVE.
        var run = backend.GetType().GetMethod("RunOnUiThread",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        run.Invoke(backend, [(Action)Exercise, false, false]);

        void Exercise()
        {
            nint coordinates = x | (y << 16);
            SendMessageW(canvas, 0x0200, 0, coordinates); // WM_MOUSEMOVE
            SendMessageW(canvas, 0x02a1, 0, coordinates); // WM_MOUSEHOVER
            Require(backend.NextEvent(TimeSpan.Zero, default) is { Kind: "PointerMove", X: 20, Y: 10 },
                "Moving onto the canvas did not deliver pointer coordinates.");
            var hover = backend.NextEvent(TimeSpan.Zero, default);
            Require(hover is { Kind: "Hover", ElementId: 21, X: 20, Y: 10, CanvasRevision: 6, HoverId: > 0 },
                "The native canvas hover lost its logical position, revision or token.");

            var request = new UiTooltipRequest(21, hover!.HoverId, "Hovered element");
            backend.ShowTooltip(request);
            Require(HasTooltip(owner), "A current hover did not show a native tooltip.");
            SendMessageW(canvas, 0x02a3, 0, 0); // WM_MOUSELEAVE
            Require(!HasTooltip(owner), "Leaving the canvas did not dismiss its tooltip.");

            backend.ShowTooltip(request);
            Require(!HasTooltip(owner), "A stale hover token opened a tooltip after the pointer left.");
        }
    }

    private static bool HasTooltip(nint owner)
    {
        for (nint window = FindWindowExW(0, 0, "tooltips_class32", null); window != 0;
             window = FindWindowExW(0, window, "tooltips_class32", null))
        {
            if (GetWindow(window, 4) == owner && IsWindowVisible(window)) return true; // GW_OWNER
        }
        return false;
    }

    private static uint CanvasPixel(nint control, int x, int y)
    {
        Require(GetClientRect(control, out var bounds), "Cannot measure native canvas.");
        nint target = GetDC(control), memory = 0, bitmap = 0, previous = 0;
        try
        {
            memory = CreateCompatibleDC(target);
            bitmap = CreateCompatibleBitmap(target, bounds.Right, bounds.Bottom);
            Require(memory != 0 && bitmap != 0, "Cannot create a canvas pixel test surface.");
            previous = SelectObject(memory, bitmap);
            SendMessageW(control, 0x0318, memory, 4); // WM_PRINTCLIENT / PRF_CLIENT
            return GetPixel(memory, x, y);
        }
        finally
        {
            if (previous != 0) SelectObject(memory, previous);
            if (bitmap != 0) DeleteObject(bitmap);
            if (memory != 0) DeleteDC(memory);
            if (target != 0) ReleaseDC(control, target);
        }
    }

    private static void VerifyWebPage(IUiBackend backend, UiWindowSnapshot window, nint owner, UiControlSnapshot root)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        try { WindowsWebView.CheckRuntime(); }
        catch (InvalidOperationException error)
        {
            Console.WriteLine("SKIP native WebView2 fixture: " + error.Message);
            return;
        }

        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        int port = ((IPEndPoint)socket.LocalEndpoint).Port;
        socket.Stop();
        using var server = new HttpListener();
        string baseUrl = $"http://127.0.0.1:{port}/";
        server.Prefixes.Add(baseUrl);
        server.Start();
        var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inlineRendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var listener = Task.Run(async () =>
        {
            try
            {
                while (server.IsListening)
                {
                    var request = await server.GetContextAsync();
                    string path = request.Request.Url?.AbsolutePath ?? "";
                    string body = path == "/webpage"
                        ? "<html><body><script>location.href='/rendered';</script></body></html>"
                        : "<html><body>GeoBasic native browser fixture</body></html>";
                    var bytes = Encoding.UTF8.GetBytes(body);
                    request.Response.ContentType = "text/html; charset=utf-8";
                    request.Response.ContentLength64 = bytes.Length;
                    await request.Response.OutputStream.WriteAsync(bytes);
                    request.Response.Close();
                    if (path == "/rendered") rendered.TrySetResult();
                    if (path == "/inline") inlineRendered.TrySetResult();
                }
            }
            catch (Exception error) when (!server.IsListening && error is HttpListenerException or ObjectDisposedException) { }
        });

        var canvas = Control(21, "Canvas") with { CanvasRevision = 10, CanvasWebUrl = baseUrl + "webpage" };
        void Apply(UiControlSnapshot value) => backend.Update(window with { Root = root with { Children = [value] } });
        try
        {
            Apply(canvas);
            rendered.Task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
            nint control = Child(owner, "GeoBasic.Canvas");
            Require(HasBrowserChild(control), "URL navigation did not create an interactive native browser child.");
            Apply(canvas with
            {
                CanvasRevision = 11,
                CanvasWebUrl = null,
                CanvasWebHtml = $"<html><body><script>location.href='{baseUrl}inline';</script></body></html>"
            });
            inlineRendered.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
            Require(HasBrowserChild(control), "Inline HTML did not retain the native browser.");
            Apply(canvas with { CanvasRevision = 12, CanvasWebUrl = null, CanvasWidth = 40, CanvasHeight = 20, CanvasPng = CanvasImage(SKColors.Green) });
            Require(!HasBrowserChild(control), "Restoring the raster canvas retained its browser child.");
            Require(GetClientRect(control, out var bounds) && CanvasPixel(control, bounds.Right / 2, bounds.Bottom / 2) == 0x008000,
                "Raster content was not restored after the webpage.");
            // Closing while the asynchronous controller is starting must also be safe.
            Apply(canvas with { CanvasRevision = 13 });
            Apply(canvas with { CanvasRevision = 14, CanvasWebUrl = null });
            Require(backend.NextEvent(TimeSpan.FromMilliseconds(250), default) is null, "Obsolete web initialization generated an event.");
            Console.WriteLine("PASS native WebView2 URL, interactive JavaScript, inline HTML, raster restoration and cancellation");
        }
        finally
        {
            server.Stop();
            listener.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        }
    }

    private static bool HasBrowserChild(nint canvas)
    {
        bool found = false;
        EnumChildWindows(canvas, (window, _) =>
        {
            var name = new StringBuilder(128);
            GetClassNameW(window, name, name.Capacity);
            if (name.ToString().StartsWith("Chrome_", StringComparison.Ordinal)) found = true;
            return !found;
        }, 0);
        return found;
    }

    private static void VerifySecretDialogs(IUiBackend backend, nint owner)
    {
        var tokens = "#####/abc".Select(c => c == '#' ? new UiMaskToken("Digit") : new UiMaskToken("Literal", c.ToString())).ToArray();
        string title = "GeoBasic Secret fixture " + Guid.NewGuid().ToString("N");
        var result = Task.Run(() => backend.ShowSecret(new UiSecretDialogRequest(title, "Enter a test response", tokens)));
        nint dialog = FindSecretDialog(title);
        nint field = GetDlgItem(dialog, 100), ok = GetDlgItem(dialog, 1);
        Require(field != 0 && ok != 0 && !IsWindowEnabled(owner), "Secret input is not a native modal dialog.");
        Require(SendMessageW(field, 0x00d2, 0, 0) != 0, "Concealed input is not using native password masking.");
        SetWindowTextW(field, "abc/##/##");
        SendMessageW(dialog, 0x0111, 1, ok); // WM_COMMAND / IDOK
        Require(IsWindowVisible(dialog) && !result.IsCompleted, "A malformed secret response closed the dialog.");
        SetWindowTextW(field, "12345/abc");
        SendMessageW(dialog, 0x0111, 1, ok);
        Require(result.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult() == "12345/abc", "Valid masked secret was not returned.");
        Require(IsWindowEnabled(owner), "Secret dialog left its owner disabled.");

        title = "GeoBasic MFA fixture " + Guid.NewGuid().ToString("N");
        result = Task.Run(() => backend.ShowSecret(new UiSecretDialogRequest(title, "Enter the test code", tokens, true, false)));
        dialog = FindSecretDialog(title);
        for (int index = 0; index < 5; index++)
        {
            field = GetDlgItem(dialog, 100 + index);
            Require(field != 0 && SendMessageW(field, 0x00d2, 0, 0) == 0, "MFA cell was missing or incorrectly concealed.");
            SetWindowTextW(field, (index + 1).ToString());
        }
        Require(GetDlgItem(dialog, 105) == 0, "Literal mask positions unexpectedly accept input.");
        PostMessageW(field, 0x0100, 0x0d, 0); // Enter
        Require(result.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult() == "12345/abc", "MFA cells did not assemble their literal positions.");

        title = "GeoBasic Secret Cancel fixture " + Guid.NewGuid().ToString("N");
        result = Task.Run(() => backend.ShowSecret(new UiSecretDialogRequest(title, "Unrestricted password", [])));
        dialog = FindSecretDialog(title);
        PostMessageW(dialog, 0x0010, 0, 0);
        Require(result.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult() is null, "Secret cancellation did not return Nothing.");

        using var cancellation = new CancellationTokenSource();
        title = "GeoBasic Secret Timeout fixture " + Guid.NewGuid().ToString("N");
        result = Task.Run(() => backend.ShowSecret(new UiSecretDialogRequest(title, "Cancel through the caller", [], Cancellation: cancellation.Token)));
        _ = FindSecretDialog(title);
        cancellation.Cancel();
        try
        {
            result.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            throw new InvalidOperationException("Secret token cancellation was ignored.");
        }
        catch (OperationCanceledException) { }
        Require(FindWindowW("GeoBasic.SecretDialog", title) == 0 && IsWindowEnabled(owner), "Cancelled secret dialog remained open.");
        Require(backend.NextEvent(TimeSpan.FromMilliseconds(100), default) is null, "Secret input generated an ordinary UI event.");
    }

    private static nint FindSecretDialog(string title)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        nint dialog;
        do
        {
            dialog = FindWindowW("GeoBasic.SecretDialog", title);
            if (dialog != 0 && IsWindowVisible(dialog)) return dialog;
            Thread.Sleep(20);
        } while (DateTime.UtcNow < deadline);
        throw new InvalidOperationException("Native secret dialog not found.");
    }

    private static void VerifyGridEdits(IUiBackend backend, UiWindowSnapshot window, nint owner, nint tableHandle,
        UiControlSnapshot root, UiControlSnapshot bar, UiControlSnapshot grid, UiControlSnapshot list,
        UiControlSnapshot combo, UiControlSnapshot data)
    {
        data = data with
        {
            Columns = ["Id", "Station", "Platforms"],
            Rows = [["1", "Bath", "3"], ["2", "Bristol", "10"]],
            SelectedIndex = 0,
            EditableColumns = [1, 2],
            GridRevision = 123
        };
        void ApplyGrid(UiControlSnapshot model) => backend.Update(window with
        {
            Root = root with { Children = [bar, grid with { Children = [list, combo, model] }] }
        });
        ApplyGrid(data);
        DoubleClickGrid(owner, tableHandle, 0, 0);
        Require(FindWindowW("GeoBasic.CellEditor", "Edit data grid cell") == 0, "A read-only grid cell could be edited.");
        DoubleClickGrid(owner, tableHandle, 0, 1);
        nint editor = FindEditor();
        nint entry = Child(editor, "EDIT");
        Require(ReadText(entry) == "Bath", "Mouse editor did not load the selected cell.");
        Require(SetWindowTextW(entry, "Bath Spa"), "Could not enter updated station.");
        SendMessageW(GetDlgItem(editor, 1), 0x00f5, 0, 0); // BM_CLICK
        Require(backend.NextEvent(TimeSpan.FromSeconds(2), default) is
            { Kind: "CellEdit", ElementId: 8, RowIndex: 0, ColumnIndex: 1, GridRevision: 123, Text: "Bath Spa" },
            "Mouse edit did not report the proposed value and snapshot revision.");
        Require(ReadCell(tableHandle, 0, 1) == "Bath", "Uncommitted edit changed the displayed grid.");

        // The keyboard editor allows selection of any editable column.
        PostMessageW(tableHandle, 0x0100, 0x71, 0); // F2
        editor = FindEditor();
        nint choice = Child(editor, "COMBOBOX");
        Require(SendMessageW(choice, 0x0146, 0, 0) == 2, "Editor did not limit available columns.");
        SendMessageW(choice, 0x014e, 1, 0);
        SendMessageW(editor, 0x0111, (1 << 16) | 110, choice);
        entry = Child(editor, "EDIT");
        Require(ReadText(entry) == "3", "Keyboard editor did not load the chosen column.");
        SetWindowTextW(entry, "4");
        // Model refresh can proceed while editing; the submitted event must
        // still identify the original snapshot so the caller can reject it.
        ApplyGrid(data with { Rows = [["2", "Bristol", "10"]], GridRevision = 124 });
        Require(ReadText(entry) == "4", "Model refresh discarded the editor's draft.");
        PostMessageW(entry, 0x0100, 0x0d, 0); // Return
        Require(backend.NextEvent(TimeSpan.FromSeconds(2), default) is
            { Kind: "CellEdit", ElementId: 8, RowIndex: 0, ColumnIndex: 2, GridRevision: 123, Text: "4" },
            "Keyboard edit lost the original grid revision.");
        PostMessageW(tableHandle, 0x0100, 0x71, 0);
        editor = FindEditor();
        entry = Child(editor, "EDIT");
        SetWindowTextW(entry, "discarded");
        PostMessageW(entry, 0x0100, 0x1b, 0); // Escape
        Require(backend.NextEvent(TimeSpan.FromMilliseconds(200), default) is null, "Cancelled edit emitted an event.");
        Require(FindWindowW("GeoBasic.CellEditor", "Edit data grid cell") == 0, "Cancelled editor did not close.");
        Require(ReadCell(tableHandle, 0, 1) == "Bristol", "Cancelled edit changed the committed cell.");
        PostMessageW(tableHandle, 0x0100, 0x2d, 0); // Insert
        Require(backend.NextEvent(TimeSpan.FromSeconds(2), default) is
            { Kind: "RowInsert", ElementId: 8, GridRevision: 124 }, "Insert key did not propose a new record.");
        PostMessageW(tableHandle, 0x0100, 0x2e, 0); // Delete
        Require(backend.NextEvent(TimeSpan.FromSeconds(2), default) is
            { Kind: "RowDelete", ElementId: 8, RowIndex: 0, GridRevision: 124 }, "Delete key did not propose the selected record.");
        Require(ReadCell(tableHandle, 0, 1) == "Bristol", "Unconfirmed deletion changed the native grid.");
    }

    private static nint FindEditor()
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        nint editor;
        while ((editor = FindWindowW("GeoBasic.CellEditor", "Edit data grid cell")) == 0 ||
            !IsWindowVisible(editor))
        {
            if (DateTime.UtcNow >= deadline) throw new InvalidOperationException("Native cell editor not found.");
            Thread.Sleep(20);
        }
        return editor;
    }

    private static string ReadText(nint control)
    {
        var text = new System.Text.StringBuilder(256);
        GetWindowTextW(control, text, text.Capacity);
        return text.ToString();
    }

    private static string ReadCell(nint control, int row, int column)
    {
        var text = Marshal.AllocHGlobal(256 * sizeof(char));
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<ListViewItem>());
        try
        {
            Marshal.StructureToPtr(new ListViewItem { SubItem = column, Text = text, TextLength = 256 }, pointer, false);
            SendMessageW(control, 0x1073, row, pointer); // LVM_GETITEMTEXTW
            return Marshal.PtrToStringUni(text) ?? "";
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
            Marshal.FreeHGlobal(text);
        }
    }

    private static void DoubleClickGrid(nint owner, nint grid, int row, int column)
    {
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<ListViewNotification>());
        try
        {
            Marshal.StructureToPtr(new ListViewNotification
            {
                Header = new NotificationHeader { Window = grid, Code = -3 }, Item = row, SubItem = column
            }, pointer, false);
            SendMessageW(owner, 0x004e, 0, pointer); // WM_NOTIFY / NM_DBLCLK
        }
        finally { Marshal.FreeHGlobal(pointer); }
    }

    private static void CancelDialog(IUiBackend backend, string kind)
    {
        using var cancellation = new CancellationTokenSource();
        string title = "GeoBasic Cancel fixture " + Guid.NewGuid().ToString("N");
        var response = Task.Run(() => backend.ShowDialog(new UiDialogRequest(kind, title, "", cancellation.Token)));
        var deadline = DateTime.UtcNow.AddSeconds(5);
        nint dialog = 0;
        while (dialog == 0 && DateTime.UtcNow < deadline)
        {
            dialog = FindWindowW("#32770", title);
            if (dialog == 0) Thread.Sleep(20);
        }
        cancellation.Cancel();
        Require(dialog != 0, $"Cancellable {kind} dialog not shown.");
        try
        {
            response.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            throw new InvalidOperationException($"Cancellation did not interrupt {kind} dialog.");
        }
        catch (OperationCanceledException) { }
        Require(FindWindowW("#32770", title) == 0, $"Cancelled {kind} dialog still open.");
    }

    private static string RespondToDialog(IUiBackend backend, string kind, string message, int button)
    {
        string title = "GeoBasic Dialog fixture " + Guid.NewGuid().ToString("N");
        var response = Task.Run(() => backend.ShowDialog(new UiDialogRequest(kind, title, message)));
        nint dialog = 0, target = 0;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (target == 0 && DateTime.UtcNow < deadline)
        {
            if (response.IsCompleted) return response.GetAwaiter().GetResult();
            dialog = FindWindowW("#32770", title);
            if (dialog != 0 && IsWindowVisible(dialog))
            {
                target = GetDlgItem(dialog, button);
                // Some Windows versions assign the sole OK button IDCANCEL.
                if (target == 0 && kind == "Message") target = GetDlgItem(dialog, 2);
                if (target != 0 && (!IsWindowEnabled(target) || !IsWindowVisible(target))) target = 0;
            }
            if (target == 0) Thread.Sleep(20);
        }
        if (target == 0)
        {
            if (dialog != 0) PostMessageW(dialog, 0x0010, 0, 0);
            throw new InvalidOperationException($"Native {kind} dialog button not found.");
        }
        PostMessageW(target, 0x00f5, 0, 0); // BM_CLICK
        try { return response.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(); }
        catch (TimeoutException)
        {
            PostMessageW(dialog, 0x0010, 0, 0);
            throw;
        }
    }

    private static UiControlSnapshot Control(long id, string kind, string text = "") =>
        new(id, kind, "", text, true, true, false, "Vertical", 0, 0, []);

    private static void Select(nint owner, nint control, uint message, int index)
    {
        SendMessageW(control, message, index, 0);
        SendMessageW(owner, 0x0111, 1 << 16, control);
    }

    private static void SelectGridRow(nint control, int index)
    {
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<ListViewItem>());
        try
        {
            Marshal.StructureToPtr(new ListViewItem { StateMask = 3, State = 3 }, pointer, false);
            SendMessageW(control, 0x102b, index, pointer);
        }
        finally { Marshal.FreeHGlobal(pointer); }
    }

    private static nint Child(nint owner, string type)
    {
        var child = FindWindowExW(owner, 0, type, null);
        Require(child != 0, $"Missing native {type} control.");
        return child;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct ScreenPoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct ListViewItem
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
    [StructLayout(LayoutKind.Sequential)] private struct NotificationHeader
    {
        public nint Window;
        public nuint Id;
        public int Code;
    }
    [StructLayout(LayoutKind.Sequential)] private struct ListViewNotification
    {
        public NotificationHeader Header;
        public int Item, SubItem;
        public uint NewState, OldState, Changed;
        public int X, Y;
        public nint Parameter;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowW(string className, string title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowExW(nint parent, nint after, string type, string? name);
    private delegate bool EnumWindowCallback(nint window, nint parameter);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, EnumWindowCallback callback, nint parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint window, StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern nint GetMenu(nint window);
    [DllImport("user32.dll")] private static extern nint GetSubMenu(nint menu, int position);
    [DllImport("user32.dll")] private static extern int GetMenuItemCount(nint menu);
    [DllImport("user32.dll")] private static extern uint GetMenuItemID(nint menu, int position);
    [DllImport("user32.dll")] private static extern uint GetMenuState(nint menu, uint item, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect bounds);
    [DllImport("user32.dll")] private static extern nint GetWindowLongPtrW(nint window, int index);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out Rect bounds);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window, ref ScreenPoint point);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint item);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint dc, int x, int y);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern nint GetClassLongPtrW(nint window, int index);
    [DllImport("user32.dll")] private static extern uint GetClassLongW(nint window, int index);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern uint GetModuleFileNameW(nint module, StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern nint GetDlgItem(nint dialog, int id);
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowTextW(nint window, string text);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint window, System.Text.StringBuilder text, int capacity);
}
