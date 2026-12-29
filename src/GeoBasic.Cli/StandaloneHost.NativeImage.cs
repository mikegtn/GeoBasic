using System.Text;

namespace GeoBasic.Cli;

internal sealed partial class StandaloneHost
{
    private static NativeImage ReadNativeImage(Stream stream)
    {
        stream.Position = 0;
        Span<byte> header = stackalloc byte[4];
        stream.ReadExactly(header);
        if (header[0] == 'M' && header[1] == 'Z')
            return ReadPeImage(stream);
        if (header.SequenceEqual("\u007fELF"u8))
            return ReadElfImage(stream);
        if (System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header) == 0xfeedfacf)
            return ReadMachImage(stream);
        throw InvalidHost("The executable must be a Windows PE, Linux ELF or 64-bit macOS Mach-O image.");
    }

    private static NativeImage ReadPeImage(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        stream.Position = 0x3c;
        long peOffset = reader.ReadUInt32();
        if (!Within(peOffset, 24, stream.Length))
            throw InvalidHost("Malformed Windows executable header.");
        stream.Position = peOffset;
        if (reader.ReadUInt32() != 0x00004550)
            throw InvalidHost("Malformed Windows executable signature.");
        string architecture = reader.ReadUInt16() switch
        {
            0x014c => "x86",
            0x8664 => "x64",
            0xaa64 => "arm64",
            _ => throw InvalidHost("Unsupported Windows executable architecture.")
        };
        stream.Position = peOffset + 20;
        int optionalLength = reader.ReadUInt16();
        long optionalOffset = peOffset + 24;
        if (!Within(optionalOffset, optionalLength, stream.Length))
            throw InvalidHost("Malformed Windows executable optional header.");
        stream.Position = optionalOffset;
        int directoryBase = reader.ReadUInt16() switch
        {
            0x010b => 96,
            0x020b => 112,
            _ => throw InvalidHost("Malformed Windows executable optional header.")
        };
        if (optionalLength < directoryBase + 40)
            throw InvalidHost("The Windows executable has no complete certificate directory.");
        long certificateDirectory = optionalOffset + directoryBase + 32;
        stream.Position = certificateDirectory;
        long certificateOffset = reader.ReadUInt32();
        long certificateSize = reader.ReadUInt32();
        long unsignedEnd = stream.Length;
        if (certificateOffset != 0 || certificateSize != 0)
        {
            if (certificateSize <= 0 || certificateOffset < optionalOffset + optionalLength ||
                !Within(certificateOffset, certificateSize, stream.Length) ||
                certificateOffset + certificateSize != stream.Length)
                throw InvalidHost("Malformed or unsupported Windows executable certificate table.");
            unsignedEnd = certificateOffset;
        }
        return new NativeImage("win-" + architecture, unsignedEnd, certificateDirectory, optionalOffset + 64);
    }

    private static NativeImage ReadElfImage(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        stream.Position = 4;
        int elfClass = reader.ReadByte();
        if (elfClass is not (1 or 2) || reader.ReadByte() != 1)
            throw InvalidHost("Unsupported Linux executable format.");
        bool wide = elfClass == 2;
        stream.Position = 16;
        if (reader.ReadUInt16() is not (2 or 3))
            throw InvalidHost("The Linux template is not an executable.");
        string architecture = reader.ReadUInt16() switch
        {
            62 when wide => "x64",
            183 when wide => "arm64",
            40 when !wide => "arm",
            _ => throw InvalidHost("Unsupported Linux executable architecture.")
        };
        stream.Position = wide ? 32 : 28;
        ulong headers = wide ? reader.ReadUInt64() : reader.ReadUInt32();
        stream.Position = wide ? 54 : 42;
        int headerSize = reader.ReadUInt16();
        int headerCount = reader.ReadUInt16();
        if (headers > long.MaxValue || headerSize < (wide ? 56 : 32) || headerCount <= 0 || headerCount > 1024 ||
            !Within((long)headers, (long)headerSize * headerCount, stream.Length))
            throw InvalidHost("Malformed Linux executable program headers.");
        string qualifier = "";
        for (int i = 0; i < headerCount; i++)
        {
            long offset = (long)headers + (long)headerSize * i;
            stream.Position = offset;
            if (reader.ReadUInt32() != 3) continue; // PT_INTERP
            stream.Position = offset + (wide ? 8 : 4);
            ulong interpreterOffset = wide ? reader.ReadUInt64() : reader.ReadUInt32();
            stream.Position = offset + (wide ? 32 : 16);
            ulong interpreterSize = wide ? reader.ReadUInt64() : reader.ReadUInt32();
            if (interpreterOffset > long.MaxValue || interpreterSize is 0 or > 1024 ||
                !Within((long)interpreterOffset, (long)interpreterSize, stream.Length))
                throw InvalidHost("Malformed Linux executable interpreter.");
            stream.Position = (long)interpreterOffset;
            var path = Encoding.UTF8.GetString(reader.ReadBytes((int)interpreterSize));
            if (path.Contains("ld-musl", StringComparison.Ordinal))
                qualifier = "musl-";
            break;
        }
        return new NativeImage("linux-" + qualifier + architecture, stream.Length, -1, -1);
    }
}
