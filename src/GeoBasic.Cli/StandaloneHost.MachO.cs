using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace GeoBasic.Cli;

internal sealed partial class StandaloneHost
{
    // A .NET single-file Mac launcher is a thin MH_EXECUTE. Its bundle extends
    // the string table in __LINKEDIT. A signature, if present, comes last.
    private static NativeImage ReadMachImage(Stream stream)
    {
        const uint Segment64 = 0x19, Symtab = 2, CodeSignature = 0x1d;
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        stream.Position = 4;
        string rid = reader.ReadUInt32() switch
        {
            0x01000007 => "osx-x64",
            0x0100000c => "osx-arm64",
            _ => throw InvalidHost("Unsupported macOS executable architecture.")
        };
        reader.ReadUInt32(); // CPU subtype
        if (reader.ReadUInt32() != 2)
            throw InvalidHost("The Mach-O template is not an executable.");
        uint count = reader.ReadUInt32(), size = reader.ReadUInt32();
        if (count is 0 or > 4096 || size > MaxAppHostPrefix || !Within(32, size, stream.Length))
            throw InvalidHost("Malformed Mach-O load command table.");
        long position = 32, commandsEnd = 32L + size, unsignedEnd = stream.Length;
        long linkEdit = -1, symbols = -1, signature = -1, firstSection = -1;
        long fileOffset = 0, strings = 0, stringsEnd = 0;
        for (int i = 0; i < count; i++)
        {
            if (!Within(position, 8, commandsEnd))
                throw InvalidHost("Missing Mach-O load command.");
            stream.Position = position;
            uint command = reader.ReadUInt32(), length = reader.ReadUInt32();
            if (length < 8 || length % 8 != 0 || !Within(position, length, commandsEnd))
                throw InvalidHost("Malformed Mach-O load command.");
            switch (command)
            {
                case Segment64:
                    if (length < 72)
                        throw InvalidHost("Truncated Mach-O segment.");
                    string name = Encoding.ASCII.GetString(reader.ReadBytes(16)).TrimEnd('\0');
                    stream.Position = position + 40;
                    long start = reader.ReadInt64(), bytes = reader.ReadInt64();
                    if (!Within(start, bytes, stream.Length))
                        throw InvalidHost("Invalid Mach-O segment range.");
                    stream.Position = position + 64;
                    uint sections = reader.ReadUInt32();
                    if (72L + sections * 80L != length)
                        throw InvalidHost("Malformed Mach-O section table.");
                    if (name == "__TEXT")
                    {
                        if (firstSection >= 0 || start != 0 || sections == 0)
                            throw InvalidHost("Invalid Mach-O text segment.");
                        stream.Position = position + 72 + 48;
                        firstSection = reader.ReadUInt32();
                        if (firstSection < commandsEnd || firstSection > bytes)
                            throw InvalidHost("Invalid Mach-O text section.");
                    }
                    if (name == "__LINKEDIT")
                    {
                        if (linkEdit >= 0 || start < commandsEnd || start + bytes != stream.Length)
                            throw InvalidHost("Invalid Mach-O link-edit segment.");
                        linkEdit = position;
                        fileOffset = start;
                    }
                    break;
                case Symtab:
                    if (symbols >= 0 || length != 24)
                        throw InvalidHost("Invalid Mach-O symbol table command.");
                    symbols = position;
                    stream.Position = position + 16;
                    strings = reader.ReadUInt32();
                    stringsEnd = strings + reader.ReadUInt32();
                    break;
                case CodeSignature:
                    if (signature >= 0 || length != 16)
                        throw InvalidHost("Invalid Mach-O signature command.");
                    signature = position;
                    unsignedEnd = reader.ReadUInt32();
                    uint signatureSize = reader.ReadUInt32();
                    if (unsignedEnd % 16 != 0 || signatureSize < 12 || unsignedEnd + signatureSize != stream.Length)
                        throw InvalidHost("Invalid Mach-O signature range.");
                    break;
            }
            position += length;
        }
        if (position != commandsEnd || linkEdit < 0 || symbols < 0 || firstSection < 0 ||
            strings < fileOffset || stringsEnd > unsignedEnd || unsignedEnd - stringsEnd > 15)
            throw InvalidHost("Unsupported Mach-O bundle layout.");
        if (signature < 0 && firstSection - commandsEnd < 16)
            throw InvalidHost("No room for a Mach-O signature command.");
        var mach = new MachLayout(linkEdit, fileOffset, symbols, strings, signature, count, size);
        return new NativeImage(rid, unsignedEnd, -1, -1, mach);
    }

