using System.Runtime.InteropServices;
using GeoBasic.Core;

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

        Require(RespondToDialog(backend, "Confirm", "Confirm selection?", 6) == "Yes", "Unexpected confirmation response.");
        Require(RespondToDialog(backend, "Message", "Selection saved", 1) == "OK", "Unexpected message response.");
        string fileToOpen = typeof(Win32UiBackendTests).Assembly.Location;
        Require(string.Equals(RespondToDialog(backend, "OpenFile", fileToOpen, 1), fileToOpen, StringComparison.OrdinalIgnoreCase),
            "Open file dialog did not return the selected path.");
        string fileToSave = Path.Combine(Path.GetTempPath(), "GeoBasic-" + Guid.NewGuid().ToString("N") + ".txt");
        string chosen = RespondToDialog(backend, "SaveFile", fileToSave, 1);
        Require(string.Equals(chosen, fileToSave, StringComparison.OrdinalIgnoreCase),
            $"Save file dialog returned '{chosen}' instead of '{fileToSave}'.");
        Require(!File.Exists(fileToSave), "File selection should not create a file.");
        CancelDialog(backend, "Confirm");
        CancelDialog(backend, "OpenFile");
        backend.Close();
        Console.WriteLine("PASS native Win32 menus, layouts, selection controls, refresh, dialogs and cancellation");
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

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowW(string className, string title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowExW(nint parent, nint after, string type, string? name);
    [DllImport("user32.dll")] private static extern nint GetMenu(nint window);
    [DllImport("user32.dll")] private static extern nint GetSubMenu(nint menu, int position);
    [DllImport("user32.dll")] private static extern int GetMenuItemCount(nint menu);
    [DllImport("user32.dll")] private static extern uint GetMenuItemID(nint menu, int position);
    [DllImport("user32.dll")] private static extern uint GetMenuState(nint menu, uint item, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect bounds);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint GetDlgItem(nint dialog, int id);
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
}
