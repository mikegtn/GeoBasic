using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using GeoBasic.Core;

internal static class TkUiBackendTests
{
    public static void ProtocolFixture()
    {
        foreach (string toolkit in new[] { "Tk", "GTK", "Qt" })
            ProtocolFixture(toolkit);
    }

    private static void ProtocolFixture(string toolkit)
    {
        var button = new UiControlSnapshot(2, "Button", "submit", "Go", true, true, false, "Vertical", 0, 0, []);
        var canvas = new UiControlSnapshot(6, "Canvas", "picture", "", true, true, false, "Vertical", 40, 20, [],
            CanvasPng: "fixture-base64", CanvasRevision: 8, CanvasWidth: 4, CanvasHeight: 2, TrackInput: true);
        var root = new UiControlSnapshot(1, "StackPanel", "", "", true, true, false, "Vertical", 0, 0, [button, canvas]);
        UiMaskToken[] tokens = [new("Digit"), new("Literal", "/"), new("Letter")];
        var window = new UiWindowSnapshot("Python UI protocol smoke", 250, 200, root) { TrackResize = true };
        using (var adapter = Create(toolkit, "normal"))
        {
            adapter.Open(window);
            adapter.Update(window with { Root = root with { Children = [button with { Text = "changed 🛤" }, canvas] } });
            Require(adapter.NextEvent(TimeSpan.FromSeconds(2), default) is
                { Kind: "Resize", ElementId: null, ClientWidth: 410, ClientHeight: 300 },
                $"The {toolkit} adapter must keep the latest consecutive window resize.");
            var click = adapter.NextEvent(TimeSpan.FromSeconds(2), default);
            Require(click is { Kind: "Click", ElementId: 2 }, $"Missing {toolkit} click event.");
            Require(adapter.NextEvent(TimeSpan.FromSeconds(2), default) is
                { Kind: "Resize", ElementId: null, ClientWidth: 420, ClientHeight: 300 },
                $"The {toolkit} adapter must preserve a resize following an input event.");
            var change = adapter.NextEvent(TimeSpan.FromSeconds(2), default);
            Require(change is { Kind: "Change", ElementId: 3, Text: "Café" }, $"Missing {toolkit} text change event.");
            var check = adapter.NextEvent(TimeSpan.FromSeconds(2), default);
            Require(check is { Kind: "Change", ElementId: 4, Checked: true }, $"Missing {toolkit} checkbox change event.");
            var selection = adapter.NextEvent(TimeSpan.FromSeconds(2), default);
            Require(selection is { Kind: "Change", ElementId: 5, SelectedIndex: 1, SelectionRevision: 2 }, $"Missing {toolkit} selection event.");
            var canvasClick = adapter.NextEvent(TimeSpan.FromSeconds(2), default);
            Require(canvasClick is { Kind: "Click", ElementId: 6, X: 3, Y: 1, CanvasRevision: 8 },
                $"Missing {toolkit} Canvas coordinates.");
            Require(adapter.NextEvent(TimeSpan.FromSeconds(2), default) is
                { Kind: "PointerMove", ElementId: 6, X: 1, Y: 1, CanvasRevision: 8 },
                $"The {toolkit} adapter must coalesce consecutive motion.");
            Require(adapter.NextEvent(TimeSpan.FromSeconds(2), default) is
                { Kind: "RightClick", ElementId: 6, Button: "Right", Control: true },
                $"Missing {toolkit} Canvas right click.");
            Require(adapter.NextEvent(TimeSpan.FromSeconds(2), default) is
                { Kind: "PointerMove", ElementId: 6, X: 2, Y: 1 },
                $"The {toolkit} adapter must preserve motion following a click.");
            Require(adapter.NextEvent(TimeSpan.FromSeconds(2), default) is
                { Kind: "KeyDown", ElementId: 6, Key: "A", Text: "a", Shift: true },
                $"Missing {toolkit} Canvas keypress.");
            Require(adapter.NextEvent(TimeSpan.FromSeconds(2), default) is
                { Kind: "DragStart", ElementId: 6, X: 0, Button: "Left" },
                $"Missing {toolkit} Canvas drag start.");
            Require(adapter.NextEvent(TimeSpan.FromSeconds(2), default) is
                { Kind: "DragMove", ElementId: 6, X: 2, Button: "Left" },
                $"The {toolkit} adapter must coalesce consecutive drag movement.");
            Require(adapter.NextEvent(TimeSpan.FromSeconds(2), default) is
                { Kind: "Drop", ElementId: 6, X: 3, Button: "Left" },
                $"Missing {toolkit} Canvas drop.");
            Require(adapter.NextEvent(TimeSpan.FromSeconds(2), default) is
                { Kind: "Scroll", ElementId: 6, X: 3, DeltaX: -0.25, DeltaY: 0.5 },
                $"Missing {toolkit} fractional Canvas scroll.");
            Require(adapter.NextEvent(TimeSpan.FromSeconds(2), default) is
                { Kind: "Hover", ElementId: 6, X: 3, Y: 1, CanvasRevision: 8, HoverId: 17 },
                $"Missing {toolkit} Canvas hover token.");
            adapter.ShowTooltip(new UiTooltipRequest(6, 17, "Drag this control"));
            Require(adapter.ShowDialog(new UiDialogRequest("Confirm", "Dialog title", "Question")) == "Yes",
                $"Missing {toolkit} dialog result.");
            Require(adapter.ShowSecret(new UiSecretDialogRequest("Mask title", "Code", tokens, IndividualCells: true)) == "4/B",
                $"Missing {toolkit} masked input result.");
            Require(adapter.ShowSecret(new UiSecretDialogRequest("Mask title", "Cancel", tokens)) is null,
                $"Missing {toolkit} secret cancellation result.");
            Require(adapter.ShowSecret(new UiSecretDialogRequest("Mask title", "Empty", [])) == "",
                $"The {toolkit} adapter must distinguish an accepted empty string from a cancelled secret dialog.");
            Require(adapter.NextEvent(TimeSpan.Zero, default) is null, "Unexpected extra event.");
            Require(adapter.NextEvent(TimeSpan.FromMilliseconds(20), default) is null, "Expected event timeout.");
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));
            try
            {
                adapter.NextEvent(TimeSpan.FromSeconds(2), cancellation.Token);
                throw new Exception($"Expected {toolkit} event wait cancellation.");
            }
            catch (OperationCanceledException) { }
            adapter.Close();
            adapter.Close();
            Require(adapter.NextEvent(TimeSpan.Zero, default) is null, "Events should stop after closing.");
        }
        using (var adapter = Create(toolkit, "startup-failure"))
        {
            try
            {
                adapter.Open(window);
                throw new Exception($"Expected {toolkit} startup failure.");
            }
            catch (InvalidOperationException error) when (error.Message.Contains("fixture startup failed", StringComparison.Ordinal))
            {
                Require(error.Message.Contains(toolkit == "Tk" ? "GEOBASIC_PYTHON" : "Toolkit fixture installation instructions.", StringComparison.Ordinal),
                    $"Missing {toolkit} startup troubleshooting instructions.");
            }
        }
        using (var adapter = Create(toolkit, "dialog-wait"))
        {
            adapter.Open(window);
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            try
            {
                adapter.ShowDialog(new UiDialogRequest("Confirm", "Dialog title", "Question", cancellation.Token));
                throw new Exception($"Expected {toolkit} modal cancellation.");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        }
        using (var adapter = Create(toolkit, "secret-wait"))
        {
            adapter.Open(window);
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            try
            {
                adapter.ShowSecret(new UiSecretDialogRequest("Mask title", "Code", tokens, Cancellation: cancellation.Token));
                throw new Exception($"Expected {toolkit} secret dialog cancellation.");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        }
        using (var adapter = Create(toolkit, "startup-stderr"))
        {
            try
            {
                adapter.Open(window);
                throw new Exception($"Expected {toolkit} to report a failed toolkit import.");
            }
            catch (InvalidOperationException error) when (error.Message.Contains("fixture toolkit failed to import", StringComparison.Ordinal)) { }
        }
        using (var adapter = Create(toolkit, "user-close"))
        {
            adapter.Open(window);
            // Refresh can race with a user closing the toolkit window. The Close event must still be available.
            adapter.Update(window);
            Require(adapter.NextEvent(TimeSpan.FromSeconds(2), default) is { Kind: "Close", ElementId: null }, $"Missing {toolkit} close event.");
            Require(adapter.NextEvent(TimeSpan.FromSeconds(2), default) is null, "Expected termination after close.");
        }
        using (var adapter = Create(toolkit, "unexpected-exit"))
        {
            adapter.Open(window);
            try
            {
                adapter.NextEvent(TimeSpan.FromSeconds(2), default);
                throw new Exception($"Expected unexpected {toolkit} process exit to be reported.");
            }
            catch (InvalidOperationException error) when (error.Message.Contains($"{toolkit} backend stopped unexpectedly", StringComparison.Ordinal)) { }
        }
    }

    // Exercise the internal adapter's actual process transport using this test assembly
    // as the helper, so the normal regression suite needs neither Python nor a display.
    private static IUiBackend Create(string toolkit, string mode)
    {
        Func<ProcessStartInfo> launch = () =>
        {
            var executable = Environment.ProcessPath ?? throw new Exception("Cannot locate the test runner executable.");
            var start = new ProcessStartInfo(executable);
            if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(TkUiBackendTests).Assembly.Location);
            start.ArgumentList.Add("--tk-bridge-fixture");
            start.ArgumentList.Add(mode);
            return start;
        };
        if (toolkit == "Tk")
        {
            var type = typeof(UiBackends).Assembly.GetType("GeoBasic.Core.TkUiBackend", throwOnError: true)!;
            var constructor = type.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic,
                binder: null, [typeof(Func<ProcessStartInfo>)], modifiers: null) ?? throw new Exception("Tk process constructor is missing.");
            return (IUiBackend)constructor.Invoke([launch]);
        }

        var sharedType = typeof(UiBackends).Assembly.GetType("GeoBasic.Core.PythonUiBackend", throwOnError: true)!;
        var sharedConstructor = sharedType.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, [typeof(string), typeof(string), typeof(Func<ProcessStartInfo>)], modifiers: null)
            ?? throw new Exception("Shared toolkit process constructor is missing.");
        return (IUiBackend)sharedConstructor.Invoke([toolkit, "Toolkit fixture installation instructions.", launch]);
    }

    public static void RunFixture(string mode)
    {
        if (mode == "startup-failure")
        {
            Emit(new { type = "error", message = "fixture startup failed" });
            return;
        }
        if (mode == "startup-stderr")
        {
            Console.Error.WriteLine("fixture toolkit failed to import");
            return;
        }

        while (Console.ReadLine() is string line)
        {
            using var document = JsonDocument.Parse(line);
            var request = document.RootElement;
            long id = request.GetProperty("id").GetInt64();
            string? operation = request.GetProperty("command").GetString();
            if (operation is "open" or "update")
            {
                var window = request.GetProperty("window");
                Require(window.GetProperty("title").GetString() == "Python UI protocol smoke", "Invalid toolkit snapshot title.");
                var button = window.GetProperty("root").GetProperty("children")[0];
                Require(button.GetProperty("id").GetInt64() == 2, "Invalid toolkit control id.");
                var canvas = window.GetProperty("root").GetProperty("children")[1];
                Require(canvas.GetProperty("canvasPng").GetString() == "fixture-base64" &&
                    canvas.GetProperty("canvasWidth").GetInt64() == 4 &&
                    canvas.GetProperty("canvasHeight").GetInt64() == 2 &&
                    canvas.GetProperty("canvasRevision").GetInt64() == 8 &&
                    canvas.GetProperty("trackInput").GetBoolean(), "Invalid Canvas packet.");
                if (operation == "update")
                {
                    Require(button.GetProperty("text").GetString() == "changed 🛤", "Toolkit update did not preserve UTF-8 text.");
                    Require(window.GetProperty("trackResize").GetBoolean(), "Resize tracking was not sent to the toolkit.");
                    Emit(new { type = "event", kind = "Resize", clientWidth = 400, clientHeight = 300 });
                    Emit(new { type = "event", kind = "Resize", clientWidth = 410, clientHeight = 300 });
                    Emit(new { type = "event", kind = "Click", elementId = 2 });
                    Emit(new { type = "event", kind = "Resize", clientWidth = 420, clientHeight = 300 });
                    Emit(new { type = "event", kind = "Change", elementId = 3, text = "Café" });
                    Emit(new { type = "event", kind = "Change", elementId = 4, @checked = true });
                    Emit(new { type = "event", kind = "Change", elementId = 5, selectedIndex = 1, selectionRevision = 2 });
                    Emit(new { type = "event", kind = "Click", elementId = 6, x = 3, y = 1, canvasRevision = 8 });
                    Emit(new { type = "event", kind = "PointerMove", elementId = 6, x = 0, y = 0, canvasRevision = 8 });
                    Emit(new { type = "event", kind = "PointerMove", elementId = 6, x = 1, y = 1, canvasRevision = 8 });
                    Emit(new { type = "event", kind = "RightClick", elementId = 6, x = 1, y = 1, canvasRevision = 8, button = "Right", control = true });
                    Emit(new { type = "event", kind = "PointerMove", elementId = 6, x = 2, y = 1, canvasRevision = 8 });
                    Emit(new { type = "event", kind = "KeyDown", elementId = 6, key = "A", text = "a", shift = true });
                    Emit(new { type = "event", kind = "DragStart", elementId = 6, x = 0, y = 1, canvasRevision = 8, button = "Left" });
                    Emit(new { type = "event", kind = "DragMove", elementId = 6, x = 1, y = 1, canvasRevision = 8, button = "Left" });
                    Emit(new { type = "event", kind = "DragMove", elementId = 6, x = 2, y = 1, canvasRevision = 8, button = "Left" });
                    Emit(new { type = "event", kind = "Drop", elementId = 6, x = 3, y = 1, canvasRevision = 8, button = "Left" });
                    Emit(new { type = "event", kind = "Scroll", elementId = 6, x = 3, y = 1, canvasRevision = 8, deltaX = -0.25, deltaY = 0.5 });
                    Emit(new { type = "event", kind = "Hover", elementId = 6, x = 3, y = 1, canvasRevision = 8, hoverId = 17 });
                }
            }
            if (operation == "tooltip")
            {
                var tooltip = request.GetProperty("tooltip");
                Require(tooltip.GetProperty("elementId").GetInt64() == 6 &&
                    tooltip.GetProperty("hoverId").GetInt64() == 17 &&
                    tooltip.GetProperty("text").GetString() == "Drag this control",
                    "Invalid Canvas tooltip request.");
            }
            if (operation == "dialog")
            {
                var dialog = request.GetProperty("dialog");
                Require(dialog.GetProperty("kind").GetString() == "Confirm" &&
                    dialog.GetProperty("title").GetString() == "Dialog title" &&
                    dialog.GetProperty("message").GetString() == "Question", "Invalid dialog request.");
                if (mode == "dialog-wait") Thread.Sleep(Timeout.Infinite);
                Emit(new { type = "ack", id, value = "Yes" });
                continue;
            }
            if (operation == "secret")
            {
                var secret = request.GetProperty("secret");
                var message = secret.GetProperty("message").GetString();
                Require(secret.GetProperty("title").GetString() == "Mask title" &&
                    secret.GetProperty("conceal").GetBoolean() &&
                    !secret.TryGetProperty("cancellation", out _), "Invalid secret dialog request.");
                if (mode == "secret-wait") Thread.Sleep(Timeout.Infinite);
                if (message == "Code")
                {
                    var mask = secret.GetProperty("tokens");
                    Require(secret.GetProperty("individualCells").GetBoolean() &&
                        mask[0].GetProperty("kind").GetString() == "Digit" &&
                        mask[1].GetProperty("literal").GetString() == "/" &&
                        mask[2].GetProperty("kind").GetString() == "Letter", "Invalid secret mask.");
                }
                Emit(new { type = "ack", id, value = message == "Cancel" ? null : message == "Empty" ? "" : "4/B" });
                continue;
            }
            Emit(new { type = "ack", id });
            if (mode == "user-close")
            {
                Emit(new { type = "event", kind = "Close" });
                return;
            }
            if (mode == "unexpected-exit" || operation == "close") return;
        }
    }

    private static void Emit(object value)
    {
        Console.WriteLine(JsonSerializer.Serialize(value));
        Console.Out.Flush();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
