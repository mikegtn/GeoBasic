using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using GeoBasic.Core;

namespace GeoBasic.Cli;

/// <summary>
/// A self-contained .NET host. Its bundle manifest determines the end of the
/// unmodified executable, where GeoBasic stores the linked program.
/// </summary>
internal sealed partial class StandaloneHost
{
    // .NET apphost's bundle marker. The preceding Int64 is the manifest offset.
    private static readonly byte[] BundleSignature = Convert.FromHexString(
        "8B1202B96A612038727B930214D7A03213F5B9E6EFAE3318EE3B2DCE24B36AAE");
    private const int MaxAppHostPrefix = 64 * 1024 * 1024;
    private const int MaxAssemblyLength = 32 * 1024 * 1024;
    private readonly long certificateDirectoryOffset;
    private readonly long peChecksumOffset;
    private readonly MachLayout? mach;
    private readonly Dictionary<string, BundleFile> files;

    internal string Rid { get; }
    internal long ManifestEnd { get; }
    // Authenticode and Mach-O signatures follow the payload and alignment padding.
    internal long UnsignedEnd { get; }

    private StandaloneHost(long manifestEnd, NativeImage image, Dictionary<string, BundleFile> files)
    {
        Rid = image.Rid;
        ManifestEnd = manifestEnd;
        UnsignedEnd = image.UnsignedEnd;
        certificateDirectoryOffset = image.CertificateDirectoryOffset;
        peChecksumOffset = image.PeChecksumOffset;
        mach = image.Mach;
        this.files = files;
    }

    internal static StandaloneHost Read(Stream stream)
    {
        var image = ReadNativeImage(stream);
        long manifestOffset = FindManifestOffset(stream, image.UnsignedEnd);
        stream.Position = manifestOffset;

        // .NET 6+ bundle format includes the compressed size of every file.
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        uint major = reader.ReadUInt32();
        uint minor = reader.ReadUInt32();
        int count = reader.ReadInt32();
        if (major != 6 || minor != 0 || count <= 0 || count > 10000)
            throw InvalidHost("Unsupported .NET single-file bundle format.");
        ReadString(reader, 128); // bundle identifier
        ReadManifestLocation(reader, manifestOffset); // deps.json
        ReadManifestLocation(reader, manifestOffset); // runtimeconfig.json
        reader.ReadUInt64(); // bundle flags
        var files = new Dictionary<string, BundleFile>(StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            long offset = reader.ReadInt64();
            long size = reader.ReadInt64();
            long compressedSize = reader.ReadInt64();
            reader.ReadByte(); // bundle file type
            string name = ReadString(reader, 4096);
            if (size < 0 || compressedSize < 0 || !Within(offset, compressedSize == 0 ? size : compressedSize, manifestOffset) ||
                stream.Position > image.UnsignedEnd || !files.TryAdd(name, new BundleFile(offset, size, compressedSize)))
                throw InvalidHost("The .NET bundle manifest is invalid.");
        }
        return new StandaloneHost(stream.Position, image, files);
    }