    private sealed record MachLayout(long LinkEdit, long FileOffset, long Symbols, long Strings,
        long Signature, uint CommandCount, uint CommandSize)
    {
        // Use the same ad hoc format as the .NET SDK on every build host.
        // Apple XNU osfmk/kern/cs_blobs.h defines the big-endian SuperBlob
        // and CodeDirectory structures. No publisher identity is carried over.
        internal void Sign(Stream file)
        {
            const int PageSize = 4096, HeaderSize = 36, DirectorySize = 88;
            const int HashSize = SHA256.HashSizeInBytes;
            ReadOnlySpan<byte> identifier = "geobasic.linked\0"u8;
            long payloadEnd = file.Length;
            long limit = (payloadEnd + 15) & ~15L;
            if (limit > uint.MaxValue)
                throw new IOException("The linked program exceeds the Mach-O code signature size limit.");
            int pages = (int)((limit + PageSize - 1) / PageSize);
            int hashes = DirectorySize + identifier.Length + 2 * HashSize;
            int directoryLength = hashes + pages * HashSize;
            int requirements = HeaderSize + directoryLength;
            int signatureSize = requirements + 12 + 8;
            long linkEditSize = limit + signatureSize - FileOffset;

            // Patch every covered byte before hashing. The string table ends
            // with the GeoBasic footer, immediately before alignment padding.
            using var writer = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true);
            file.SetLength(limit);
            file.Position = Symbols + 20;
            writer.Write((uint)(payloadEnd - Strings));
            file.Position = LinkEdit + 32;
            writer.Write((linkEditSize + PageSize - 1) & -PageSize);
            file.Position = LinkEdit + 48;
            writer.Write(linkEditSize);
            if (Signature < 0)
            {
                file.Position = 16;
                writer.Write(CommandCount + 1);
                writer.Write(CommandSize + 16);
                file.Position = 32 + CommandSize;
                writer.Write(0x1d); // LC_CODE_SIGNATURE
                writer.Write(16);
            }
            else file.Position = Signature + 8;
            writer.Write((uint)limit);
            writer.Write(signatureSize);
            writer.Flush();

            var blob = new byte[signatureSize];
            void Put(int offset, uint value) => BinaryPrimitives.WriteUInt32BigEndian(blob.AsSpan(offset), value);
            Put(0, 0xfade0cc0); // CSMAGIC_EMBEDDED_SIGNATURE
            Put(4, (uint)signatureSize);
            Put(8, 3); // CodeDirectory, empty requirements set, empty CMS wrapper
            Put(16, HeaderSize);
            Put(20, 2);
            Put(24, (uint)requirements);
            Put(28, 0x10000);
            Put(32, (uint)requirements + 12);
            Put(requirements, 0xfade0c01);
            Put(requirements + 4, 12);
            Put(requirements + 12, 0xfade0b01);
            Put(requirements + 16, 8);

            Put(HeaderSize, 0xfade0c02); // CSMAGIC_CODEDIRECTORY
            Put(HeaderSize + 4, (uint)directoryLength);
            Put(HeaderSize + 8, 0x20400);
            Put(HeaderSize + 12, 2); // CS_ADHOC
            Put(HeaderSize + 16, (uint)hashes);
            Put(HeaderSize + 20, DirectorySize);
            Put(HeaderSize + 24, 2); // special slots -2 requirements, -1 absent Info.plist
            Put(HeaderSize + 28, (uint)pages);
            Put(HeaderSize + 32, (uint)limit);
            Put(HeaderSize + 36, 0x2002000c); // 32-byte SHA-256, platform 0, 2^12 byte pages
            Put(HeaderSize + 76, (uint)limit); // execSegLimit, low word
            Put(HeaderSize + 84, 1); // CS_EXECSEG_MAIN_BINARY
            identifier.CopyTo(blob.AsSpan(HeaderSize + DirectorySize));
            int firstHash = HeaderSize + hashes;
            SHA256.HashData(blob.AsSpan(requirements, 12), blob.AsSpan(firstHash - 2 * HashSize, HashSize));
            file.Position = 0;
            Span<byte> page = stackalloc byte[PageSize];
            for (int i = 0; i < pages; i++)
            {
                var block = page[..(int)Math.Min(PageSize, limit - file.Position)];
                file.ReadExactly(block);
                SHA256.HashData(block, blob.AsSpan(firstHash + i * HashSize, HashSize));
            }
            file.Write(blob);
        }
    }
}
