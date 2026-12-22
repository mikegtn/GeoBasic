using GeoBasic.Core;

internal static class UiCanvasSecretTests
{
    internal static void Run()
    {
        CheckMasks();
        foreach (bool compiled in new[] { false, true }) Language(compiled);
    }

    private static void CheckMasks()
    {
        var exact = UiInputMask.Create("MFA", "Enter code", "#####/abc", true, false, default, default);
        Check(exact.IsValid("12345/abc") && !exact.IsValid("abc/##/##") && !exact.IsValid("1234/abc"), "Exact mask.");
        var symbols = UiInputMask.Create("Code", "", @"\#@?*", true, true, default, default);
        Check(symbols.IsValid("#Ab!") && !symbols.IsValid("#1b!") && !symbols.IsValid("#Ab\n"), "Escaped mask and character types.");
        var password = UiInputMask.Create("Password", "", "", false, true, default, default);
        Check(password.IsValid("") && password.IsValid("secret 🚂") && !password.IsValid("\ud800") &&
            !password.IsValid("secret\n") && !password.IsValid(new string('x', 4097)), "Unmasked Unicode and bounds.");
        Reject(() => UiInputMask.Create("Code", "", "", true, true, default, default));
        Reject(() => UiInputMask.Create("Code", "", new string('#', 33), true, true, default, default));
        Reject(() => UiInputMask.Create("Code", "", "\\", false, true, default, default));
    }

    private static void Language(bool compiled)
    {
        string name = "CanvasSecret_" + Guid.NewGuid().ToString("N");
        Fixture? fixture = null;
        UiBackends.Register(name, () => fixture = new Fixture());
        string program = $$"""
            Class Model
                Public Surface As UICanvas
            End Class
            Dim window = New UIWindow("Drawing", "{{name}}")
            window.LoadXml("<Window><Canvas Name=""map"" Width=""160"" Height=""80""/></Window>")
            Dim map = window.Find("map")
            Dim canvas = New UICanvas(20, 10)
            canvas.Clear("#FFFFFF")
            canvas.DrawRectangle(0, 0, 5, 5, "#FF0000", True)
            Dim model = New Model()
            model.Surface = canvas
            map.Bind(model, "Surface", "Canvas")
            window.Show()
            Print map.Canvas.Width
            Dim clicked = window.NextEvent(1)
            Print clicked.Name
            Print clicked.X
            Print clicked.Y
            Print clicked.CanvasRevision = canvas.Revision
            Dim copy = canvas.Clone()
            Print copy.GetPixel(2, 2)
            canvas.DrawLine(0, 9, 19, 9, "#000000", 1)
            window.Refresh()
            Try
                Transaction
                    canvas.Clear("white")
                End Transaction
            Catch err
                Print "blocked"
            End Try
            map.Unbind("Canvas")
            map.Canvas = Nothing
            Print map.Canvas = Nothing
            Dim code = window.ShowSecret("Code", "Enter the verification code", "#####/abc", True, False)
            Print code = "12345/abc"
            Dim emptyPassword = window.ShowSecret("Password", "Enter password")
            Print emptyPassword = ""
            Dim cancelled = window.ShowSecret("Password", "Enter password")
            Print cancelled = Nothing
            Print window.ShowDialog("MFA", "Code", "Enter the six-digit code")
            Print window.ShowDialog("Secret", "Code", "Custom", "@?*", True, True)
            Try
                Print window.ShowSecret("Code", "Malformed result", "####")
            Catch err
                Print "mask rejected"
            End Try
            Try
                Print window.ShowSecret("Secret", "Adapter failure")
            Catch err
                Print err.Message
            End Try
            window.Close()
            """;
        using var output = new StringWriter();
        if (!compiled) BasicEngine.Run(program, output);
        else
        {
            var directory = Directory.CreateTempSubdirectory("geobasic-canvas-secret-");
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
        string[] expected = ["20", "map", "3", "4", "True", "#FFFF0000", "blocked", "True", "True", "True", "True", "123456", "Ab!", "mask rejected", "The UI secret dialog failed."];
        Check(output.ToString().ReplaceLineEndings("\n").TrimEnd().Split('\n').SequenceEqual(expected), output.ToString());
        Check(fixture is not null && fixture.DialogCount == 7 && fixture.Drawings.Count >= 2 && fixture.Cleared,
            "Canvas snapshots and modal requests must reach the backend.");
        Check(fixture!.Drawings[0].CanvasRevision != fixture.Drawings[^1].CanvasRevision, "Raster update revision.");
        Check(fixture.Drawings[0].CanvasPng != fixture.Drawings[^1].CanvasPng, "Raster data changes after drawing.");
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (BasicException) { return; }
        throw new InvalidOperationException("Expected input mask rejection.");
    }

    private sealed class Fixture : IUiBackend
    {
        private UiBackendEvent? click;
        internal List<UiControlSnapshot> Drawings { get; } = [];
        internal bool Cleared { get; private set; }
        internal int DialogCount { get; private set; }

        public void Open(UiWindowSnapshot window)
        {
            Update(window);
            var canvas = Drawings.Single();
            click = new UiBackendEvent("Click", canvas.Id, X: 3, Y: 4, CanvasRevision: canvas.CanvasRevision);
        }

        public void Update(UiWindowSnapshot window)
        {
            var canvas = window.Root.Children.Single(element => element.Name == "map");
            Check(canvas.Kind == "Canvas" && canvas.Width == 160 && canvas.Height == 80, "Toolkit-agnostic canvas layout.");
            if (canvas.CanvasPng is null) { Cleared = true; return; }
            Check(canvas.CanvasWidth == 20 && canvas.CanvasHeight == 10, "Logical raster size.");
            byte[] png = Convert.FromBase64String(canvas.CanvasPng);
            Check(png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }), "PNG snapshot.");
            if (Drawings.Count == 0 || Drawings[^1].CanvasRevision != canvas.CanvasRevision) Drawings.Add(canvas);
        }

        public UiBackendEvent? NextEvent(TimeSpan timeout, CancellationToken cancellationToken)
        {
            var result = click;
            click = null;
            return result;
        }

        public string? ShowSecret(UiSecretDialogRequest request)
        {
            switch (++DialogCount)
            {
                case 1:
                    Check(request.IndividualCells && !request.Conceal && request.IsValid("12345/abc") && !request.IsValid("abc/##/##"), "Masked cell dialog.");
                    return "12345/abc";
                case 2:
                    Check(!request.IndividualCells && request.Conceal && request.IsValid(""), "Empty password.");
                    return "";
                case 3: return null;
                case 4:
                    Check(request.IndividualCells && !request.Conceal && request.IsValid("123456"), "MFA defaults.");
                    return "123456";
                case 5:
                    Check(request.IndividualCells && request.Conceal && request.IsValid("Ab!"), "Secret alias mask.");
                    return "Ab!";
                case 6: return "bad-value";
                default: throw new InvalidOperationException("do-not-print-key");
            }
        }

        public void Close() { }
        public void Dispose() { }
    }
}
