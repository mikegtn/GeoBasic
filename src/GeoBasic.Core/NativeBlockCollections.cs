using System.Reflection.Emit;

namespace GeoBasic.Core;

internal sealed partial class NativeBlock
{
    private sealed partial class Emitter
    {
        private ValueType NewCollection(NewExpr creation)
        {
            var type = ParseType(creation.TypeName);
            if (creation.Arguments.Count != 0 || !IsCollection(type))
                throw new UnsupportedBlockException();
            Generator.Emit(OpCodes.Ldarg_0);
            Generator.Emit(OpCodes.Call, ContextMethod(type == ValueType.IntegerList ? "NewIntegerList" : "NewIntegerDictionary"));
            return type;
        }

        private ValueType CollectionMember(MemberExpr member, ValueType receiver)
        {
            if (!member.Name.Equals("Count", StringComparison.OrdinalIgnoreCase) &&
                !member.Name.Equals("Length", StringComparison.OrdinalIgnoreCase))
                throw new UnsupportedBlockException();
            Generator.Emit(OpCodes.Ldc_I4, Location(member.Receiver.Span));
            Generator.Emit(OpCodes.Call, ContextMethod(receiver == ValueType.IntegerList ? "IntegerListCount" : "IntegerDictionaryCount"));
            return ValueType.Integer;
        }

        private ValueType IndexRead(IndexExpr index)
        {
            var receiver = IndexedReceiver(index);
            if (IsArray(receiver))
            {
                var element = ElementType(receiver);
                Generator.Emit(OpCodes.Call, ContextMethod("ArrayAddress"));
                Generator.Emit(OpCodes.Call, ContextMethod(ElementMethod(element, write: false)));
                return element;
            }
            Generator.Emit(OpCodes.Call, ContextMethod(receiver == ValueType.IntegerList ? "ReadIntegerListIndex" : "ReadIntegerDictionaryIndex"));
            return ValueType.Integer;
        }

        private void IndexWrite(IndexExpr index, Expr value)
        {
            var receiver = IndexedReceiver(index);
            if (IsArray(receiver))
            {
                var element = ElementType(receiver);
                Generator.Emit(OpCodes.Call, ContextMethod("ArrayAddress"));
                Convert(Expression(value), element);
                Generator.Emit(OpCodes.Call, ContextMethod(ElementMethod(element, write: true)));
                return;
            }
            // List writes capture the element and dictionary writes capture the
            // evaluated key. Both must be captured before evaluation of the RHS.
            bool list = receiver == ValueType.IntegerList;
            Generator.Emit(OpCodes.Call, ContextMethod(list ? "IntegerListAddress" : "IntegerDictionaryAddress"));
            Require(Expression(value), ValueType.Integer);
            Generator.Emit(OpCodes.Call, ContextMethod(list ? "WriteIntegerElement" : "WriteIntegerDictionaryIndex"));
        }

        private ValueType IndexedReceiver(IndexExpr index)
        {
            Generator.Emit(OpCodes.Ldarg_0);
            Generator.Emit(OpCodes.Ldarg_0);
            var receiver = Expression(index.Receiver);
            Generator.Emit(OpCodes.Ldc_I4, Location(index.Receiver.Span));
            string require = receiver switch
            {
                ValueType.IntegerList => "RequireIndexedIntegerList",
                ValueType.IntegerDictionary => "RequireIndexedIntegerDictionary",
                _ when IsArray(receiver) => "RequireArray",
                _ => throw new UnsupportedBlockException()
            };
            Generator.Emit(OpCodes.Call, ContextMethod(require));
            Require(Expression(index.Index), ValueType.Integer);
            Generator.Emit(OpCodes.Ldc_I4, Location(index.Span));
            return receiver;
        }

