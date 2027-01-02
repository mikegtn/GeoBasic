using System.Text.Json;
using GeoBasic.Core;
using SkiaSharp;

// Drive the real desktop event loop in spending.bas, keeping one window
// alive across the full sequence. Emit its snapshots for the browser test.
var actions = JsonSerializer.Deserialize<ActionStep[]>(Console.ReadLine()!)!;
using var output = new StringWriter();
var driver = new Driver(actions, output, args[1]);
UiBackends.Register("ReviewTest", () => driver);
var image = BasicEngine.PrepareCompiledProgram(File.ReadAllBytes(args[0]), args[0]);
var command = new BasicCommand("ReviewTest");
if (!image.Run(output, TextReader.Null, command) || command.ExitCode != 0 || !driver.Done)
    throw new InvalidOperationException("The desktop form did not finish the review.");

internal sealed record ActionStep(string Control, int Index, int? X, int? Y);

internal sealed class Driver(ActionStep[] actions, StringWriter output, string exportPath) : IUiBackend
{
    private int position;
    private UiWindowSnapshot? window;
    public bool Done { get; private set; }

    public void Open(UiWindowSnapshot value) => window = value;
    public void Update(UiWindowSnapshot value) => window = value;
    public void Close() => window = null;
    public void Dispose() => Close();

    public string ShowDialog(UiDialogRequest request) => request.Kind == "SaveFile"
        ? exportPath : throw new InvalidOperationException("Unexpected dialog.");

    // Decode what the native window actually received, including the hole,
    // detached polygon, selected outline and each legend swatch.
    private void CheckRaster(JsonElement layer)
    {
        SKBitmap Read(string name) =>
            SKBitmap.Decode(Convert.FromBase64String(Find(window!.Root, name)!.CanvasPng!));
        using var map = Read("drawing");
        using var legend = Read("legend");
        static void Expect(SKBitmap bmp, int x, int y, string colour)
        {
            var actual = bmp.GetPixel(x, y);
            if (actual != SKColor.Parse(colour))
                throw new InvalidOperationException($"At {x},{y} expected {colour}, got {actual}.");
        }

        var features = layer.GetProperty("features");
        void Feature(int index, int x, int y, int edgeX, int edgeY)
        {
            var item = features[index];
            Expect(map, x, y, item.GetProperty("fill").GetString()!);
            Expect(map, edgeX, edgeY, item.GetProperty("selected").GetBoolean() ? "#12343D" : "#F4F7F3");
        }
        Feature(0, 160, 174, 38, 160);
        Feature(1, 290, 175, 361, 175);
        Feature(1, 300, 50, 321, 50);
        Feature(2, 65, 65, 100, 28);
        Expect(map, 100, 210, "#F4F7F3");
        int y = 12;
        foreach (var entry in layer.GetProperty("legend").EnumerateArray())
        {
            Expect(legend, 15, y, entry.GetProperty("fill").GetString()!);
            y += 24;
        }
    }

    public UiBackendEvent NextEvent(TimeSpan timeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Done || window is null) throw new InvalidOperationException("Unexpected poll.");
        string layer = output.ToString().TrimEnd();
        output.GetStringBuilder().Clear();
        using var doc = JsonDocument.Parse(layer);
        CheckRaster(doc.RootElement);
        if (position > 0 && actions[position - 1].Control == "export" &&
            File.ReadAllText(exportPath) != doc.RootElement.GetProperty("csv").GetString())
            throw new InvalidOperationException("Desktop CSV differs from the bound layer.");
        Console.WriteLine(ReviewFrame.Encode(window, position + 1, layer));
        if (position == actions.Length)
        {
            Done = true;
            return new UiBackendEvent("Close");
        }
        var action = actions[position++];
        var target = Find(window.Root, action.Control)
            ?? throw new InvalidOperationException($"Inactive desktop control {action.Control}.");
        return target.Kind switch
        {
            "Canvas" => new("Click", target.Id, X: action.X, Y: action.Y, CanvasRevision: target.CanvasRevision),
            "Button" when action.Index == -1 => new("Click", target.Id),
            "DataGrid" when action.Index >= 0 && action.Index < target.Rows!.Count =>
                new("Change", target.Id, SelectedIndex: action.Index, SelectionRevision: target.SelectionRevision + 1),
            _ => throw new InvalidOperationException("Invalid desktop action.")
        };
    }

    private static UiControlSnapshot? Find(UiControlSnapshot item, string name)
    {
        if (!item.Enabled || !item.Visible) return null;
        if (item.Name == name) return item;
        foreach (var child in item.Children)
            if (Find(child, name) is { } match) return match;
        return null;
    }
}
