using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GeoBasic.Core;

internal sealed class TerminalUiBackend : IUiBackend
{
    private static readonly TimeSpan InputPoll = TimeSpan.FromMilliseconds(20);
    private readonly object gate = new();
    private readonly TerminalUiConsole terminal = new();
    private UiWindowSnapshot? window;
    private TerminalUiLayout.View? view;
    private long? focused;
    private int textCursor, canvasX, canvasY, scroll;
    private char pendingTextSurrogate;
    private int columns, rows;
    private (int Columns, int Rows) observedSize;
    private string? rendered;

    public void Open(UiWindowSnapshot window)
    {
        lock (gate)
        {
            terminal.Open();
            this.window = window;
            Render();
            observedSize = (columns, rows);
        }
    }

    public void Update(UiWindowSnapshot window)
    {
        lock (gate)
        {
            if (this.window is null) return;
            this.window = window;
            Render();
        }
    }

    public UiBackendEvent? NextEvent(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (window is null) return null;
                if (terminal.Size != (columns, rows)) Render();
                var nextSize = (columns, rows);
                if (nextSize != observedSize && columns > 0 && rows > 0)
                {
                    observedSize = nextSize;
                    if (window.TrackResize)
                        return new UiBackendEvent("Resize") { ClientWidth = columns, ClientHeight = rows };
                }
                if (Console.KeyAvailable)
                {
                    var result = HandleKey(Console.ReadKey(intercept: true));
                    if (result is not null) return result;
                }
            }
            var remaining = timeout - watch.Elapsed;
            if (remaining <= TimeSpan.Zero) return null;
            cancellationToken.WaitHandle.WaitOne(remaining < InputPoll ? remaining : InputPoll);
        }
    }

    public string ShowDialog(UiDialogRequest request)
    {
        lock (gate)
        {
            if (window is null) throw new InvalidOperationException("The terminal window is closed.");
            try
            {
                if (request.Kind is "OpenFile" or "SaveFile") return FileDialog(request);
                bool confirm = request.Kind == "Confirm";
                var hint = confirm ? "Y Yes   N No   Esc Cancel" : "Enter OK";
                while (true)
                {
                    Draw(DialogFrame(request.Title, request.Message, hint));
                    var key = ReadDialogKey(request.Cancellation);
                    if (key is null) continue;
                    if (!confirm && key.Value.Key is ConsoleKey.Enter or ConsoleKey.Escape) return "OK";
                    if (confirm)
                    {
                        if (key.Value.Key == ConsoleKey.Y) return "Yes";
                        if (key.Value.Key == ConsoleKey.N) return "No";
                        if (key.Value.Key == ConsoleKey.Escape) return "Cancel";
                    }
                }
            }
            finally
            {
                rendered = null;
                Render();
            }
        }
    }

    public string? ShowSecret(UiSecretDialogRequest request) =>
        throw new NotSupportedException("The Terminal UI backend does not support secret dialogs.");

    public void Close()
    {
        lock (gate)
        {
            window = null;
            view = null;
            rendered = null;
            terminal.Close();
        }
    }

    public void Dispose() => Close();

    private UiBackendEvent? HandleKey(ConsoleKeyInfo key)
    {
        if (key.Key == ConsoleKey.Escape) return new UiBackendEvent("Close");
        if (view is null) return null;
        var stops = view.Stops;
        int index = stops.FindIndex(stop => stop.Control.Id == focused);
        if (key.Key == ConsoleKey.Tab && stops.Count > 0)
        {
            int direction = (key.Modifiers & ConsoleModifiers.Shift) != 0 ? -1 : 1;
            Focus(stops[(index + direction + stops.Count) % stops.Count]);
            Render();
            return null;
        }
        if (key.Key is ConsoleKey.PageDown or ConsoleKey.PageUp)
        {
            int step = Math.Max(1, rows - 5);
            scroll = Math.Clamp(scroll + (key.Key == ConsoleKey.PageDown ? step : -step), 0, Math.Max(0, view.Lines.Count - 1));
            Render(followFocus: false);
            return null;
        }
        if (index < 0) return null;
        var target = stops[index];
        var control = target.Control;
        bool enter = key.Key == ConsoleKey.Enter;
        bool activate = enter || key.Key == ConsoleKey.Spacebar;
        switch (control.Kind)
        {
            case "Button" or "MenuItem" when activate:
                return new UiBackendEvent("Click", control.Id, control.Text);
            case "CheckBox" when activate:
                return new UiBackendEvent("Change", control.Id, Checked: !control.Checked, GridRevision: control.GridRevision);
            case "TextBox":
                var text = control.Text;
                textCursor = TerminalUiLayout.AlignCursor(text, textCursor);
                if (Edit(key, ref text, ref textCursor, ref pendingTextSurrogate))
                    return new UiBackendEvent("Change", control.Id, text, GridRevision: control.GridRevision);
                Render();
                return null;
            case "ListBox" or "ComboBox" or "DataGrid":
                int size = control.Kind == "DataGrid" ? control.Rows?.Count ?? 0 : control.Items?.Count ?? 0;
                int next = key.Key switch
                {
                    ConsoleKey.UpArrow or ConsoleKey.LeftArrow => Math.Max(0, control.SelectedIndex - 1),
                    ConsoleKey.DownArrow or ConsoleKey.RightArrow => Math.Min(size - 1, control.SelectedIndex + 1),
                    ConsoleKey.Home => 0,
                    ConsoleKey.End => size - 1,
                    _ => control.SelectedIndex
                };
                if (next >= 0 && next < size && next != control.SelectedIndex)
                    return new UiBackendEvent("Change", control.Id, SelectedIndex: next, SelectionRevision: control.SelectionRevision);
                return null;
            case "Canvas":
                return HandleCanvasKey(key, target);
            default:
                return null;
        }
    }

    private UiBackendEvent? HandleCanvasKey(ConsoleKeyInfo key, TerminalUiLayout.Stop target)
    {
        if (target.Width <= 0 || target.Height <= 0) return null;
        var control = target.Control;
        canvasX = Math.Clamp(canvasX, 0, target.Width - 1);
        canvasY = Math.Clamp(canvasY, 0, target.Height - 1);
        UiBackendEvent Input(string kind) => new(kind, control.Id,
            Shift: key.Modifiers.HasFlag(ConsoleModifiers.Shift),
            Control: key.Modifiers.HasFlag(ConsoleModifiers.Control),
            Alt: key.Modifiers.HasFlag(ConsoleModifiers.Alt));
        UiBackendEvent Position(string kind) => Input(kind) with
        {
            X = (int)((2L * canvasX + 1) * control.CanvasWidth / (2 * target.Width)),
            Y = (int)((2L * canvasY + 1) * control.CanvasHeight / (2 * target.Height)),
            CanvasRevision = control.CanvasRevision
        };
        if (key.Key == ConsoleKey.Enter) return Position("Click") with { Button = "Left" };

        var delta = key.Key switch
        {
            ConsoleKey.UpArrow => (0, -1),
            ConsoleKey.DownArrow => (0, 1),
            ConsoleKey.LeftArrow => (-1, 0),
            ConsoleKey.RightArrow => (1, 0),
            _ => (0, 0)
        };
        if (delta != (0, 0))
        {
            var next = (Math.Clamp(canvasX + delta.Item1, 0, target.Width - 1),
                Math.Clamp(canvasY + delta.Item2, 0, target.Height - 1));
            if (next == (canvasX, canvasY)) return null;
            (canvasX, canvasY) = next;
            Render();
            return control.TrackInput ? Position("PointerMove") : null;
        }
        if (!control.TrackInput) return null;

        string? text = char.IsControl(key.KeyChar) || char.IsSurrogate(key.KeyChar) ? null : key.KeyChar.ToString();
        string name = key.Key switch
        {
            ConsoleKey.Spacebar => "Space",
            ConsoleKey.NoName => text ?? "Unknown",
            _ => key.Key.ToString()
        };
        if (text is not null && name.StartsWith("Oem", StringComparison.Ordinal)) name = text;
        return Input("KeyDown") with { Key = name, Text = text };
    }

    private void Focus(TerminalUiLayout.Stop stop)
    {
        focused = stop.Control.Id;
        textCursor = stop.Control.Text.Length;
        pendingTextSurrogate = '\0';
        canvasX = canvasY = 0;
    }

    private void Render(bool followFocus = true)
    {
        if (window is null) return;
        (columns, rows) = terminal.Size;
        // A responsive window uses the whole terminal instead of its requested width.
        int preferredWidth = window.Root.ResponsiveLayout ? int.MaxValue : Math.Max(24, window.Width / 8);
        int width = Math.Min(preferredWidth, Math.Max(1, columns - 1));
        int available = Math.Max(1, rows - 5);
        var layout = TerminalUiLayout.Build(window.Root, Math.Max(1, width - 4), focused, textCursor, canvasX, canvasY, available);
        var stop = layout.Stops.Find(item => item.Control.Id == focused);
        if (stop is null && layout.Stops.Count > 0)
        {
            Focus(layout.Stops[0]);
            stop = layout.Stops[0];
            layout = TerminalUiLayout.Build(window.Root, Math.Max(1, width - 4), focused, textCursor, canvasX, canvasY, available);
        }
        view = layout;
        if (followFocus && stop is not null)
        {
            int activeLine = stop.Line + (stop.Control.Kind == "Canvas" ? Math.Clamp(canvasY, 0, stop.Height - 1) : 0);
            if (activeLine < scroll) scroll = activeLine;
            if (activeLine >= scroll + available) scroll = activeLine - available + 1;
        }
        scroll = Math.Clamp(scroll, 0, Math.Max(0, layout.Lines.Count - available));
        var footer = "Tab/Shift+Tab Focus   Enter Use   Esc Close";
        if (layout.Lines.Count > available) footer += "   PgUp/PgDn Scroll";
        Draw(Frame(window.Title, layout.Lines.Skip(scroll).Take(available), footer, width, rows));
    }

    private void Draw(string frame)
    {
        if (frame == rendered) return;
        terminal.Draw(frame);
        rendered = frame;
    }

    private string FileDialog(UiDialogRequest request)
    {
        string path = request.Message;
        int cursor = path.Length;
        char pendingSurrogate = '\0';
        string problem = "";
        bool replace = false;
        RectifyPath();
        while (true)
        {
            const string properHint = "Type a path   Enter Select   Esc Cancel";
            Draw(DialogFrame(request.Title, TerminalUiLayout.EditPreview(path, cursor, Math.Max(1, terminal.Size.Columns - 6)),
                replace ? "File exists. Replace it? Y Yes   N No   Esc Cancel" : properHint, problem));
            var key = ReadDialogKey(request.Cancellation);
            if (key is null) continue;
            if (key.Value.Key == ConsoleKey.Escape) return "";
            if (replace)
            {
                if (key.Value.Key == ConsoleKey.Y) return path;
                if (key.Value.Key == ConsoleKey.N) replace = false;
                continue;
            }
            if (key.Value.Key != ConsoleKey.Enter)
            {
                Edit(key.Value, ref path, ref cursor, ref pendingSurrogate);
                problem = "";
                continue;
            }
            if (string.IsNullOrWhiteSpace(path)) continue;
            try
            {
                string absolute = Path.GetFullPath(path);
                if (request.Kind == "OpenFile")
                {
                    if (File.Exists(absolute)) return absolute;
                    problem = "File does not exist.";
                }
                else if (Directory.Exists(absolute) || !Directory.Exists(Path.GetDirectoryName(absolute)))
                {
                    problem = "Enter a file in an existing directory.";
                }
                else if (File.Exists(absolute))
                {
                    path = absolute;
                    cursor = path.Length;
                    replace = true;
                }
                else return absolute;
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                problem = "Enter a valid file path.";
            }
        }

        void RectifyPath()
        {
            if (!Directory.Exists(path) || Path.EndsInDirectorySeparator(path)) return;
            path += Path.DirectorySeparatorChar;
            cursor = path.Length;
        }
    }

    private ConsoleKeyInfo? ReadDialogKey(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (Console.KeyAvailable) return Console.ReadKey(intercept: true);
        cancellation.WaitHandle.WaitOne(InputPoll);
        return null;
    }

    private string DialogFrame(string title, string message, string footer, string problem = "")
    {
        var size = terminal.Size;
        int width = Math.Clamp(size.Columns - 1, 1, 100);
        int wrapWidth = Math.Max(1, width - 4);
        var lines = TerminalUiLayout.Wrap(message, wrapWidth);
        if (problem.Length > 0) lines.AddRange(TerminalUiLayout.Wrap(problem, wrapWidth));
        return Frame(title, lines.Take(Math.Max(1, size.Rows - 5)), footer, width, size.Rows);
    }

    private static string Frame(string title, IEnumerable<string> lines, string footer, int width, int height)
    {
        if (width < 8 || height < 6) return TerminalUiLayout.Fit("Esc Close", width);
        int contentWidth = width - 4;
        string border = "+" + new string('-', width - 2) + "+";
        string Row(string value) => "| " + TerminalUiLayout.Fit(value, contentWidth) + " |";
        return string.Join("\r\n", new[] { border, Row(title), border }
            .Concat(lines.DefaultIfEmpty("").Select(Row)).Append(border).Append(TerminalUiLayout.Fit(footer, width)));
    }

    private static bool Edit(ConsoleKeyInfo key, ref string value, ref int cursor, ref char pendingSurrogate)
    {
        char previousSurrogate = pendingSurrogate;
        pendingSurrogate = '\0';
        switch (key.Key)
        {
            case ConsoleKey.Home: cursor = 0; return false;
            case ConsoleKey.End: cursor = value.Length; return false;
            case ConsoleKey.LeftArrow: cursor = Previous(value, cursor); return false;
            case ConsoleKey.RightArrow: cursor = Next(value, cursor); return false;
            case ConsoleKey.Backspace when cursor > 0:
                int start = Previous(value, cursor);
                value = value.Remove(start, cursor - start);
                cursor = start;
                return true;
            case ConsoleKey.Delete when cursor < value.Length:
                value = value.Remove(cursor, Next(value, cursor) - cursor);
                return true;
            case ConsoleKey.U when (key.Modifiers & ConsoleModifiers.Control) != 0 && value.Length > 0:
                value = "";
                cursor = 0;
                return true;
            default:
                if (char.IsControl(key.KeyChar)) return false;
                if (char.IsHighSurrogate(key.KeyChar))
                {
                    pendingSurrogate = key.KeyChar;
                    return false;
                }
                string insert;
                if (char.IsLowSurrogate(key.KeyChar))
                {
                    if (!char.IsHighSurrogate(previousSurrogate)) return false;
                    insert = new string([previousSurrogate, key.KeyChar]);
                }
                else insert = key.KeyChar.ToString();
                value = value.Insert(cursor, insert);
                cursor += insert.Length;
                return true;
        }
    }

    private static int Previous(string text, int cursor) => cursor == 0 ? 0 :
        cursor > 1 && char.IsSurrogatePair(text, cursor - 2) ? cursor - 2 : cursor - 1;

    private static int Next(string text, int cursor) => cursor == text.Length ? cursor :
        cursor + (char.IsSurrogatePair(text, cursor) ? 2 : 1);
}

