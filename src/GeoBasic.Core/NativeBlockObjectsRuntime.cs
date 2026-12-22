using System.Runtime.InteropServices;

namespace GeoBasic.Core;

/// <summary>Member dispatch evaluated before its arguments or assignment value.</summary>
internal readonly record struct NativePreparedMember(Interpreter.ObjectInstance Receiver, Interpreter.BoundMember Member,
    Interpreter.Execution.BoundObjectRoutine? RoutineTarget);

internal sealed partial class NativeBlockContext
{
    private readonly record struct CachedObjectMember(Interpreter.ObjectLayout Layout, Interpreter.BoundMember Member,
        Interpreter.Execution.BoundObjectRoutine? RoutineTarget);

    private struct ObjectSite
    {
        private CachedObjectMember first;
        private CachedObjectMember second;
        internal VmValue[]? Arguments;

        internal CachedObjectMember Resolve(NativeBlockContext context, Interpreter.ObjectInstance instance,
            string name, string? startType, int span)
        {
            var layout = instance.Layout;
            // The lexical owner and member name of an emitted site are fixed. The
            // receiver layout can change between iterations of a polymorphic loop.
            if (ReferenceEquals(first.Layout, layout))
                return first;
            if (ReferenceEquals(second.Layout, layout))
                return second;
            var bound = ResolveObjectMember(instance, name, startType, context.GetLocation(span));
            var resolved = new CachedObjectMember(layout, bound, context.ObjectExecution.BindNativeObjectTarget(instance, bound));
            // Generic declarations can be expanded for an existing layout by an
            // interactive session. Never retain a generic specialization hit.
            if (GenericSpecializer.IsSpecialization(name))
                return resolved;
            second = first;
            first = resolved;
            return first;
        }
    }

    private ObjectSite[] objectSites = [];

    private ref ObjectSite GetObjectSite(int site)
    {
        if (site >= objectSites.Length)
            Array.Resize(ref objectSites, Math.Max(site + 1, Math.Max(4, objectSites.Length * 2)));
        return ref objectSites[site];
    }

    private Interpreter.Execution ObjectExecution => objectExecution ??
        throw new InvalidOperationException("Native object context requires a verified execution.");

    public Interpreter.ObjectInstance? ReadObject(int binding) => (Interpreter.ObjectInstance?)GetBinding(binding).Value;
    public void WriteObject(int binding, Interpreter.ObjectInstance? value) => GetBinding(binding).Assign(value);
    public Interpreter.ObjectInstance ReadReceiver() => objectReceiver ??
        throw new InvalidOperationException("Native object routine requires an instance receiver.");

    public Interpreter.ObjectInstance RequireObject(Interpreter.ObjectInstance? receiver, int receiverSpan) =>
        receiver ?? throw new BasicException(GetLocation(receiverSpan), "Cannot access a member of Nothing.");

    public BasicArray NewObjectArray(string elementType, long length, int span) =>
        ObjectExecution.CreateNativeObjectArray(elementType, length, GetLocation(span));

    public static Interpreter.ObjectInstance? ReadObjectArrayElement(NativeArrayAddress address) =>
        address.Array.ReadObjectAt(address.Index);

    public static void WriteObjectArrayElement(NativeArrayAddress address, Interpreter.ObjectInstance? value) =>
        address.Array.WriteObjectAt(address.Index, value);

    private static Interpreter.BoundMember ResolveObjectMember(Interpreter.ObjectInstance instance, string name,
        string? startType, SourceSpan span)
    {
        var bound = instance.FindMember(name, startType);
        if (bound.Declaration.VirtualKind == VirtualKind.Abstract)
            throw new BasicException(span, $"Cannot access abstract member '{name}'.");
        return bound;
    }

    public NativePreparedMember PrepareObjectMember(Interpreter.ObjectInstance receiver, string name, bool baseAccess, int site, int span)
    {
        var startType = baseAccess ? objectOwner!.BaseTypeName : null;
        var cached = GetObjectSite(site).Resolve(this, receiver, name, startType, span);
        return new NativePreparedMember(receiver, cached.Member, cached.RoutineTarget);
    }

