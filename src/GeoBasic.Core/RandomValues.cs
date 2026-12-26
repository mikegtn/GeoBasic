using System.Buffers.Binary;
using System.Security.Cryptography;

namespace GeoBasic.Core;

/// <summary>Random values from the operating system's secure generator, so that all of them suit keys and passwords.</summary>
internal static class RandomValues
{
    internal static long Integer(long minimum, long maximum, SourceSpan span)
    {
        if (minimum > maximum)
            throw new BasicException(span, "RandomInteger expects a minimum that is not greater than the maximum.");
        ulong largest = unchecked((ulong)maximum - (ulong)minimum);
        ulong offset = NextBits();
        if (largest != ulong.MaxValue)
        {
            // Discard the values above the last complete range, which would make the low results more likely.
            ulong count = largest + 1;
            ulong surplus = (ulong.MaxValue % count + 1) % count;
            while (offset > ulong.MaxValue - surplus)
                offset = NextBits();
            offset %= count;
        }
        return unchecked((long)((ulong)minimum + offset));
    }

    // A Double holds 53 significant bits, so the result is below 1.
    internal static double Double() => (NextBits() >> 11) * (1.0 / (1UL << 53));

    internal static BasicBinaryData Bytes(long count, SourceSpan span)
    {
        if (count is < 0 or > BasicBinaryData.MaxBytes)
            throw new BasicException(span, $"RandomBytes expects a count between 0 and {BasicBinaryData.MaxBytes}.");
        return BasicBinaryData.FromOwnedBytes(RandomNumberGenerator.GetBytes((int)count), span);
    }

    private static ulong NextBits()
    {
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        RandomNumberGenerator.Fill(bytes);
        return BinaryPrimitives.ReadUInt64LittleEndian(bytes);
    }
}
