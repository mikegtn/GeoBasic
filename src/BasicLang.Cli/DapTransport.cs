using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BasicLang.Cli;

/// <summary>Debug Adapter Protocol messages over binary standard I/O.</summary>
internal sealed class DapTransport(Stream input, Stream output)
{
    private readonly object sendLock = new();
    private int sequence;
    private const int MaxMessageBytes = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public JsonDocument? Read()
    {
        int? length = null;
        int headerBytes = 0;
        var line = new StringBuilder();
        while (true)
        {
            int next = input.ReadByte();
            if (next < 0)
            {
                if (headerBytes == 0)
                    return null;
                throw new EndOfStreamException("Incomplete DAP header.");
            }
            if (++headerBytes > 8192)
                throw new InvalidDataException("DAP header exceeds 8192 bytes.");

            if (next == '\r')
                continue;
            if (next != '\n')
            {
                line.Append((char)next);
                continue;
            }
            if (line.Length == 0)
                break;
            string header = line.ToString();
            int colon = header.IndexOf(':');
            if (colon < 0)
                throw new InvalidDataException("Invalid DAP header.");
            if (header[..colon].Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                if (length.HasValue || !int.TryParse(header[(colon + 1)..].Trim(),
                    NumberStyles.None, CultureInfo.InvariantCulture, out int size) ||
                    size <= 0 || size > MaxMessageBytes)
                    throw new InvalidDataException("Invalid DAP Content-Length.");
                length = size;
            }
            line.Clear();
        }
        if (!length.HasValue)
            throw new InvalidDataException("Missing DAP Content-Length.");
        var body = new byte[length.Value];
        input.ReadExactly(body);
        return JsonDocument.Parse(body);
    }

    public void Response(int requestSequence, string command, object? body = null)
        => Send(seq => new { seq, type = "response", request_seq = requestSequence,
            success = true, command, body });

    public void Error(int requestSequence, string command, string message)
        => Send(seq => new { seq, type = "response", request_seq = requestSequence,
            success = false, command, message });

    public void Event(string name, object? body = null)
        => Send(seq => new { seq, type = "event", @event = name, body });

    private void Send(Func<int, object> buildMessage)
    {
        lock (sendLock)
        {
            byte[] body = JsonSerializer.SerializeToUtf8Bytes(buildMessage(++sequence), SerializerOptions);
            byte[] header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
            output.Write(header);
            output.Write(body);
            output.Flush();
        }
    }
}