        private ValueType CollectionCall(CallExpr call)
        {
            if (call.Callee is not MemberExpr member || call.TypeArguments is { Count: > 0 })
                throw new UnsupportedBlockException();

            Generator.Emit(OpCodes.Ldarg_0);
            Generator.Emit(OpCodes.Ldarg_0);
            var receiver = Expression(member.Receiver);
            if (!IsCollection(receiver))
                throw new UnsupportedBlockException();
            bool list = receiver == ValueType.IntegerList;
            Generator.Emit(OpCodes.Ldc_I4, Location(member.Receiver.Span));
            Generator.Emit(OpCodes.Call, ContextMethod(list ? "RequireMemberIntegerList" : "RequireMemberIntegerDictionary"));

            var method = CollectionMethods.Decode(member.Name);
            var (target, count, result) = (list, method) switch
            {
                (true, CollectionMethod.Add or CollectionMethod.Append) => ("AddIntegerList", 1, ValueType.Nothing),
                (true, CollectionMethod.Insert) => ("InsertIntegerList", 2, ValueType.Nothing),
                (true, CollectionMethod.RemoveAt) => ("RemoveAtIntegerList", 1, ValueType.Nothing),
                (true, CollectionMethod.Remove) => ("RemoveIntegerList", 1, ValueType.Boolean),
                (true, CollectionMethod.Contains) => ("ContainsIntegerList", 1, ValueType.Boolean),
                (true, CollectionMethod.IndexOf) => ("IndexOfIntegerList", 1, ValueType.Integer),
                (true, CollectionMethod.Clear) => ("ClearIntegerList", 0, ValueType.Nothing),
                (true, CollectionMethod.ToArray) => ("ToArrayIntegerList", 0, ValueType.IntegerArray),
                (false, CollectionMethod.Add) => ("AddIntegerDictionary", 2, ValueType.Nothing),
                (false, CollectionMethod.ContainsKey) => ("ContainsIntegerDictionary", 1, ValueType.Boolean),
                (false, CollectionMethod.Remove) => ("RemoveIntegerDictionary", 1, ValueType.Boolean),
                (false, CollectionMethod.Clear) => ("ClearIntegerDictionary", 0, ValueType.Nothing),
                (false, CollectionMethod.Keys) => ("KeysIntegerDictionary", 0, ValueType.IntegerArray),
                (false, CollectionMethod.Values) => ("ValuesIntegerDictionary", 0, ValueType.IntegerArray),
                _ => throw new UnsupportedBlockException()
            };
            if (count != call.Arguments.Count)
                throw new UnsupportedBlockException();
            foreach (var argument in call.Arguments)
                Require(Expression(argument), ValueType.Integer);
            Generator.Emit(OpCodes.Ldc_I4, Location(call.Span));
            Generator.Emit(OpCodes.Call, ContextMethod(target));
            return result;
        }
    }
}

internal readonly record struct NativeIntegerDictionaryAddress(BasicDictionary Dictionary, long Key, SourceSpan Span);

internal sealed partial class NativeBlockContext
{
    public BasicList? ReadIntegerList(int binding) => (BasicList?)GetBinding(binding).Value;
    public BasicDictionary? ReadIntegerDictionary(int binding) => (BasicDictionary?)GetBinding(binding).Value;
    public void WriteIntegerList(int binding, BasicList? value) => GetBinding(binding).Assign(value);
    public void WriteIntegerDictionary(int binding, BasicDictionary? value) => GetBinding(binding).Assign(value);
    public BasicList NewIntegerList() => new("Integer");
    public BasicDictionary NewIntegerDictionary() => new("Integer", "Integer");

    public BasicList RequireIndexedIntegerList(BasicList? list, int span) =>
        list ?? throw new BasicException(GetLocation(span), "Cannot index Nothing.");
    public BasicDictionary RequireIndexedIntegerDictionary(BasicDictionary? dictionary, int span) =>
        dictionary ?? throw new BasicException(GetLocation(span), "Cannot index Nothing.");
    public BasicList RequireMemberIntegerList(BasicList? list, int span) =>
        list ?? throw new BasicException(GetLocation(span), "Cannot access a member of Nothing.");
    public BasicDictionary RequireMemberIntegerDictionary(BasicDictionary? dictionary, int span) =>
        dictionary ?? throw new BasicException(GetLocation(span), "Cannot access a member of Nothing.");
    public long IntegerListCount(BasicList? list, int span) => RequireMemberIntegerList(list, span).Count;
    public long IntegerDictionaryCount(BasicDictionary? dictionary, int span) => RequireMemberIntegerDictionary(dictionary, span).Count;

