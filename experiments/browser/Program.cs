using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using GeoBasic.Core;

[SupportedOSPlatform("browser")]
public static partial class Program
{
    private static readonly Dictionary<string, BasicEngine.PreparedProgram> Programs = new();

    public static void Main() { }

    [JSImport("started", "probe")]
    internal static partial void LoopStarted();

    // JS can select a reviewed fixture only. It cannot supply code, a path or arguments.
    [JSExport]
    public static string Run(string fixture)
    {
        if (fixture == "corrupt")
            return CheckInvalidImage();
        if (fixture is not ("probe" or "closure" or "amounts" or "review" or "areas" or "fault" or "loop" or "hosts"))
            throw new ArgumentException("Unknown fixture.");

        var program = Prepared(fixture);
        using var output = new BoundedOutput(fixture == "loop");
        using var input = new StringReader(fixture == "areas" ? AreaInput() : "");
        var command = new BasicCommand();
        try
        {
            if (!program.Run(output, input, command))
                throw new InvalidOperationException("Unexpected active worker.");
        }
        catch (BasicException error) when (fixture == "fault")
        {
            return $"{Path.GetFileName(error.Span.SourceName?.Replace('\\', '/'))}:{error.Span} {error.Message}";
        }

        if (command.ExitCode != 0)
            throw new InvalidOperationException($"Exit code {command.ExitCode}.");
        return output.ToString();
    }

    private static BasicEngine.PreparedProgram Prepared(string fixture)
    {
        if (!Programs.TryGetValue(fixture, out var program))
        {
            program = BasicEngine.PrepareCompiledProgram(Image(fixture), fixture + ".blc");
            Programs.Add(fixture, program);
        }
        return program;
    }

    private static int revision;
    private static string saved = "";
    private static string? inputs;

    // One verified program and immutable resources per worker. Bind the saved
    // view before dispatching a single event. Commit only a completed frame.
    [JSExport]
    public static string Review(int expectedRevision, string control, int index, int x, int y)
    {
        if (revision != expectedRevision || (revision == 0) != (control == ""))
            throw new InvalidOperationException("Outdated review event.");
        string kind = control == "" ? "" : index == -1 ? "Click" : "Change";
        if ((control == "drawing") != (x >= 0 && y >= 0) || control == "legend")
            throw new InvalidOperationException("Invalid map input.");
        using var run = BrowserUi.Begin(control, kind, index, x, y);
        inputs ??= AreaInput(includeForm: true);
        using var input = new StringReader(inputs + saved + "\n");
        using var output = new BoundedOutput(false, 16384);
        var command = new BasicCommand("Browser");
        if (!Prepared("spending").Run(output, input, command) || command.ExitCode != 0 ||
            run.Consumed != (control != ""))
            throw new InvalidOperationException("Incomplete review event.");

        using var lines = new StringReader(output.ToString());
        string? state = lines.ReadLine(), layer = lines.ReadLine();
        if (string.IsNullOrEmpty(state) || string.IsNullOrEmpty(layer) || lines.ReadLine() is not null)
            throw new InvalidOperationException("Invalid review state.");
        int next = checked(revision + 1);
        string json = ReviewFrame.Encode(run.Window, next, layer);
        saved = state;
        revision = next;
        return json;
    }

    // One JSON string per line, in the same order as the desktop test.
    // The page has no way to supply data, a path or an arbitrary program.
    private static string AreaInput(bool includeForm = false)
    {
        var lines = new StringBuilder();
        string[] resources = includeForm
            ? ["areas.geojson", "accepted.csv", "adjusted.csv", "spending.xml"]
            : ["areas.geojson", "accepted.csv", "adjusted.csv"];
        foreach (string resource in resources)
        {
            using var stream = typeof(Program).Assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException("Missing geography control.");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            lines.Append('"').Append(JsonEncodedText.Encode(reader.ReadToEnd()).ToString()).AppendLine("\"");
        }
        return lines.ToString();
    }

    private static string CheckInvalidImage()
    {
        var bytes = Image("probe");
        bytes[^1] ^= 1;
        try
        {
            BasicEngine.CheckCompiledProgram(bytes, "corrupt.blc");
            throw new InvalidOperationException("Damaged image was accepted.");
        }
        catch (BasicException error)
        {
            return error.Message;
        }
    }

    private static byte[] Image(string name)
    {
        using var stream = typeof(Program).Assembly.GetManifestResourceStream(name + ".blc")
            ?? throw new InvalidOperationException("Missing fixture.");
        using var image = new MemoryStream();
        stream.CopyTo(image);
        return image.ToArray();
    }

    private sealed class BoundedOutput(bool notifyLoop, int limit = 4096) : TextWriter
    {
        private readonly StringBuilder text = new();
        public override Encoding Encoding => System.Text.Encoding.UTF8;

        public override void Write(char value)
        {
            if (text.Length >= limit)
                throw new InvalidOperationException($"Output exceeded {limit} characters.");
            text.Append(value);
            if (notifyLoop && value == '\n' && text.ToString().TrimEnd() == "started")
                LoopStarted();
        }

        public override string ToString() => text.ToString();
    }
}
