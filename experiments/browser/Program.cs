using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using System.Text;
using GeoBasic.Core;

[SupportedOSPlatform("browser")]
public static partial class Program
{
    private static BasicEngine.PreparedProgram? program;

    public static void Main() { }

    // JS cannot supply a program, source path or command line.
    [JSExport]
    public static string Run()
    {
        program ??= Prepare();
        using var output = new BoundedOutput();
        using var input = new StringReader("");
        var command = new BasicCommand();
        if (!program.Run(output, input, command))
            throw new InvalidOperationException("Unexpected active worker.");
        if (command.ExitCode != 0)
            throw new InvalidOperationException($"Exit code {command.ExitCode}.");
        return output.ToString();
    }

    private static BasicEngine.PreparedProgram Prepare()
    {
        using var stream = typeof(Program).Assembly.GetManifestResourceStream("probe.blc")
            ?? throw new InvalidOperationException("Missing probe.blc.");
        using var image = new MemoryStream();
        stream.CopyTo(image);
        return BasicEngine.PrepareCompiledProgram(image.ToArray(), "probe.blc");
    }

    private sealed class BoundedOutput : TextWriter
    {
        private readonly StringBuilder text = new();
        public override Encoding Encoding => System.Text.Encoding.UTF8;

        public override void Write(char value)
        {
            if (text.Length >= 4096)
                throw new InvalidOperationException("Output exceeded 4096 characters.");
            text.Append(value);
        }

        public override string ToString() => text.ToString();
    }
}