    public long ReadIntegerListIndex(BasicList list, long index, int span) => list.ReadInteger(index, GetLocation(span));
    public long ReadIntegerDictionaryIndex(BasicDictionary dictionary, long index, int span) => dictionary.ReadInteger(index, GetLocation(span));
    public Cell IntegerListAddress(BasicList list, long index, int span) => list.ElementAt(index, GetLocation(span));
    public NativeIntegerDictionaryAddress IntegerDictionaryAddress(BasicDictionary dictionary, long key, int span) =>
        new(dictionary, key, GetLocation(span));
    public static void WriteIntegerDictionaryIndex(NativeIntegerDictionaryAddress address, long value) =>
        address.Dictionary.SetInteger(address.Key, value, address.Span);

    public void AddIntegerList(BasicList list, long value, int span) => list.AddInteger(value, GetLocation(span));
    public void AddIntegerDictionary(BasicDictionary dictionary, long key, long value, int span) =>
        dictionary.AddInteger(key, value, GetLocation(span));

    public void InsertIntegerList(BasicList list, long index, long value, int span) =>
        list.InvokeCore(CollectionMethod.Insert, VmValue.FromInteger(index), VmValue.FromInteger(value), GetLocation(span));
    public void RemoveAtIntegerList(BasicList list, long index, int span) =>
        list.InvokeCore(CollectionMethod.RemoveAt, VmValue.FromInteger(index), default, GetLocation(span));
    public bool RemoveIntegerList(BasicList list, long value, int span) =>
        list.InvokeCore(CollectionMethod.Remove, VmValue.FromInteger(value), default, GetLocation(span)).BooleanValue;
    public bool ContainsIntegerList(BasicList list, long value, int span) =>
        list.InvokeCore(CollectionMethod.Contains, VmValue.FromInteger(value), default, GetLocation(span)).BooleanValue;
    public long IndexOfIntegerList(BasicList list, long value, int span) =>
        list.InvokeCore(CollectionMethod.IndexOf, VmValue.FromInteger(value), default, GetLocation(span)).IntegerValue;
    public void ClearIntegerList(BasicList list, int span) =>
        list.InvokeCore(CollectionMethod.Clear, default, default, GetLocation(span));
    public BasicArray ToArrayIntegerList(BasicList list, int span) =>
        (BasicArray)list.InvokeCore(CollectionMethod.ToArray, default, default, GetLocation(span)).ToObject()!;

    public bool ContainsIntegerDictionary(BasicDictionary dictionary, long key, int span) =>
        dictionary.InvokeCore(CollectionMethod.ContainsKey, VmValue.FromInteger(key), default, GetLocation(span)).BooleanValue;
    public bool RemoveIntegerDictionary(BasicDictionary dictionary, long key, int span) =>
        dictionary.InvokeCore(CollectionMethod.Remove, VmValue.FromInteger(key), default, GetLocation(span)).BooleanValue;
    public void ClearIntegerDictionary(BasicDictionary dictionary, int span) =>
        dictionary.InvokeCore(CollectionMethod.Clear, default, default, GetLocation(span));
    public BasicArray KeysIntegerDictionary(BasicDictionary dictionary, int span) =>
        (BasicArray)dictionary.InvokeCore(CollectionMethod.Keys, default, default, GetLocation(span)).ToObject()!;
    public BasicArray ValuesIntegerDictionary(BasicDictionary dictionary, int span) =>
        (BasicArray)dictionary.InvokeCore(CollectionMethod.Values, default, default, GetLocation(span)).ToObject()!;
}