internal sealed class TerminalUiConsole
{
    private const uint VirtualTerminalProcessing = 0x0004;
    private static int taken;
    private bool active;
    private IntPtr outputHandle;
    private uint previousOutputMode;

    internal (int Columns, int Rows) Size => (Console.WindowWidth, Console.WindowHeight);

    internal void Open()
    {
        if (active) throw new InvalidOperationException("The terminal window is already open.");
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
            throw new InvalidOperationException("The Terminal UI backend requires an interactive terminal and cannot use redirected input or output.");
        if (Interlocked.CompareExchange(ref taken, 1, 0) != 0)
            throw new InvalidOperationException("Only one GeoBasic Terminal window can use the console at a time.");

        active = true;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var handle = GetStdHandle(-11);
                if (!GetConsoleMode(handle, out previousOutputMode) ||
                    !SetConsoleMode(handle, previousOutputMode | VirtualTerminalProcessing))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "The console does not support terminal control sequences.");
                outputHandle = handle;
            }
            Console.Write("\u001b[?1049h\u001b[?25l");
        }
        catch
        {
            Close();
            throw;
        }
    }

    internal void Draw(string frame) => Console.Write("\u001b[H\u001b[2J" + frame);

    internal void Close()
    {
        if (!active) return;
        try
        {
            if (!OperatingSystem.IsWindows() || outputHandle != IntPtr.Zero)
                Console.Write("\u001b[?25h\u001b[?1049l");
        }
        finally
        {
            if (outputHandle != IntPtr.Zero)
            {
                SetConsoleMode(outputHandle, previousOutputMode);
                outputHandle = IntPtr.Zero;
            }
            active = false;
            Volatile.Write(ref taken, 0);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetConsoleMode(IntPtr handle, out uint mode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleMode(IntPtr handle, uint mode);
}