    public VmValue ReadObjectMember(NativePreparedMember prepared, int span) =>
        prepared.Member.StorageSlot >= 0 ? prepared.Receiver.ReadFieldVm(prepared.Member.StorageSlot) :
        ObjectExecution.ReadNativeObjectMember(prepared, GetLocation(span));

    public void WriteObjectMember(NativePreparedMember prepared, VmValue value, int span)
    {
        if (prepared.Member.StorageSlot >= 0)
            prepared.Receiver.AssignFieldVm(prepared.Member.StorageSlot, value);
        else
            ObjectExecution.WriteNativeObjectMember(prepared, value, GetLocation(span));
    }

    public Interpreter.ObjectInstance? CastObject(Interpreter.ObjectInstance? value, string typeName, bool isTry, int span) =>
        ObjectExecution.CastNativeObject(value, typeName, isTry, GetLocation(span));

    public VmValue[] ObjectArgumentSpace(int site, int count)
    {
        if (count == 0)
            return [];
        ref var cache = ref GetObjectSite(site);
        if (cache.Arguments is not { } buffer || buffer.Length != count)
            cache.Arguments = buffer = new VmValue[count];
        return buffer;
    }

    public Interpreter.ObjectInstance NewObject(string typeName, VmValue[] arguments, int span)
    {
        try
        {
            return ObjectExecution.CreateNativeObject(typeName, arguments, GetLocation(span));
        }
        finally
        {
            Array.Clear(arguments);
        }
    }

    public Interpreter.ObjectInstance NewObjectInteger(string typeName, long argument, int span)
    {
        var value = VmValue.FromInteger(argument);
        return ObjectExecution.CreateNativeObject(typeName, MemoryMarshal.CreateReadOnlySpan(ref value, 1), GetLocation(span));
    }

    public VmValue CallObjectMethod(NativePreparedMember prepared, VmValue[] arguments, int span)
    {
        try
        {
            return ObjectExecution.CallNativeObjectMethod(prepared, arguments, GetLocation(span));
        }
        finally
        {
            Array.Clear(arguments);
        }
    }

    public VmValue CallObjectMethodInteger(NativePreparedMember prepared, long argument, int span)
    {
        var value = VmValue.FromInteger(argument);
        return ObjectExecution.CallNativeObjectMethod(prepared, MemoryMarshal.CreateReadOnlySpan(ref value, 1), GetLocation(span));
    }
}

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        internal BasicArray CreateNativeObjectArray(string elementType, long length, SourceSpan span) =>
            BasicArray.CreateObjectDefaultArray(CanonicalTypeName(elementType), length, span);

        internal ObjectInstance CreateNativeObject(string typeName, ReadOnlySpan<VmValue> arguments, SourceSpan span) =>
            (ObjectInstance)CreateInstanceVm(typeName, arguments, span);

        internal ObjectInstance? CastNativeObject(ObjectInstance? value, string typeName, bool isTry, SourceSpan span) =>
            (ObjectInstance?)CastValue(value, typeName, isTry, span);

        internal VmValue ReadNativeObjectMember(NativePreparedMember prepared, SourceSpan span) =>
            ReadBoundMemberVm(prepared.Receiver, prepared.Member, span, copy: true);

        internal void WriteNativeObjectMember(NativePreparedMember prepared, VmValue value, SourceSpan span) =>
            Store(ObjectMemberAddress(prepared.Receiver, prepared.Member, span), value.ToObject());

        internal VmValue CallNativeObjectMethod(NativePreparedMember prepared, ReadOnlySpan<VmValue> arguments, SourceSpan span) =>
            InvokeBoundObjectMethod(prepared.Receiver, prepared.Member, arguments, span, prepared.RoutineTarget);

        internal BoundObjectRoutine? BindNativeObjectTarget(ObjectInstance instance, BoundMember member) =>
            member.Declaration is RoutineDecl routine
                ? BindObjectRoutine(instance.Layout, routine, member.Owner, member.RoutineKey!) : null;
    }
}
