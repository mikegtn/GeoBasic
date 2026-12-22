namespace GeoBasic.Core;

internal sealed partial class NativeBlockContext
{
    public VmValue ReadLiteralField(Interpreter.ObjectInstance? receiver, int slot, int receiverSpan) =>
        RequireObject(receiver, receiverSpan).ReadFieldVm(slot);

    public long ReadLiteralIntegerField(Interpreter.ObjectInstance? receiver, int slot, int receiverSpan) =>
        RequireObject(receiver, receiverSpan).ReadPrimitiveFieldBits(slot);

    public bool ReadLiteralBooleanField(Interpreter.ObjectInstance? receiver, int slot, int receiverSpan) =>
        RequireObject(receiver, receiverSpan).ReadPrimitiveFieldBits(slot) != 0;

    public double ReadLiteralDoubleField(Interpreter.ObjectInstance? receiver, int slot, int receiverSpan) =>
        BitConverter.Int64BitsToDouble(RequireObject(receiver, receiverSpan).ReadPrimitiveFieldBits(slot));

    public static void WriteLiteralField(Interpreter.ObjectInstance receiver, int slot, VmValue value) =>
        receiver.AssignFieldVm(slot, value);

    public static void WriteLiteralIntegerField(Interpreter.ObjectInstance receiver, int slot, long value) =>
        receiver.WritePrimitiveFieldBits(slot, value);

    public static void WriteLiteralBooleanField(Interpreter.ObjectInstance receiver, int slot, bool value) =>
        receiver.WritePrimitiveFieldBits(slot, value ? 1L : 0L);

    public static void WriteLiteralDoubleField(Interpreter.ObjectInstance receiver, int slot, double value) =>
        receiver.WritePrimitiveFieldBits(slot, BitConverter.DoubleToInt64Bits(value));
}

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        // Prove the exact index against every possible concrete receiver in
        // this verified program. A computed or abstract property, a differently
        // placed override or an ambiguous interface implementation prevents
        // this optimization and retains ordinary prepared-member dispatch.
        internal int? ResolveLiteralFieldSlot(string staticType, string memberName, bool baseAccess, string? lexicalOwner)
        {
            if (GenericSpecializer.IsSpecialization(memberName))
                return null;
            string? startType = null;
            if (baseAccess)
            {
                if (lexicalOwner is null || !classes.TryGetValue(lexicalOwner, out var owner) ||
                    owner.BaseTypeName is not { } baseType || !baseType.Equals(staticType, StringComparison.OrdinalIgnoreCase))
                    return null;
                startType = baseType;
            }

            int? commonSlot = null;
            string? commonType = null;
            foreach (var declaration in classes.Values)
            {
                if (declaration.IsAbstract || declaration.TypeParameters is { Count: > 0 })
                    continue;
                var layout = GetObjectLayout(declaration);
                if (!layout.IsAssignableTo(staticType, interfaces) ||
                    baseAccess && !layout.IsAssignableTo(lexicalOwner!, interfaces))
                    continue;

                BoundMember member;
                try
                {
                    member = layout.FindMember(memberName, startType);
                }
                catch (InvalidOperationException)
                {
                    return null;
                }
                if (member.StorageSlot < 0 || member.Declaration.VirtualKind == VirtualKind.Abstract)
                    return null;

                var slot = layout.Storage[member.StorageSlot];
                if (!ReferenceEquals(slot.Member.Declaration, member.Declaration) ||
                    commonSlot is not null && (commonSlot != member.StorageSlot ||
                        !string.Equals(commonType, slot.TypeName, StringComparison.OrdinalIgnoreCase)))
                    return null;
                commonSlot = member.StorageSlot;
                commonType = slot.TypeName;
            }
            return commonSlot;
        }
    }
}