    internal void ValidateTemplate(Stream stream, string requestedRid)
    {
        if (!Rid.Equals(requestedRid, StringComparison.OrdinalIgnoreCase))
            throw InvalidHost($"The template targets {Rid}; requested target is {requestedRid}.");
        if (!HasPlainTail(stream, ManifestEnd))
            throw InvalidHost("The template already contains data after its .NET bundle. Use an unlinked GeoBasic executable.");

        // Modern self-contained apphosts can contain CoreCLR directly in the
        // native image. CoreLib must be in the bundle in either case.
        string extension = mach is not null ? ".dylib" : Rid.StartsWith("win-", StringComparison.Ordinal) ? ".dll" : ".so";
        string sqlite = extension == ".dll" ? "e_sqlite3.dll" : "libe_sqlite3" + extension;
        if (!files.ContainsKey("System.Private.CoreLib.dll") ||
            !HasFile(sqlite) || !HasFile("libSkiaSharp" + extension))
            throw InvalidHost("The GeoBasic template must be self-contained and embed the native runtime libraries.");
        // A release contains two command variants with the same runtime and
        // linker contract. Validate the bundle's actual, unambiguous CLI identity.
        bool selfHosted = files.ContainsKey("geobasic.dll");
        bool reference = files.ContainsKey("geobasic-cs.dll");
        if (selfHosted == reference)
            throw InvalidHost("The GeoBasic template must contain exactly one of geobasic.dll or geobasic-cs.dll.");
        string commandAssembly = selfHosted ? "geobasic.dll" : "geobasic-cs.dll";
        CheckAssembly(stream, commandAssembly, typeof(StandaloneHost).Assembly.GetName().Version!,
            "GeoBasic.Cli", "StandaloneLinker", requireMachLoader: mach is not null);
        CheckAssembly(stream, "GeoBasic.Core.dll", typeof(BasicEngine).Assembly.GetName().Version!, "GeoBasic.Core", "BasicEngine");
    }

    internal bool HasPlainTail(Stream stream, long offset)
    {
        // Authenticode uses 8-byte alignment and Mach-O uses 16.
        long remaining = UnsignedEnd - offset;
        if (remaining < 0 || remaining > (mach is null ? 7 : 15)) return false;
        stream.Position = offset;
        for (long i = 0; i < remaining; i++)
            if (stream.ReadByte() != 0) return false;
        return true;
    }

    internal void CopyTemplate(Stream source, Stream output)
    {
        source.Position = 0;
        var buffer = new byte[256 * 1024];
        long remaining = ManifestEnd;
        while (remaining > 0)
        {
            int count = (int)Math.Min(remaining, buffer.Length);
            source.ReadExactly(buffer.AsSpan(0, count));
            output.Write(buffer.AsSpan(0, count));
            remaining -= count;
        }

        // Modifying a PE invalidates any existing Authenticode signature.
        // Exclude the original certificate and clear its directory entry
        // and checksum so a distributor may sign the final executable.
        if (certificateDirectoryOffset >= 0)
        {
            output.Position = certificateDirectoryOffset;
            output.Write(new byte[8]);
            output.Position = peChecksumOffset;
            output.Write(new byte[4]);
        }
        output.Position = ManifestEnd;
    }

    internal void FinishImage(Stream output) => mach?.Sign(output);

    private bool HasFile(string name) =>
        files.Keys.Any(path => path.Split('/')[^1] == name);

    private static long FindManifestOffset(Stream stream, long unsignedEnd)
    {
        // Self-contained modern apphosts include a sizeable native runtime.
        // Scan a bounded prefix incrementally, retaining enough overlap to
        // recognise a marker and its preceding offset across chunk boundaries.
        int overlap = BundleSignature.Length + sizeof(long) - 1;
        var buffer = new byte[256 * 1024 + overlap];
        int carried = 0;
        long limit = Math.Min(MaxAppHostPrefix, unsignedEnd);
        stream.Position = 0;
        while (stream.Position < limit)
        {
            long chunkOffset = stream.Position - carried;
            int count = (int)Math.Min(limit - stream.Position, buffer.Length - carried);
            stream.ReadExactly(buffer.AsSpan(carried, count));
            int total = carried + count;
            var data = buffer.AsSpan(0, total);
            int marker = data.IndexOf(BundleSignature);
            if (marker >= sizeof(long))
            {
                long manifest = BinaryPrimitives.ReadInt64LittleEndian(data.Slice(marker - sizeof(long)));
                if (manifest <= chunkOffset + marker + BundleSignature.Length || manifest >= unsignedEnd)
                    throw InvalidHost("The .NET apphost has no embedded bundle.");
                return manifest;
            }
            carried = Math.Min(overlap, total);
            data[^carried..].CopyTo(buffer);
        }
        throw InvalidHost("The file is not a .NET single-file executable.");
    }

