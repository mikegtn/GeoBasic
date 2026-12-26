using GeoBasic.Core;

internal static class UiResizeTests
{
    internal static void Run()
    {
        foreach (bool compiled in new[] { false, true }) Verify(compiled);
    }

    private static void Verify(bool compiled)
    {
        string name = "Resize_" + Guid.NewGuid().ToString("N");
        UiBackends.Register(name, () => new Fixture());
        string program = $$"""
            Dim window = New UIWindow("Layout", "{{name}}")
            Print window.TrackResize
            window.LoadXml("<Window><StackPanel Name=""row"" Wrap=""True"" Orientation=""Horizontal""><Button Name=""ok""/></StackPanel></Window>")
            Print window.Find("row").Wrap
            window.Show()
            Try
                Dim click = window.NextEvent(1)
                Print click.Kind & " " & click.Name
                Print click.ClientWidth = Nothing And click.ClientHeight = Nothing
                window.TrackResize = True
                Dim size = window.NextEvent(1)
                Print size.Kind & " " & ToStr(size.ClientWidth) & " " & ToStr(size.ClientHeight)
                Print size.Target = Nothing And size.Name = ""
                Print window.Width = 520 And window.Height = 320
                window.LoadXml("<StackPanel/>")
                Print window.TrackResize
                window.LoadXml("<Window TrackResize=""False""/>")
                Print window.TrackResize
            Finally
                window.Close()
            End Try
            """;

        using var output = new StringWriter();
        if (!compiled) BasicEngine.Run(program, output);
        else
        {
            var directory = Directory.CreateTempSubdirectory("geobasic-resize-");
            try
            {
                string source = Path.Combine(directory.FullName, "main.bas");
                string artifact = Path.ChangeExtension(source, ".blc");
                File.WriteAllText(source, program);
                BasicEngine.CompileFile(source, artifact);
                BasicEngine.RunFile(artifact, output);
            }
            finally { directory.Delete(true); }
        }

        string[] expected = ["False", "True", "Click ok", "True", "Resize 600 420", "True", "True", "True", "False"];
        if (!output.ToString().ReplaceLineEndings("\n").TrimEnd().Split('\n').SequenceEqual(expected))
            throw new InvalidOperationException("Unexpected window event output:\n" + output.ToString());
    }

    private sealed class Fixture : IUiBackend
    {
        private readonly Queue<UiBackendEvent> events = new();
        private bool enabled;

        public void Open(UiWindowSnapshot window)
        {
            events.Enqueue(new UiBackendEvent("Resize") { ClientWidth = 560, ClientHeight = 340 });
            events.Enqueue(new("Click", window.Root.Children.Single().Children.Single().Id));
        }

        public void Update(UiWindowSnapshot window)
        {
            if (!enabled && window.TrackResize)
            {
                events.Enqueue(new UiBackendEvent("Resize") { ClientWidth = 0, ClientHeight = 420 });
                events.Enqueue(new UiBackendEvent("Resize") { ClientWidth = 600, ClientHeight = 420 });
            }
            enabled = window.TrackResize;
        }

        public UiBackendEvent? NextEvent(TimeSpan timeout, CancellationToken cancellationToken) =>
            events.TryDequeue(out var result) ? result : null;

        public void Close() { }
        public void Dispose() { }
    }
}
