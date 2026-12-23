using System.Net.Http.Headers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GeoBasic.Core;

/// <summary>An immutable, bounded binary payload with its media type.</summary>
internal sealed class BasicBinaryData
{
    internal const int MaxBytes = 64 * 1024 * 1024;
    private const string DefaultMimeType = "application/octet-stream";
    private readonly byte[] bytes;

    private BasicBinaryData(byte[] ownedBytes, string mimeType, SourceSpan span)
    {
        if (mimeType.Length > 1024 || mimeType.Any(char.IsControl) ||
            !MediaTypeHeaderValue.TryParse(mimeType, out var mediaType))
            throw new BasicException(span, "BinaryData requires a valid MIME type.");
        bytes = ownedBytes;
        MimeType = mediaType.ToString();
    }

    internal string MimeType { get; }
    internal long Length => bytes.LongLength;
    internal string Base64 => Convert.ToBase64String(bytes);

    internal static BasicBinaryData FromOwnedBytes(byte[] ownedBytes, SourceSpan span)
    {
        if (ownedBytes.Length > MaxBytes)
            throw new BasicException(span, "BinaryData is limited to 64 MiB.");
        return new BasicBinaryData(ownedBytes, DefaultMimeType, span);
    }

    internal static BasicBinaryData Concatenate(BasicArray parts, SourceSpan span)
    {
        // Capture each reference once before measuring and copying. The array's
        // elements may change, but the referenced binary payloads are immutable.
        var payloads = new byte[(int)parts.Length][];
        int total = 0;
        int index = 0;
        foreach (object? value in parts.Values)
        {
            var part = value as BasicBinaryData ??
                throw new BasicException(span, "BinaryConcat cannot concatenate a Nothing element.");
            if (part.bytes.Length > MaxBytes - total)
                throw new BasicException(span, "BinaryData is limited to 64 MiB.");
            payloads[index++] = part.bytes;
            total += part.bytes.Length;
        }

        byte[] result = new byte[total];
        int offset = 0;
        foreach (byte[] payload in payloads)
        {
            payload.CopyTo(result, offset);
            offset += payload.Length;
        }
        return FromOwnedBytes(result, span);
    }

    internal BasicBinaryData Sha256(SourceSpan span) => FromOwnedBytes(SHA256.HashData(bytes), span);

    private ReadOnlySpan<byte> Range(long offset, long length, SourceSpan span)
    {
        if (offset < 0 || length < 0 || offset > bytes.LongLength || length > bytes.LongLength - offset)
            throw new BasicException(span, "Binary data range is outside the payload.");
        return bytes.AsSpan((int)offset, (int)length);
    }

    internal long ByteAt(long offset, SourceSpan span) => Range(offset, 1, span)[0];
    internal long Int32At(long offset, SourceSpan span) => BinaryPrimitives.ReadInt32LittleEndian(Range(offset, 4, span));
    internal BasicBinaryData Slice(long offset, long length, SourceSpan span) => FromOwnedBytes(Range(offset, length, span).ToArray(), span);
    internal string Utf8Text(SourceSpan span)
    {
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { throw new BasicException(span, "Binary data is not valid UTF-8."); }
    }

    internal static BasicBinaryData Decode(string base64, string mimeType, SourceSpan span)
    {
        if (base64.Length > 4L * ((MaxBytes + 2L) / 3L))
            throw new BasicException(span, "BinaryData is limited to 64 MiB.");
        byte[] data;
        try { data = Convert.FromBase64String(base64); }
        catch (FormatException) { throw new BasicException(span, "BinaryData requires valid Base64 data."); }
        if (data.Length > MaxBytes)
            throw new BasicException(span, "BinaryData is limited to 64 MiB.");
        return new BasicBinaryData(data, mimeType, span);
    }

