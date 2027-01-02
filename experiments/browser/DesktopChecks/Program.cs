using System.Text.Json;
using GeoBasic.Core;

// Drive the real desktop event loop in spending.bas, keeping one window
// alive across the full sequence. Emit its snapshots for the browser test.
var actions = JsonSerializer.Deserialize<ActionStep[]>(Console.ReadLine()!)!;
var driver = new Driver(actions);
UiBackends.Register("ReviewTest", () => driver);
var image = BasicEngine.PrepareCompiledProgram(File.ReadAllBytes(args[0]), args[0]);
var command = new BasicCommand("ReviewTest");
if (!image.Run(TextWriter.Null, TextReader.Null, command) || command.ExitCode != 0 || !driver.Done)
    throw new InvalidOperationException("The desktop form did not finish the review.");

internal sealed record ActionStep(string Control, int Index);

internal sealed class Driver(ActionStep[] actions) : IUiBackend
{
    private int position;
    private UiWindowSnapshot? window;
    public bool Done { get; private set; }

    public void Open(UiWindowSnapshot value) => window = value;
    public void Update(UiWindowSnapshot value) => window = value;
    public void Close() => window = null;
    public void Dispose() => Close();

    public UiBackendEvent NextEvent(TimeSpan timeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Done || window is null) throw new InvalidOperationException("Unexpected poll.");
        Console.WriteLine(ReviewFrame.Encode(window, position + 1));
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
