using GeoBasic.Core;

internal static class UiCanvasInputTests
{
    internal static void Run()
    {
        foreach (bool compiled in new[] { false, true }) Run(compiled);
    }

    private static void Run(bool compiled)
    {
        string name = "CanvasInput_" + Guid.NewGuid().ToString("N");
        UiBackends.Register(name, () => new Fixture());
        string program = $$"""
            Dim window = New UIWindow("Drawing", "{{name}}")
            window.LoadXml("<Canvas Name=""draw"" TrackInput=""True""/>")
            Dim draw = window.Find("draw")
            Print draw.TrackInput
            draw.TrackInput = False
            draw.Canvas = New UICanvas(20, 10)
            window.Show()
            Try
                Dim first = window.NextEvent(1)
                Print first.Kind & " " & first.Button
                draw.TrackInput = True
                Dim motion = window.NextEvent(1)
                Print motion.Kind & " " & ToStr(motion.X) & " " & ToStr(motion.Y)
                Print motion.CanvasRevision = draw.Canvas.Revision And motion.Button = "" And motion.Shift
                For index As Integer = 1 To 3
                    Dim clicked = window.NextEvent(1)
                    Print clicked.Kind & " " & clicked.Button
                Next index
                Dim typed = window.NextEvent(1)
                Print typed.Kind & " " & typed.Key & " " & typed.Text
                Print typed.X = Nothing And typed.Y = Nothing And typed.CanvasRevision = Nothing And typed.Button = ""
                Print typed.Shift And typed.Control And typed.Alt
            Finally
                window.Close()
            End Try
            """;

        using var output = new StringWriter();
        if (!compiled) BasicEngine.Run(program, output);
        else
        {
            var directory = Directory.CreateTempSubdirectory("geobasic-canvas-input-");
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

        string[] expected = ["True", "Click Left", "PointerMove 9 7", "True",
            "RightClick Right", "MiddleClick Middle", "DoubleClick Left", "KeyDown A a", "True", "True"];
        if (!output.ToString().ReplaceLineEndings("\n").TrimEnd().Split('\n').SequenceEqual(expected))
            throw new InvalidOperationException("Unexpected canvas input output:\n" + output.ToString());
    }

    private sealed class Fixture : IUiBackend
    {
        private readonly Queue<UiBackendEvent> events = new();
        private bool startedTracking;

        public void Open(UiWindowSnapshot window)
        {
            var canvas = window.Root.Children.Single();
            if (canvas.TrackInput) throw new InvalidOperationException("The program disabled tracking.");
            events.Enqueue(new("PointerMove", canvas.Id, X: 1, Y: 2, CanvasRevision: canvas.CanvasRevision));
            events.Enqueue(new("Click", canvas.Id, X: 3, Y: 4, CanvasRevision: canvas.CanvasRevision));
        }

        public void Update(UiWindowSnapshot window)
        {
            var canvas = window.Root.Children.Single();
            if (startedTracking || !canvas.TrackInput) return;
            startedTracking = true;
            var position = new UiBackendEvent("PointerMove", canvas.Id, X: 9, Y: 7, CanvasRevision: canvas.CanvasRevision, Shift: true);
            events.Enqueue(position);
            events.Enqueue(position with { Kind = "RightClick", Button = "Right" });
            events.Enqueue(position with { Kind = "MiddleClick", Button = "Middle" });
            events.Enqueue(position with { Kind = "DoubleClick", Button = "Left" });
            events.Enqueue(new("KeyDown", canvas.Id, Text: "a", Key: "A", Shift: true, Control: true, Alt: true));
        }

        public UiBackendEvent? NextEvent(TimeSpan timeout, CancellationToken cancellationToken) =>
            events.TryDequeue(out var result) ? result : null;

        public void Close() { }
        public void Dispose() { }
    }
}