    internal static BasicBinaryData Read(string path, string? mimeType, SourceSpan span)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > MaxBytes)
            throw new BasicException(span, "BinaryData files are limited to 64 MiB.");
        var data = new byte[(int)input.Length];
        input.ReadExactly(data);
        if (input.ReadByte() != -1)
            throw new BasicException(span, "The binary file changed while being read.");
        return new BasicBinaryData(data, mimeType ?? DefaultMimeType, span);
    }

    internal void Save(string path, SourceSpan span)
    {
        string? temporary = null;
        bool ownsTemporary = false;
        try
        {
            var fullPath = Path.GetFullPath(path);
            temporary = Path.Combine(Path.GetDirectoryName(fullPath)!, $".geobasic-binary-{Guid.NewGuid():N}.tmp");
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporary = true;
                output.Write(bytes);
            }
            File.Move(temporary, fullPath, overwrite: true);
            ownsTemporary = false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new BasicException(span, $"Unable to save BinaryData: {error.Message}");
        }
        finally
        {
            if (ownsTemporary)
                try { File.Delete(temporary!); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
        }
    }

    internal BasicUiCanvas ToCanvas(SourceSpan span)
    {
        // Resources may omit their MIME type. Let the bounded raster decoder
        // identify the format in that case.
        if (!MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) &&
            !MimeType.Equals(DefaultMimeType, StringComparison.OrdinalIgnoreCase))
            throw new BasicException(span, "BinaryData does not describe an image.");
        var canvas = new BasicUiCanvas(1, 1, span);
        try
        {
            canvas.LoadBinary(bytes, span);
            return canvas;
        }
        catch
        {
            canvas.Dispose();
            throw;
        }
    }

    internal static long CountMcpContent(JsonValue result, SourceSpan span) =>
        McpContent(result.Element, span).LongCount();

    internal static BasicBinaryData FromMcpContent(JsonValue result, long index, SourceSpan span)
    {
        CheckMcpIndex(index, span);
        using var contents = McpContent(result.Element, span).Skip((int)index).GetEnumerator();
        if (!contents.MoveNext())
            throw new BasicException(span, "MCP binary content index is out of bounds.");
        var content = contents.Current;
        if (content.Data.ValueKind != JsonValueKind.String)
            throw new BasicException(span, "MCP binary content must contain a Base64 string.");
        string mimeType = content.Mime.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? DefaultMimeType
            : content.Mime.ValueKind == JsonValueKind.String
                ? content.Mime.GetString()!
                : throw new BasicException(span, "MCP binary MIME type must be a string.");
        return Decode(content.Data.GetString()!, mimeType, span);
    }

    internal static void CheckMcpIndex(long index, SourceSpan span)
    {
        if (index < 0 || index > int.MaxValue)
            throw new BasicException(span, "MCP binary content index is out of bounds.");
    }

    private static IEnumerable<(JsonElement Data, JsonElement Mime)> McpContent(JsonElement result, SourceSpan span)
    {
        if (result.ValueKind != JsonValueKind.Object)
            throw new BasicException(span, "MCP binary extraction requires an MCP result object.");
        if (result.TryGetProperty("isError", out var isError) && isError.ValueKind == JsonValueKind.True)
            throw new BasicException(span, "MCP tool returned an error result. Use Call to inspect the full result.");

        // Tool results, resource reads and prompt messages each have their own
        // protocol content envelope. Only inspect those envelopes.
        if (result.TryGetProperty("content", out var toolContent) && toolContent.ValueKind == JsonValueKind.Array)
            foreach (var entry in toolContent.EnumerateArray())
                foreach (var binary in Block(entry))
                    yield return binary;
        if (result.TryGetProperty("contents", out var resources) && resources.ValueKind == JsonValueKind.Array)
            foreach (var entry in resources.EnumerateArray())
                foreach (var binary in Resource(entry))
                    yield return binary;
        if (result.TryGetProperty("messages", out var messages) && messages.ValueKind == JsonValueKind.Array)
            foreach (var entry in messages.EnumerateArray())
                if (entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("content", out var block))
                    foreach (var binary in Block(block))
                        yield return binary;
    }

    private static IEnumerable<(JsonElement Data, JsonElement Mime)> Block(JsonElement block)
    {
        if (block.ValueKind != JsonValueKind.Object || !block.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
            yield break;
        if (type.GetString() is "image" or "audio")
        {
            block.TryGetProperty("mimeType", out var mime);
            block.TryGetProperty("data", out var data);
            yield return (data, mime);
        }
        else if (type.GetString() == "resource" && block.TryGetProperty("resource", out var resource))
            foreach (var binary in Resource(resource))
                yield return binary;
    }

    private static IEnumerable<(JsonElement Data, JsonElement Mime)> Resource(JsonElement resource)
    {
        if (resource.ValueKind == JsonValueKind.Object && resource.TryGetProperty("blob", out var blob))
        {
            resource.TryGetProperty("mimeType", out var mime);
            yield return (blob, mime);
        }
    }

}
