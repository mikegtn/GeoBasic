using System.Diagnostics;
using GeoBasic.Core;

// Use the real restricted assembly on the desktop, with no browser or native UI.
if (args.Length == 0)
    throw new ArgumentException("Supply at least one GeoBasic compiler command.");

foreach (var compiler in args)
{
    var directory = Directory.CreateTempSubdirectory("GeoBasic events ");
    var path = Path.Combine(directory.FullName, "events.blc");
    try
    {
        var start = new ProcessStartInfo(compiler) { UseShellExecute = false };
        start.ArgumentList.Add("compile");
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "events.bas"));
        start.ArgumentList.Add(path);
        using var process = Process.Start(start)!;
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException("Fixture compilation failed.");
        Check(BasicEngine.PrepareCompiledProgram(File.ReadAllBytes(path), "events.blc"));
        Console.WriteLine($"PASS {Path.GetFileName(compiler)} browser event checks");
    }
    finally
    {
        File.Delete(path);
        directory.Delete();
    }
}

static void Check(BasicEngine.PreparedProgram image)
{
    static IEnumerable<UiControlSnapshot> Descendants(UiControlSnapshot root) =>
        root.Children.SelectMany(Descendants).Prepend(root);

    string Execute(string mode)
    {
        using var output = new StringWriter();
        using var input = new StringReader(mode);
        if (!image.Run(output, input, new BasicCommand())) throw new InvalidOperationException("Active worker.");
        return output.ToString().TrimEnd();
    }

    void Reject(string mode, string control, string kind, int index, string expected, int x = -1, int y = -1)
    {
        using var run = BrowserUi.Begin(control, kind, index, x, y);
        try { Execute(mode); }
        catch (BasicException error) when (error.Message.Contains(expected, StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException($"Expected rejection for {mode} ({control}, {kind}, {index}).");
    }

    const string unavailable = "Operation unavailable in the GeoBasic browser runtime.";
    const string missing = "no matching enabled control or row";
    Reject("headless", "", "", -1, unavailable);
    Reject("wait", "", "", -1, unavailable);
    Reject("hidden", "go", "Click", -1, missing);
    Reject("disabled", "rows", "Change", 0, missing);
    Reject("disable", "go", "Click", -1, missing);
    Reject("unknown", "absent", "Click", -1, missing);
    Reject("wrong kind", "rows", "Click", -1, missing);
    Reject("invalid row", "rows", "Change", 2, missing);
    Reject("replace", "go", "Click", -1, "outdated control");
    Reject("rebind", "rows", "Change", 0, "outdated control");
    Reject("same cells", "rows", "Change", 1, "outdated control");
    Reject("duplicate", "go", "Click", -1, "no longer available");

    Reject("resize", "surface", "Click", -1, "outdated control", 12, 20);
    Reject("right edge", "surface", "Click", -1, missing, 40, 0);
    Reject("bottom edge", "surface", "Click", -1, missing, 0, 30);
    Reject("hidden", "surface", "Click", -1, missing, 12, 20);
    Reject("no position", "surface", "Click", -1, missing);
    Reject("button position", "go", "Click", -1, missing, 12, 20);
    using (var run = BrowserUi.Begin("surface", "Click", -1, 39, 0))
    {
        if (Execute("normal") != "39,0" || !run.Consumed)
            throw new InvalidOperationException("Canvas click failed.");
    }
    using (var run = BrowserUi.Begin())
    {
        if (Execute("normal") != "empty" || run.Consumed)
            throw new InvalidOperationException("An empty poll generated input.");
    }
    using (var run = BrowserUi.Begin("go", "Click"))
    {
        if (Execute("normal") != "Click go" || !run.Consumed)
            throw new InvalidOperationException("Button click failed.");
    }
    using (var run = BrowserUi.Begin("rows", "Change", 1))
    {
        if (Execute("normal") != "002 16" || !run.Consumed)
            throw new InvalidOperationException("Bound selection failed.");
        var grid = Descendants(run.Window.Root).Single(child => child.Name == "rows");
        if (grid.SelectedIndex != 1 || grid.SelectionRevision != 1 || grid.Rows![1][0] != "002")
            throw new InvalidOperationException("The final grid snapshot does not match the event.");
    }
    try { Execute("normal"); }
    catch (BasicException error) when (error.Message == unavailable) { return; }
    throw new InvalidOperationException("A Browser scope leaked into the next invocation.");
}
