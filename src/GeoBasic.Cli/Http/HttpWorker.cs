using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using GeoBasic.Core;

namespace GeoBasic.Cli;

// The two ends of a private, length-prefixed pipe. A BASIC program never sees the
// pipe and cannot consume another request or print a second protocol message.
internal static class HttpWorker
{
    internal const string Command = "--http-worker";
    internal const int MaximumFrame = 1024 * 1024; // Includes JSON escaping of the 64 KiB request and headers.
    private const int MaximumOutput = 256 * 1024;
    internal enum Kind : byte { Data, Retire, Error }

    internal static async Task WriteAsync(Stream pipe, byte[] data, Kind kind = Kind.Data)
    {
        byte[] header = new byte[5];
        header[0] = (byte)kind;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(1), data.Length);
        await pipe.WriteAsync(header);
        await pipe.WriteAsync(data);
        await pipe.FlushAsync();
    }

    internal static async Task<(Kind Kind, byte[] Data)> ReadAsync(Stream pipe, int limit = MaximumFrame)
    {
        byte[] header = new byte[5];
        await pipe.ReadExactlyAsync(header);
        int size = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(1));
        if (size < 0 || size > limit || header[0] > (byte)Kind.Error)
            throw new IOException("Invalid HTTP worker message.");
        byte[] data = new byte[size];
        await pipe.ReadExactlyAsync(data);
        return ((Kind)header[0], data);
    }

    internal static async Task<int> RunAsync(string program, int parentId)
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        Console.SetIn(TextReader.Null);
        Console.SetOut(TextWriter.Null);
        Console.SetError(TextWriter.Null);

        // EOF handles an idle worker. Also stop a busy worker if the host is terminated abruptly.
        using var parent = Process.GetProcessById(parentId);
        parent.Exited += (_, _) => Environment.Exit(0);
        parent.EnableRaisingEvents = true;
        try
        {
            var image = await ReadAsync(input, BasicEngine.MaxCompiledProgramLength);
            var executable = BasicEngine.PrepareCompiledProgram(image.Data, program);
            while (true)
            {
                var request = await ReadAsync(input);
                using var reader = new StringReader(Encoding.UTF8.GetString(request.Data) + "\n");
                using var writer = new BoundedOutput();
                var command = new BasicCommand();
                bool canReuse = executable.Run(writer, reader, command);
                if (command.ExitCode != 0)
                    throw new InvalidOperationException($"The application exited with code {command.ExitCode}.");
                await WriteAsync(output, writer.Result(), canReuse ? Kind.Data : Kind.Retire);
                if (!canReuse)
                    return 0;
            }
        }
        catch (EndOfStreamException)
        {
            return 0;
        }
        catch (Exception error) when (error is BasicException or InvalidOperationException or IOException or ArgumentException)
        {
            var message = error is BasicException ex
                ? $"{ex.Span.SourceName ?? program}:{ex.Span.Line}:{ex.Span.Column}: error: {ex.Message}"
                : error.Message;
            await WriteAsync(output, Encoding.UTF8.GetBytes(message[..Math.Min(message.Length, 4096)]), Kind.Error);
            return 1;
        }
    }

    private sealed class BoundedOutput : TextWriter
    {
        private readonly StringBuilder text = new();
        private bool overflow;
        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            CheckSize(1);
            text.Append(value);
        }

        public override void Write(string? value)
        {
            CheckSize(value?.Length ?? 0);
            text.Append(value);
        }

        private void CheckSize(int length)
        {
            if (overflow || length > MaximumOutput - text.Length)
            {
                overflow = true;
                throw new IOException("Handler output exceeded its limit.");
            }
        }

        public byte[] Result()
        {
            CheckSize(0);
            return Encoding.UTF8.GetBytes(text.ToString());
        }
    }
}
