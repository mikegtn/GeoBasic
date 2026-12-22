using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace GeoBasic.Core;

// The collectible CLR assemblies can call this small public runtime surface.
// Only verified native entry adapters construct contexts.
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ClrClassFaultContext
{
    private readonly IReadOnlyList<SourceSpan> locations;

    internal ClrClassFaultContext(IReadOnlyList<SourceSpan> locations) => this.locations = locations;

    public int Location = -1;

    internal SourceSpan LookupSpan() => locations[Location];

    public BasicException NullMember(int spanIndex) =>
        new(locations[spanIndex], "Cannot access a member of Nothing.");

    public BasicException NullIndex(int spanIndex) =>
        new(locations[spanIndex], "Cannot index Nothing.");

    public BasicException NullIteration(int spanIndex) =>
        new(locations[spanIndex], "Cannot iterate Nothing.");

    public BasicException ZeroStep(int spanIndex) =>
        new(locations[spanIndex], "For Step cannot be zero.");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int CheckArrayIndex(Array array, long index, int spanIndex)
    {
        if (index < 0 || index >= array.LongLength)
            throw new BasicException(locations[spanIndex], $"Array index {index} is out of bounds for length {array.LongLength}.");
        return (int)index;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int CheckArrayLength(long length, int spanIndex)
    {
        if (length < 0 || length > BasicArray.MaxLength)
            throw new BasicException(locations[spanIndex], $"Array length must be between 0 and {BasicArray.MaxLength}.");
        return (int)length;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Divide(double dividend, double divisor) => divisor == 0
        ? throw new DivideByZeroException()
        : dividend / divisor;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Remainder(long dividend, long divisor) => divisor == -1 ? 0L : dividend % divisor;
}
