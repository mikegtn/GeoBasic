using System.Net.Http.Headers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GeoBasic.Core;

/// <summary>An immutable, bounded binary payload with its media type.</summary>
internal sealed class BasicBinaryData
{
    internal const int MaxBytes = BytecodeFile.MaxFileLength;
    internal const string SizeLimitMessage = "BinaryData is limited to 256 MiB.";
    private const int MaxMediaBytes = 64 * 1024 * 1024;
    private const string DefaultMimeType = "application/octet-stream";
    private readonly ReadOnlyMemory<byte> bytes;

    private BasicBinaryData(ReadOnlyMemory<byte> bytes, string mimeType, SourceSpan span)
    {
        this.bytes = bytes;
        if (mimeType == DefaultMimeType)
        {
            MimeType = DefaultMimeType;
        }
        else
        {
            if (mimeType.Length > 1024 || mimeType.Any(char.IsControl) ||
                !MediaTypeHeaderValue.TryParse(mimeType, out var mediaType))
                throw new BasicException(span, "BinaryData requires a valid MIME type.");
            MimeType = mediaType.ToString();
        }
    }

    internal string MimeType { get; }
    internal ReadOnlyMemory<byte> Bytes => bytes;
    internal long Length => bytes.Length;
    internal string Base64 => Convert.ToBase64String(bytes.Span);

    internal static BasicBinaryData FromOwnedBytes(byte[] ownedBytes, SourceSpan span)
    {
        if (ownedBytes.Length > MaxBytes)
            throw new BasicException(span, SizeLimitMessage);
        return new BasicBinaryData(ownedBytes, DefaultMimeType, span);
    }

    /// <summary>Wraps a received payload. A missing or invalid media type becomes the default.</summary>
    internal static BasicBinaryData FromResponse(byte[] ownedBytes, string? mimeType, SourceSpan span)
    {
        if (ownedBytes.Length > MaxBytes)
            throw new BasicException(span, SizeLimitMessage);
        bool valid = mimeType?.Length <= 1024 && MediaTypeHeaderValue.TryParse(mimeType, out _);
        return new BasicBinaryData(ownedBytes, valid ? mimeType! : DefaultMimeType, span);
    }

    internal static BasicBinaryData Concatenate(BasicArray parts, SourceSpan span)
    {
        // Capture each reference once before measuring and copying. The array's
        // elements may change, but the referenced binary payloads are immutable.
        var payloads = new ReadOnlyMemory<byte>[(int)parts.Length];
        int total = 0;
        int index = 0;
        foreach (object? value in parts.Values)
        {
            var part = value as BasicBinaryData ??
                throw new BasicException(span, "BinaryConcat cannot concatenate a Nothing element.");
            if (part.bytes.Length > MaxBytes - total)
                throw new BasicException(span, SizeLimitMessage);
            payloads[index++] = part.bytes;
            total += part.bytes.Length;
        }

        byte[] result = new byte[total];
        int offset = 0;
        foreach (var payload in payloads)
        {
            payload.CopyTo(result.AsMemory(offset));
            offset += payload.Length;
        }
        return FromOwnedBytes(result, span);
    }

    internal BasicBinaryData Sha256(SourceSpan span) => FromOwnedBytes(SHA256.HashData(bytes.Span), span);

    internal bool ContentEquals(BasicBinaryData other) => bytes.Span.SequenceEqual(other.bytes.Span);

    private ReadOnlyMemory<byte> Range(long offset, long length, SourceSpan span)
    {
        if (offset < 0 || length < 0 || offset > bytes.Length || length > bytes.Length - offset)
            throw new BasicException(span, "Binary data range is outside the payload.");
        return bytes.Slice((int)offset, (int)length);
    }

    internal long ByteAt(long offset, SourceSpan span) => Range(offset, 1, span).Span[0];
    internal long Int32At(long offset, SourceSpan span) => BinaryPrimitives.ReadInt32LittleEndian(Range(offset, 4, span).Span);
    // Immutable payloads allow a slice to share its parent's storage safely.
    internal BasicBinaryData Slice(long offset, long length, SourceSpan span) => new(Range(offset, length, span), DefaultMimeType, span);
    internal string Utf8Text(SourceSpan span)
    {
        try { return new UTF8Encoding(false, true).GetString(bytes.Span); }
        catch (DecoderFallbackException) { throw new BasicException(span, "Binary data is not valid UTF-8."); }
    }

    internal static BasicBinaryData Decode(string base64, string mimeType, SourceSpan span) =>
        Decode(base64, mimeType, MaxBytes, SizeLimitMessage, span);

    private static BasicBinaryData Decode(string base64, string mimeType, int limit, string sizeLimitMessage, SourceSpan span)
    {
        if (base64.Length > 4L * ((limit + 2L) / 3L))
            throw new BasicException(span, sizeLimitMessage);
        byte[] data;
        try { data = Convert.FromBase64String(base64); }
        catch (FormatException) { throw new BasicException(span, "BinaryData requires valid Base64 data."); }
        if (data.Length > limit)
            throw new BasicException(span, sizeLimitMessage);
        return new BasicBinaryData(data, mimeType, span);
    }

    internal static BasicBinaryData Read(string path, string? mimeType, SourceSpan span)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        long length = input.Length;
        if (length > MaxBytes)
            throw new BasicException(span, "BinaryData files are limited to 256 MiB.");
        var data = new byte[(int)length];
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
                output.Write(bytes.Span);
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

#if !GEOBASIC_BROWSER
    internal BasicUiCanvas ToCanvas(SourceSpan span)
    {
        // Resources may omit their MIME type. Let the bounded raster decoder
        // identify the format in that case.
        if (!MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) &&
            !MimeType.Equals(DefaultMimeType, StringComparison.OrdinalIgnoreCase))
            throw new BasicException(span, "BinaryData does not describe an image.");
        if (bytes.Length > MaxMediaBytes)
            throw new BasicException(span, "Canvas images must be non-empty and at most 64 MiB.");
        var canvas = new BasicUiCanvas(1, 1, span);
        try
        {
            // Retain the existing no-copy path for complete byte arrays. A slice
            // passes only its bounded range to the raster decoder.
            var data = MemoryMarshal.TryGetArray(bytes, out var segment) && segment.Array is { } array &&
                segment.Offset == 0 && segment.Count == array.Length ? array : bytes.ToArray();
            canvas.LoadBinary(data, span);
            return canvas;
        }
        catch
        {
            canvas.Dispose();
            throw;
        }
    }
#endif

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
        return Decode(content.Data.GetString()!, mimeType, MaxMediaBytes, "MCP binary media is limited to 64 MiB.", span);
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
