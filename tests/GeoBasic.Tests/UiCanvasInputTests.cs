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
        Fixture? fixture = null;
        UiBackends.Register(name, () => fixture = new Fixture());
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
                Print typed.DeltaX = 0 And typed.DeltaY = 0
                For index As Integer = 1 To 3
                    Dim gesture = window.NextEvent(1)
                    Print gesture.Kind & " " & gesture.Button & " " & ToStr(gesture.X)
                Next index
                Dim scroll = window.NextEvent(1)
                Print scroll.Kind & " " & ToStr(scroll.X)
                Print scroll.DeltaX = -0.25 And scroll.DeltaY = 0.5 And scroll.CanvasRevision = draw.Canvas.Revision
                Dim hover = window.NextEvent(1)
                Print hover.Kind & " " & ToStr(hover.X) & "," & ToStr(hover.Y)
                Print hover.CanvasRevision = draw.Canvas.Revision And hover.Button = ""
                window.ShowTooltip(hover, "Drag this control")
                window.ShowTooltip(hover, "")
                Try
                    window.ShowTooltip(typed, "Wrong event")
                Catch problem
                    Print "rejected non-hover"
                End Try
                draw.TrackInput = False
                Dim cancelled = window.NextEvent(1)
                Print cancelled.Kind & " " & cancelled.Button
                Print cancelled.X = Nothing And cancelled.Y = Nothing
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
            "RightClick Right", "MiddleClick Middle", "DoubleClick Left", "KeyDown A a", "True", "True", "True",
            "DragStart Left 8", "DragMove Left 9", "Drop Left 10", "Scroll 9", "True",
            "Hover 9,7", "True", "rejected non-hover", "DragCancel Left", "True"];
        if (!output.ToString().ReplaceLineEndings("\n").TrimEnd().Split('\n').SequenceEqual(expected))
            throw new InvalidOperationException("Unexpected canvas input output:\n" + output.ToString());
        if (fixture is null || !fixture.Tooltips.SequenceEqual([
            new UiTooltipRequest(fixture.CanvasId, 17, "Drag this control"), new UiTooltipRequest(fixture.CanvasId, 17, "")]))
            throw new InvalidOperationException("The window did not send the expected tooltip text for the captured hover.");
    }

    private sealed class Fixture : IUiBackend
    {
        private readonly Queue<UiBackendEvent> events = new();
        private bool startedTracking;
        internal List<UiTooltipRequest> Tooltips { get; } = [];
        internal long CanvasId { get; private set; }

        public void Open(UiWindowSnapshot window)
        {
            var canvas = window.Root.Children.Single();
            CanvasId = canvas.Id;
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
            events.Enqueue(position with { Kind = "DragStart", Button = "Left", X = 8 });
            events.Enqueue(position with { Kind = "DragMove", Button = "Left" });
            events.Enqueue(position with { Kind = "Drop", Button = "Left", X = 10 });
            events.Enqueue(position with { Kind = "Scroll", DeltaX = -0.25, DeltaY = 0.5 });
            events.Enqueue(position with { Kind = "Hover" });
            events.Enqueue(position with { Kind = "Hover", HoverId = 17 });
            events.Enqueue(new("DragCancel", canvas.Id, Button: "Left"));
        }

        public UiBackendEvent? NextEvent(TimeSpan timeout, CancellationToken cancellationToken) =>
            events.TryDequeue(out var result) ? result : null;

        public void ShowTooltip(UiTooltipRequest request) => Tooltips.Add(request);
        public void Close() { }
        public void Dispose() { }
    }
}
