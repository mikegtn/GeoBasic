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
        var root = new UiControlSnapshot(1, "StackPanel", "", "", true, true, false, "Vertical", 0, 0, [button]);
        var window = new UiWindowSnapshot("Python UI protocol smoke", 250, 200, root);
        using (var adapter = Create(toolkit, "normal"))
        {
            adapter.Open(window);
            adapter.Update(window with { Root = root with { Children = [button with { Text = "changed 🛤" }] } });
            var click = adapter.NextEvent(TimeSpan.FromSeconds(2), default);
            Require(click is { Kind: "Click", ElementId: 2 }, $"Missing {toolkit} click event.");
            var change = adapter.NextEvent(TimeSpan.FromSeconds(2), default);
            Require(change is { Kind: "Change", ElementId: 3, Text: "Café" }, $"Missing {toolkit} text change event.");
            var check = adapter.NextEvent(TimeSpan.FromSeconds(2), default);
            Require(check is { Kind: "Change", ElementId: 4, Checked: true }, $"Missing {toolkit} checkbox change event.");
            var selection = adapter.NextEvent(TimeSpan.FromSeconds(2), default);
            Require(selection is { Kind: "Change", ElementId: 5, SelectedIndex: 1, SelectionRevision: 2 }, $"Missing {toolkit} selection event.");
            Require(adapter.ShowDialog(new UiDialogRequest("Confirm", "Dialog title", "Question")) == "Yes",
                $"Missing {toolkit} dialog result.");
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
                if (operation == "update")
                {
                    Require(button.GetProperty("text").GetString() == "changed 🛤", "Toolkit update did not preserve UTF-8 text.");
                    Emit(new { type = "event", kind = "Click", elementId = 2 });
                    Emit(new { type = "event", kind = "Change", elementId = 3, text = "Café" });
                    Emit(new { type = "event", kind = "Change", elementId = 4, @checked = true });
                    Emit(new { type = "event", kind = "Change", elementId = 5, selectedIndex = 1, selectionRevision = 2 });
                }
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