    private void CheckAssembly(Stream stream, string name, Version expectedVersion, string typeNamespace,
        string typeName, bool requireMachLoader = false)
    {
        if (!files.TryGetValue(name, out var file) || file.Size <= 0 || file.Size > MaxAssemblyLength ||
            file.CompressedSize > MaxAssemblyLength)
            throw InvalidHost($"The GeoBasic template is missing {name}.");
        stream.Position = file.Offset;
        var assembly = new byte[(int)file.Size];
        if (file.CompressedSize == 0)
            stream.ReadExactly(assembly);
        else
        {
            var compressed = new byte[(int)file.CompressedSize];
            stream.ReadExactly(compressed);
            using var source = new MemoryStream(compressed, writable: false);
            using var decoder = new DeflateStream(source, CompressionMode.Decompress);
            decoder.ReadExactly(assembly);
            if (decoder.ReadByte() >= 0)
                throw InvalidHost($"The template assembly {name} exceeds its recorded size.");
        }
        using var pe = new PEReader(new MemoryStream(assembly, writable: false));
        if (!pe.HasMetadata)
            throw InvalidHost($"The template assembly {name} is invalid.");
        MetadataReader metadata = pe.GetMetadataReader();
        if (!metadata.IsAssembly)
            throw InvalidHost($"The template assembly {name} is invalid.");
        var definition = metadata.GetAssemblyDefinition();
        bool expectedType = metadata.TypeDefinitions.Any(handle =>
        {
            var type = metadata.GetTypeDefinition(handle);
            return metadata.StringComparer.Equals(type.Namespace, typeNamespace) &&
                   metadata.StringComparer.Equals(type.Name, typeName);
        });
        if (!metadata.StringComparer.Equals(definition.Name, Path.GetFileNameWithoutExtension(name)) ||
            definition.Version != expectedVersion || !expectedType)
            throw InvalidHost($"The template assembly {name} must match GeoBasic version {expectedVersion}.");
        // Earlier development builds share the same assembly version. A Mac
        // cross-publish of one of those builds would open the CLI on launch.
        if (requireMachLoader && !metadata.TypeDefinitions.Any(handle =>
        {
            var type = metadata.GetTypeDefinition(handle);
            return metadata.StringComparer.Equals(type.Namespace, typeNamespace) &&
                   metadata.StringComparer.Equals(type.Name, nameof(StandaloneHost)) &&
                   type.GetMethods().Any(method => metadata.StringComparer.Equals(
                       metadata.GetMethodDefinition(method).Name, nameof(ReadMachImage)));
        }))
            throw InvalidHost("The template predates macOS standalone program support.");
    }

    private static void ReadManifestLocation(BinaryReader reader, long manifestOffset)
    {
        long offset = reader.ReadInt64();
        long size = reader.ReadInt64();
        if (!Within(offset, size, manifestOffset))
            throw InvalidHost("The .NET bundle manifest contains an invalid configuration location.");
    }

    private static string ReadString(BinaryReader reader, int maximumLength)
    {
        int length = reader.Read7BitEncodedInt();
        if (length < 0 || length > maximumLength)
            throw InvalidHost("The .NET bundle manifest contains an invalid name.");
        var bytes = new byte[length];
        reader.BaseStream.ReadExactly(bytes);
        return Encoding.UTF8.GetString(bytes);
    }

    private static bool Within(long offset, long length, long end) =>
        offset >= 0 && length >= 0 && offset <= end && length <= end - offset;

    private static InvalidDataException InvalidHost(string message) => new(message);

    private sealed record NativeImage(string Rid, long UnsignedEnd, long CertificateDirectoryOffset,
        long PeChecksumOffset, MachLayout? Mach = null);
    private sealed record BundleFile(long Offset, long Size, long CompressedSize);
}
