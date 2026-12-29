using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using GeoBasic.Core;

namespace GeoBasic.Cli;

internal static class StandaloneLinker
{
    private static ReadOnlySpan<byte> HeaderMagic => "GB-LINK-PROGRAM!"u8;
    private static ReadOnlySpan<byte> FooterMagic => "GB-END-PROGRAM!!"u8;
    private const int FormatVersion = 1;
    private const int DigestLength = 32;
    private static readonly string[] SupportedRids = [
        "win-x64", "win-arm64", "win-x86",
        "osx-arm64", "osx-x64",
        "linux-x64", "linux-arm64", "linux-arm",
        "linux-musl-x64", "linux-musl-arm64", "linux-musl-arm"
    ];

    /// <summary>Runs an embedded program, which receives every argument, before the normal CLI interprets any.</summary>
    internal static bool TryRunEmbedded(string[] args, TextWriter output, TextReader input, out int exitCode)
    {
        exitCode = 0;
        string? process = Environment.ProcessPath;
        if (process is null || !(OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()))
            return false;

        byte[] bytecode;
        try
        {
            using var stream = File.OpenRead(process);
            StandaloneHost host;
            try { host = StandaloneHost.Read(stream); }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or FormatException)
            {
                // A framework-dependent CLI runs through dotnet or a regular
                // apphost. Neither has a single-file bundle manifest.
                return false;
            }
            if (host.HasPlainTail(stream, host.ManifestEnd))
                return false;
            bytecode = ReadPayload(stream, host);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"{process}: error: {ex.Message}");
            exitCode = 2;
            return true;
        }

        try
        {
            var command = new BasicCommand(args);
            BasicEngine.RunCompiledProgram(bytecode, process, output, input, command);
            exitCode = command.ExitCode;
        }
        catch (BasicException ex)
        {
            Console.Error.WriteLine($"{ex.Span.SourceName ?? process}:{ex.Span.Line}:{ex.Span.Column}: error: {ex.Message}");
            exitCode = 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine($"{process}: error: {ex.Message}");
            exitCode = 2;
        }
        return true;
    }

    internal static int Link(string[] args, TextWriter output)
    {
        LinkOptions options = Parse(args);
        string inputPath = Path.GetFullPath(options.Input);
        if (!Path.GetExtension(inputPath).Equals(".blc", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Linking requires a .blc compiled program.");
        var bytecode = ReadBytecode(inputPath);
        BasicEngine.CheckCompiledProgram(bytecode, inputPath);

        string rid = options.Rid ?? RuntimeInformation.RuntimeIdentifier.ToLowerInvariant();
        if (!SupportedRids.Contains(rid, StringComparer.Ordinal))
            throw new ArgumentException($"Unsupported linker target '{rid}'. Supported targets: {string.Join(", ", SupportedRids)}.");
        bool windows = rid.StartsWith("win-", StringComparison.Ordinal);
        string destination = Path.GetFullPath(options.Output ??
            Path.Combine(Path.GetDirectoryName(inputPath)!, Path.GetFileNameWithoutExtension(inputPath) + (windows ? ".exe" : "")));
        string template = FindTemplate(options.Template, rid);
        if (SamePath(inputPath, destination) || SamePath(template, destination))
            throw new ArgumentException("Link output cannot overwrite the compiled program or runtime template.");

        using var source = File.OpenRead(template);
        StandaloneHost host;
        try
        {
            host = StandaloneHost.Read(source);
            host.ValidateTemplate(source, rid);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or FormatException or BadImageFormatException or OverflowException)
        {
            throw new ArgumentException($"Invalid GeoBasic linker template '{template}': {ex.Message}", ex);
        }

        bool replace = File.Exists(destination);
        if (replace) RequireLinkedOutput(destination);
        string temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".geobasic-link-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                host.CopyTemplate(source, file);
                WritePayload(file, bytecode);
                host.FinishImage(file);
                file.Flush(flushToDisk: true);
            }
            if (!windows && !OperatingSystem.IsWindows())
                SetExecutable(temporary);
            File.Move(temporary, destination, overwrite: replace);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
        output.WriteLine($"Linked {destination} ({rid})");
        return 0;
    }

    private static byte[] ReadBytecode(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length <= 0 || stream.Length > BasicEngine.MaxCompiledProgramLength)
            throw new ArgumentException("Unsupported bytecode file size.");
        var bytecode = new byte[(int)stream.Length];
        stream.ReadExactly(bytecode);
        if (stream.ReadByte() >= 0)
            throw new IOException("The compiled program changed while reading.");
        return bytecode;
    }

    private static void WritePayload(Stream stream, byte[] bytecode)
    {
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(HeaderMagic);
        writer.Write(FormatVersion);
        writer.Write(bytecode.Length);
        writer.Write(SHA256.HashData(bytecode));
        writer.Write(bytecode);
        writer.Write(FooterMagic);
    }

    private static byte[] ReadPayload(Stream stream, StandaloneHost host)
    {
        stream.Position = host.ManifestEnd;
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (!reader.ReadBytes(HeaderMagic.Length).AsSpan().SequenceEqual(HeaderMagic) ||
            reader.ReadInt32() != FormatVersion)
            throw new InvalidDataException("Invalid or unsupported standalone GeoBasic program header.");
        int length = reader.ReadInt32();
        if (length <= 0 || length > BasicEngine.MaxCompiledProgramLength ||
            host.UnsignedEnd - stream.Position < (long)length + DigestLength + FooterMagic.Length)
            throw new InvalidDataException("Invalid standalone GeoBasic program length.");
        byte[] digest = reader.ReadBytes(DigestLength);
        var bytecode = new byte[length];
        stream.ReadExactly(bytecode);
        if (!reader.ReadBytes(FooterMagic.Length).AsSpan().SequenceEqual(FooterMagic) ||
            !host.HasPlainTail(stream, stream.Position))
            throw new InvalidDataException("Invalid standalone GeoBasic program footer.");
        if (!CryptographicOperations.FixedTimeEquals(digest, SHA256.HashData(bytecode)))
            throw new InvalidDataException("Standalone GeoBasic program checksum does not match.");
        return bytecode;
    }

    private static void RequireLinkedOutput(string destination)
    {
        try
        {
            using var stream = File.OpenRead(destination);
            var host = StandaloneHost.Read(stream);
            ReadPayload(stream, host);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException)
        {
            throw new ArgumentException($"Link output '{destination}' already exists and is not a linked GeoBasic program.", ex);
        }
    }

    private static string FindTemplate(string? explicitTemplate, string rid)
    {
        if (explicitTemplate is not null)
            return Path.GetFullPath(explicitTemplate);
        string name = rid.StartsWith("win-", StringComparison.Ordinal) ? "geobasic.exe" : "geobasic";
        string? configuredRoot = Environment.GetEnvironmentVariable("GEOBASIC_LINKER_TEMPLATES");
        if (!string.IsNullOrWhiteSpace(configuredRoot))
        {
            string configured = Path.GetFullPath(Path.Combine(configuredRoot, rid, name));
            if (File.Exists(configured))
                return configured;
        }
        string adjacent = Path.Combine(AppContext.BaseDirectory, "linker-templates", rid, name);
        if (File.Exists(adjacent))
            return adjacent;
        if (Environment.ProcessPath is { } process && rid == RuntimeInformation.RuntimeIdentifier)
        {
            // A self-contained CLI can supply its own image without an SDK or
            // a separately distributed runtime template.
            try
            {
                using var stream = File.OpenRead(process);
                StandaloneHost host = StandaloneHost.Read(stream);
                if (host.HasPlainTail(stream, host.ManifestEnd))
                    return process;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or UnauthorizedAccessException) { }
        }
        throw new ArgumentException($"No GeoBasic linker template for {rid}. Run the self-contained GeoBasic executable, specify --template, or provide linker-templates/{rid}/{name}.");
    }

    private static bool SamePath(string left, string right) =>
        string.Equals(left, right, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static void SetExecutable(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        UnixFileMode mode = File.GetUnixFileMode(path) | UnixFileMode.UserExecute;
        if ((mode & UnixFileMode.GroupRead) != 0) mode |= UnixFileMode.GroupExecute;
        if ((mode & UnixFileMode.OtherRead) != 0) mode |= UnixFileMode.OtherExecute;
        File.SetUnixFileMode(path, mode);
    }

    private static LinkOptions Parse(string[] args)
    {
        string? rid = null;
        string? template = null;
        var positional = new List<string>();
        for (int i = 1; i < args.Length; i++)
        {
            string argument = args[i];
            if (argument is "--rid" or "--template")
            {
                if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException($"Link option {argument} requires a value.");
                string value = args[++i];
                if (argument == "--rid" && rid is null)
                    rid = value.ToLowerInvariant();
                else if (argument == "--template" && template is null)
                    template = value;
                else throw new ArgumentException($"Link option {argument} was supplied more than once.");
            }
            else if (argument.StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"Unknown link option '{argument}'.");
            else positional.Add(argument);
        }
        if (positional.Count is not (1 or 2))
            throw new ArgumentException("Usage: geobasic link <program.blc> [output] [--rid RID] [--template PATH]");
        return new LinkOptions(positional[0], positional.Count == 2 ? positional[1] : null, rid, template);
    }

    private sealed record LinkOptions(string Input, string? Output, string? Rid, string? Template);
}
