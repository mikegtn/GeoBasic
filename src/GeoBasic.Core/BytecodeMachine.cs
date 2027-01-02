using System.Runtime.CompilerServices;

namespace GeoBasic.Core;

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        private readonly record struct StackValue(VmValue Value, int Address);

        private readonly record struct ForFrame(Cell Variable, long End, long Step);
        // A range that ends early either returns a value or leaves a loop that began outside it.
        // Address 0 is never the target of LeaveLoop, so it means that no loop is being left.
        private readonly record struct BytecodeResult(bool HasReturned, VmValue Value, int LeaveTarget = 0);
        private sealed record DictionaryVmAddress(BasicDictionary Dictionary, VmValue Key, SourceSpan Span);

        private object? ExecuteBytecode(BytecodeBody body, Scope scope, bool debugStatements = true) =>
            ExecuteBytecodeValue(body, scope, debugStatements).ToObject();

        private VmValue ExecuteBytecodeValue(BytecodeBody body, Scope scope, bool debugStatements = true)
        {
            var result = ExecuteBytecodeRange(body, scope, 0, body.Instructions.Count, null, debugStatements);
            if (result.HasReturned)
                return result.Value;

            throw new BasicException(body.Instructions.LastOrDefault()?.Span ?? new SourceSpan(1, 1),
                "Invalid bytecode: execution reached the end of a body without a return.");
        }

        // A recursively invoked VM frame has many instruction temporaries. JIT it
        // with optimizations from the start to keep routine nesting safe.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private BytecodeResult ExecuteBytecodeRange(BytecodeBody body, Scope scope, int rangeStart, int limit,
            BasicException? caught, bool debugStatements)
        {
            var plan = BytecodeExecutionPlan.For(body);
            var frame = RentBytecodeFrame(plan.SlotCount);
            try
            {
                var values = frame.Values;
                var scopes = frame.Scopes;
                var loops = frame.Loops;
                var collections = frame.Collections;
                var localSlots = frame.LocalSlots;
                var boundCalls = BindBytecodeCalls(body, plan);
                var memberCaches = BindObjectMemberCaches(body, plan.MemberSlotCount);
                var instructions = plan.Instructions;
                int address = rangeStart;
                int previousAddress = -1;
                SourceSpan? previousLocation = null;
                int previousExecutableLocation = -1;
                // Each routine or protected range owns its transient stacks. A range
                // shares the surrounding scope's cells, so completed writes persist.
                while (address < limit)
                {
                    int currentAddress = address++;
                    var instruction = instructions[currentAddress];
                    var span = instruction.Span;
                    int statementLocation = debugStatements ? plan.StatementLocations[currentAddress] : -1;
                    bool loopTest = currentAddress <= previousAddress;
                    // Keep the preceding location even before Async starts. Its next
                    // statement boundary must be identical to the canonical VM.
                    bool newStatement = statementLocation >= 0 &&
                        (statementLocation != previousExecutableLocation || loopTest);
                    if (statementLocation >= 0)
                    {
                        previousExecutableLocation = statementLocation;
                        if (debugger is not null &&
                            debugLocations!.TryGetValue((span.SourceName, span.Line), out var location) &&
                            (location != previousLocation || loopTest))
                        {
                            DebugPoint(location, scope);
                            previousLocation = location;
                        }
                    }
                    previousAddress = currentAddress;
                    try
                    {
                        CheckAsyncCancellation();
                        if (newStatement && values.Count == 0 && HasPendingAsync && IsStatementStart(span))
                            AsyncStatementBoundary();

                        if (plan.NativeLoops is { } nativeLoops && nativeLoops[currentAddress] is { } nativeLoop &&
                            values.Count == 0 && nativeLoop.End <= limit && TryRunNativeLoop(nativeLoop, scope))
                        {
                            // Resume after the verified loop interval and retain its
                            // canonical test location for subsequent statement boundaries.
                            address = nativeLoop.End;
                            previousAddress = nativeLoop.ConditionExit;
                            if (debugStatements && plan.StatementLocations[nativeLoop.ConditionExit] >= 0)
                                previousExecutableLocation = plan.StatementLocations[nativeLoop.ConditionExit];
                            continue;
                        }

                        switch (instruction.Code)
                        {
                            case OpCode.PushNothing:
                                PushValue(default);
                                break;
                            case OpCode.PushInteger:
                                PushValue(VmValue.FromInteger(instruction.Integer));
                                break;
                            case OpCode.PushDecimal:
                                // Both compiler output and verified artifacts have canonical operands.
                                Push(decimal.Parse(instruction.Text!, System.Globalization.CultureInfo.InvariantCulture));
                                break;
                            case OpCode.PushDouble:
                                PushValue(VmValue.FromDouble(instruction.Double));
                                break;
                            case OpCode.PushBoolean:
                                PushValue(VmValue.FromBoolean(instruction.Flag));
                                break;
                            case OpCode.PushString:
                                Push(instruction.Text);
                                break;
                            case OpCode.LoadName:
                                PushValue(Local().ReadVmValue());
                                break;
                            case OpCode.LoadReceiver:
                            {
                                int slot = plan.NameSlots[currentAddress];
                                var cell = localSlots[slot];
                                if (cell is null && scope.TryFind(instruction.Text!) is { } found)
                                    cell = frame.CacheLocal(slot, found);
                                if (cell is null)
                                    Push(LoadReceiver(instruction.Text!, scope));
                                else
                                    PushValue(cell.ReadVmValue(copy: false));
                                break;
                            }
                            case OpCode.LoadBase:
                                Push(scope.Find("Me").Value);
                                break;
                            case OpCode.LoadDefault:
                                Push(DefaultValue(instruction.Text!));
                                break;
                            case OpCode.ReadMember:
                            {
                                var receiver = Pop();
                                var instance = receiver.Value.ToObject();
                                if (instance is BasicArray array)
                                    PushValue(VmValue.FromInteger(array.Length));
                                else if (instance is BasicList list)
                                    PushValue(VmValue.FromInteger(list.Count));
                                else if (instance is BasicDictionary dictionary)
                                    PushValue(VmValue.FromInteger(dictionary.Count));
                                else if (instance is ObjectInstance objectInstance)
                                    PushValue(ReadBoundMemberVm(objectInstance, BoundObjectMember(objectInstance),
                                        span, copy: instruction.Operand != 1));
                                else
                                {
                                    var value = ReadMember(instance, instruction.Text!, instruction.Flag,
                                        scope, span, instructions[receiver.Address].Span);
                                    Push(instruction.Operand == 1 ? value : RuntimeValues.CopyValue(value));
                                }
                                break;
                            }
                            case OpCode.RequireArray:
                                Push(RequireIndexedCollection(Take(), span));
                                break;
                            case OpCode.ReadIndex:
                            {
                                var index = TakeValue();
                                var collection = Take()!;
                                if (collection is BasicArray array && index.Kind == VmValueKind.Integer)
                                    PushValue(array.ReadVmValueAt(array.CheckIndex(index.IntegerValue, span), copy: !instruction.Flag));
                                else if (collection is BasicList list && index.Kind == VmValueKind.Integer)
                                    PushValue(list.ReadVmValueAt(index.IntegerValue, span, copy: !instruction.Flag));
                                else if (collection is BasicDictionary dictionary)
                                    PushValue(dictionary.ReadVmValueAt(index, span, copy: !instruction.Flag));
                                else
                                    PushValue(ReadIndexCell(collection, index.ToObject(), span).ReadVmValue(copy: !instruction.Flag));
                                break;
                            }
                            case OpCode.AddressName:
                                Push(Local());
                                break;
                            case OpCode.AddressMember:
                            {
                                var receiver = Pop();
                                var instance = receiver.Value.ToObject();
                                if (instance is ObjectInstance objectInstance)
                                {
                                    var member = BoundObjectMember(objectInstance);
                                    if (member.StorageSlot >= 0)
                                        PushValue(VmValue.FromObjectFieldAddress(objectInstance, member.StorageSlot));
                                    else
                                        Push(ObjectMemberAddress(objectInstance, member, span));
                                }
                                else
                                    Push(MemberAddress(instance, instruction.Text!, instruction.Flag,
                                        scope, span, instructions[receiver.Address].Span));
                                break;
                            }
                            case OpCode.AddressIndex:
                            {
                                var index = TakeValue();
                                var collection = Take()!;
                                if (collection is BasicArray array && index.Kind == VmValueKind.Integer)
                                    PushValue(VmValue.FromArrayAddress(array, array.CheckIndex(index.IntegerValue, span)));
                                else if (collection is BasicDictionary dictionary)
                                {
                                    var key = dictionary.NormalizeVmKey(index, span);
                                    if (key.Kind == VmValueKind.Integer)
                                        PushValue(VmValue.FromDictionaryIntegerAddress(dictionary, key.IntegerValue));
                                    else
                                        Push(new DictionaryVmAddress(dictionary, key, span));
                                }
                                else
                                    Push(IndexAddress(collection, index.ToObject(), span));
                                break;
                            }
                            case OpCode.Store:
                            {
                                var value = TakeValue();
                                var addressEntry = Pop();
                                var addressValue = addressEntry.Value;
                                if (!addressValue.TryStoreObjectFieldAddress(value) && !addressValue.TryStoreArrayAddress(value))
                                {
                                    if (addressValue.TryStoreDictionaryIntegerAddress(value, instructions[addressEntry.Address].Span))
                                        break;
                                    var target = addressValue.ToObject()!;
                                    if (target is Cell cell)
                                        cell.AssignVmValue(value);
                                    else if (target is DictionaryVmAddress indexed)
                                        indexed.Dictionary.SetVmValue(indexed.Key, value, indexed.Span);
                                    else
                                        Store(target, value.ToObject());
                                }
                                break;
                            }
                            case OpCode.CallRoutine:
                            {
                                if (boundCalls[currentAddress] is { } target)
                                {
                                    var arguments = TakeVmArguments(instruction.Operand);
                                    try
                                    {
                                        PushValue(InvokeBoundRoutine(target, arguments, span).Copy());
                                    }
                                    finally
                                    {
                                        arguments.Clear();
                                    }
                                }
                                else
                                {
                                    var arguments = TakeVmArguments(instruction.Operand);
                                    try
                                    {
                                        if (StandardLibrary.TryInvokeStringBuiltin(instruction.Text!, arguments, span, out var result))
                                            PushValue(result);
                                        else
                                            Push(RuntimeValues.CopyValue(CallRoutine(instruction.Text!,
                                                BoxArguments(arguments), instruction.Flag, span)));
                                        CheckAsyncCancellation();
                                    }
                                    finally
                                    {
                                        arguments.Clear();
                                    }
                                }
                                break;
                            }
                            case OpCode.PrepareMethod:
                            {
                                var receiver = Pop();
                                var instance = receiver.Value.ToObject();
                                var collectionMethod = plan.CollectionMethodsByAddress[currentAddress];
                                if (instance is ObjectInstance objectInstance)
                                {
                                    var member = BoundObjectMember(objectInstance);
                                    if (member.DispatchSlot >= 0)
                                        PushValue(VmValue.FromObjectMethod(objectInstance, member.DispatchSlot));
                                    else
                                        Push(new PreparedMethod(objectInstance, instruction.Text!, member));
                                }
                                else if (collectionMethod != CollectionMethod.Unknown && instance is (BasicList or BasicDictionary))
                                    PushValue(VmValue.FromCollectionMethod(instance, collectionMethod));
                                else
                                    Push(PrepareMethod(instance, instruction.Text!, instruction.Flag,
                                        scope, span, instructions[receiver.Address].Span));
                                break;
                            }
                            case OpCode.CallMethod:
                            {
                                var arguments = TakeVmArguments(instruction.Operand);
                                try
                                {
                                    var prepared = Pop();
                                    VmValue result;
                                    if (prepared.Value.TryGetCollectionMethod(out var receiver, out var collectionMethod))
                                    {
                                        result = receiver is BasicList list
                                            ? list.InvokeVm(collectionMethod, arguments, span)
                                            : ((BasicDictionary)receiver!).InvokeVm(collectionMethod, arguments, span);
                                    }
                                    else if (prepared.Value.TryGetObjectMethod(out receiver, out int memberSlot))
                                    {
                                        var instance = (ObjectInstance)receiver!;
                                        result = InvokeBoundObjectMethod(instance, instance.Layout.GetMemberAt(memberSlot), arguments, span);
                                    }
                                    else
                                    {
                                        var method = (PreparedMethod)prepared.Value.ToObject()!;
                                        result = method.Receiver is ObjectInstance
                                            ? InvokePreparedVmMethod(method, arguments, span)
                                            : VmValue.FromObject(CallMethod(method, BoxArguments(arguments), span));
                                    }
                                    PushValue(result.Copy());
                                }
                                finally
                                {
                                    arguments.Clear();
                                }
                                break;
                            }
                            case OpCode.NewObject:
                            {
                                var arguments = TakeVmArguments(instruction.Operand);
                                try
                                {
                                    Push(CreateInstanceVm(instruction.Text!, arguments, span));
                                }
                                finally
                                {
                                    arguments.Clear();
                                }
                                break;
                            }
                            case OpCode.NewArray:
                            {
                                var elementType = CanonicalTypeName(instruction.Text!);
                                var length = TakeValue().IntegerValue;
                                Push(classes.ContainsKey(elementType) || interfaces.ContainsKey(elementType)
                                    ? BasicArray.CreateObjectDefaultArray(elementType, length, span)
                                    : BasicArray.CreateDefaultVmArray(elementType, length, DefaultValue, span));
                                break;
                            }
                            case OpCode.Cast:
                                Push(CastValue(Take(), instruction.Text!, instruction.Flag, span));
                                break;
                            case OpCode.Unary:
                            {
                                var operand = TakeValue();
                                var value = instruction.Text switch
                                {
                                    "+" => operand,
                                    "-" when operand.Kind == VmValueKind.Integer => VmValue.FromInteger(checked(-operand.IntegerValue)),
                                    "-" when operand.Kind == VmValueKind.Double => VmValue.FromDouble(-operand.DoubleValue),
                                    "NOT" when operand.Kind == VmValueKind.Boolean => VmValue.FromBoolean(!operand.BooleanValue),
                                    _ => VmValue.FromObject(ApplyUnary(instruction.Text!, operand.ToObject()!, span))
                                };
                                PushValue(value);
                                break;
                            }
                            case OpCode.Binary:
                            {
                                var right = TakeValue();
                                var left = TakeValue();
                                PushValue(VmValue.TryBinary(plan.BinaryOperators[currentAddress], left, right, out var result)
                                    ? result
                                    : VmValue.FromObject(ApplyBinary(instruction.Text!, left.ToObject(), right.ToObject(), span)));
                                break;
                            }
                            case OpCode.Jump:
                                Jump(instruction.Operand);
                                break;
                            case OpCode.JumpIfTrue:
                                if (TakeValue().BooleanValue)
                                    Jump(instruction.Operand);
                                break;
                            case OpCode.JumpIfFalse:
                                if (!TakeValue().BooleanValue)
                                    Jump(instruction.Operand);
                                break;
                            case OpCode.EnterScope:
                                if (!plan.EmptyScopes[currentAddress])
                                    EnterScope();
                                break;
                            case OpCode.ExitScope:
                                if (!plan.EmptyScopes[currentAddress])
                                    ExitScope();
                                break;
                            case OpCode.Declare:
                            {
                                var value = TakeValue();
                                frame.CacheLocal(plan.NameSlots[currentAddress], scope.DeclareVmValue(instruction.Text!,
                                    instruction.TypeName ?? ValueTypeName(value.ToObject()), value));
                                break;
                            }
                            case OpCode.Print:
                                PrintValue(Take());
                                break;
                            case OpCode.Pop:
                                TakeValue();
                                break;
                            case OpCode.Return:
                            {
                                var result = TakeValue();
                                if (values.Count != 0)
                                    throw InvalidBytecode("unbalanced operand stack at return");
                                return new BytecodeResult(true, result);
                            }
                            case OpCode.ForStart:
                            {
                                var step = TakeValue().IntegerValue;
                                var end = TakeValue().IntegerValue;
                                var start = TakeValue().IntegerValue;
                                if (step == 0)
                                    throw new BasicException(span, "For Step cannot be zero.");

                                EnterScope();
                                if (instruction.TypeName is not null)
                                    scope.DeclareVmValue(instruction.Text!, instruction.TypeName, VmValue.FromInteger(start));
                                var variable = scope.Find(instruction.Text!);
                                variable.AssignVmValue(VmValue.FromInteger(start));
                                loops.Push(new ForFrame(variable, end, step));
                                break;
                            }
                            case OpCode.ForTest:
                            {
                                var loop = CurrentLoop();
                                var value = loop.Variable.ReadVmValue(copy: false).IntegerValue;
                                if (loop.Step > 0 ? value > loop.End : value < loop.End)
                                    Jump(instruction.Operand);
                                break;
                            }
                            case OpCode.ForNext:
                            {
                                var loop = CurrentLoop();
                                try
                                {
                                    loop.Variable.AssignVmValue(VmValue.FromInteger(checked(loop.Variable.ReadVmValue(copy: false).IntegerValue + loop.Step)));
                                    Jump(instruction.Operand);
                                }
                                catch (OverflowException)
                                {
                                    // The next counter cannot be represented; leave its final value unchanged.
                                    // The following ForEnd instruction disposes the loop scope.
                                }
                                break;
                            }
                            case OpCode.ForEnd:
                                CurrentLoop();
                                loops.Pop();
                                ExitScope();
                                break;
                            case OpCode.ForEachStart:
                            {
                                var collection = Take();
                                EnterScope();
                                collections.Push(BeginForEach(collection, scope, instruction.Text!, instruction.TypeName!, span));
                                break;
                            }
                            case OpCode.ForEachTest:
                                if (!CurrentCollection().HasValue)
                                    Jump(instruction.Operand);
                                break;
                            case OpCode.ForEachNext:
                                CurrentCollection().Advance();
                                Jump(instruction.Operand);
                                break;
                            case OpCode.ForEachEnd:
                                CurrentCollection();
                                collections.Pop();
                                ExitScope();
                                break;
                            case OpCode.PackArguments:
                                Push(TakeArguments(instruction.Operand));
                                break;
                            case OpCode.TryEnter:
                            {
                                var result = ExecuteTryRegion(body, scope, currentAddress, limit, caught,
                                    debugStatements, out int nextAddress);
                                if (result.HasReturned)
                                    return result;
                                address = nextAddress;
                                if (result.LeaveTarget != 0 && !LeaveLoop(result.LeaveTarget))
                                    return result;
                                break;
                            }
                            case OpCode.TransactionEnter:
                            {
                                int end = instruction.Operand;
                                if (end <= currentAddress || end >= limit || instructions[end].Code != OpCode.EndTransaction)
                                    throw InvalidBytecode("invalid transaction region");
                                var result = ExecuteTransactionRegion(body, scope, currentAddress + 1, end,
                                    caught, debugStatements, span);
                                if (result.HasReturned)
                                    return result;
                                address = end + 1;
                                if (result.LeaveTarget != 0 && !LeaveLoop(result.LeaveTarget))
                                    return result;
                                break;
                            }
                            case OpCode.LeaveLoop:
                                if (!LeaveLoop(instruction.Operand))
                                    return new BytecodeResult(false, default, instruction.Operand);
                                break;
                            case OpCode.AsyncStart:
                                ScheduleAsync(new PreparedCall(instruction.Text!, false, null, [], span),
                                    instruction.TypeName!, Take()!, span);
                                break;
                            case OpCode.AsyncStartRoutine:
                            case OpCode.AsyncStartMethod:
                            {
                                var handler = Take()!;
                                var arguments = TakeArguments(instruction.Operand);
                                var method = instruction.Code == OpCode.AsyncStartMethod ? (PreparedMethod)Take()! : null;
                                ScheduleAsync(new PreparedCall(instruction.Text, instruction.Flag, method, arguments, span),
                                    instruction.TypeName!, handler, span);
                                break;
                            }
                            case OpCode.WaitStartRoutine:
                            case OpCode.WaitStartMethod:
                            {
                                var timeout = Take()!;
                                var handler = Take()!;
                                var arguments = TakeArguments(instruction.Operand);
                                var method = instruction.Code == OpCode.WaitStartMethod ? (PreparedMethod)Take()! : null;
                                WaitForSender(new PreparedCall(instruction.Text, instruction.Flag, method, arguments, span),
                                    instruction.TypeName!, handler, timeout, span);
                                break;
                            }
                            case OpCode.Throw:
                                throw CreateThrownException(Take(), span);
                            case OpCode.Rethrow:
                                throw CreateRethrow(caught ?? throw InvalidBytecode("rethrow outside catch"));
                            default:
                                throw InvalidBytecode($"unknown instruction '{instruction.Code}'");
                        }
                    }
                    catch (BasicException error) when (debugger is not null && !State(error).Notified)
                    {
                        ReportException(error);
                        throw;
                    }
                    catch (OverflowException overflow)
                    {
                        var error = new BasicException(span,
                            overflow is DecimalSupport.DecimalOverflowException ? "Decimal overflow." : "Integer overflow.");
                        ReportException(error);
                        throw error;
                    }
                    catch (DivideByZeroException)
                    {
                        var error = new BasicException(span, "Division by zero.");
                        ReportException(error);
                        throw error;
                    }

                    void ReportException(BasicException error)
                    {
                        var location = debugLocations is not null &&
                            debugLocations.TryGetValue((span.SourceName, span.Line), out var statement) ? statement : span;
                        NotifyException(error, location, scope);
                    }

                    void Push(object? value) => PushValue(VmValue.FromObject(value));

                    [MethodImpl(MethodImplOptions.NoInlining)]
                    void PushValue(VmValue value) => values.Push(new StackValue(value, currentAddress));

                    StackValue Pop() => values.TryPop(out var value)
                        ? value
                        : throw InvalidBytecode("operand stack underflow");

                    [MethodImpl(MethodImplOptions.NoInlining)]
                    VmValue TakeValue() => Pop().Value;

                    object? Take()
                    {
                        var entry = Pop();
                        // Async and Wait capture ordinary prepared call objects for
                        // later execution on another worker. Materialize only there.
                        if (entry.Value.TryGetCollectionMethod(out var receiver, out _))
                            return new PreparedMethod(receiver!, instructions[entry.Address].Text!);
                        if (entry.Value.TryGetObjectMethod(out receiver, out int memberSlot))
                        {
                            var instance = (ObjectInstance)receiver!;
                            return new PreparedMethod(instance, instructions[entry.Address].Text!, instance.Layout.GetMemberAt(memberSlot));
                        }
                        return entry.Value.ToObject();
                    }

                    Cell Local()
                    {
                        int slot = plan.NameSlots[currentAddress];
                        return localSlots[slot] ?? frame.CacheLocal(slot, scope.Find(instruction.Text!));
                    }

                    BoundMember BoundObjectMember(ObjectInstance instance)
                    {
                        int slot = plan.MemberSlots[currentAddress];
                        return slot < 0
                            ? ResolveMember(instance, instruction.Text!, instruction.Flag, scope, span)
                            : memberCaches[slot].Resolve(instance, instruction.Text!, instruction.Flag, scope, span);
                    }

                    Span<VmValue> TakeVmArguments(int count)
                    {
                        if (count < 0 || count > values.Count)
                            throw InvalidBytecode("invalid argument count");
                        var arguments = frame.ArgumentSpace(count);
                        for (int i = count - 1; i >= 0; i--)
                            arguments[i] = TakeValue();
                        return arguments;
                    }

                    object?[] TakeArguments(int count)
                    {
                        if (count < 0 || count > values.Count)
                            throw InvalidBytecode("invalid argument count");
                        var arguments = new object?[count];
                        for (int i = count - 1; i >= 0; i--)
                            arguments[i] = Take();
                        return arguments;
                    }

                    void EnterScope()
                    {
                        scopes.Push(scope);
                        scope = new Scope(scope);
                        frame.InvalidateLocals();
                    }

                    void ExitScope()
                    {
                        scope = scopes.TryPop(out var parent)
                            ? parent
                            : throw InvalidBytecode("scope stack underflow");
                        frame.InvalidateLocals();
                    }

                    ForFrame CurrentLoop() => loops.TryPeek(out var loop)
                        ? loop
                        : throw InvalidBytecode("loop stack underflow");

                    ForEachFrame CurrentCollection() => collections.TryPeek(out var loop)
                        ? loop
                        : throw InvalidBytecode("collection loop stack underflow");

                    void Jump(int target)
                    {
                        if (target < rangeStart || target > limit || target == body.Instructions.Count)
                            throw InvalidBytecode("invalid branch target");
                        address = target;
                    }

                    // Close the blocks between here and the target. The target of a loop that began
                    // outside this range lies beyond it, and is left to the range that contains it.
                    bool LeaveLoop(int target)
                    {
                        if (target < address)
                            throw InvalidBytecode("invalid loop exit");
                        if (target > limit)
                            return false;
                        var start = plan.Depths![rangeStart];
                        var depth = plan.Depths[target];
                        while (loops.Count > depth.Loops - start.Loops)
                            loops.Pop();
                        while (collections.Count > depth.Collections - start.Collections)
                            collections.Pop();
                        while (scopes.Count > depth.Scopes - start.Scopes)
                            ExitScope();
                        Jump(target);
                        return true;
                    }

                    BasicException InvalidBytecode(string message) => new(span, $"Invalid bytecode: {message}.");
                }

                if (values.Count != 0 || scopes.Count != 0 || loops.Count != 0 || collections.Count != 0)
                    throw new BasicException(body.Instructions[limit - 1].Span, "Invalid bytecode: unbalanced stacks at region boundary.");
                return default;
            }
            finally
            {
                ReturnBytecodeFrame(frame);
            }
        }

        // Keep this closure out of ExecuteBytecodeRange. A lambda there would capture
        // the instruction loop's locals and allocate an environment per instruction.
        private BytecodeResult ExecuteTransactionRegion(BytecodeBody body, Scope scope, int start, int end,
            BasicException? caught, bool debugStatements, SourceSpan span) =>
            RunTransaction(scope, span, () => ExecuteBytecodeRange(body, new Scope(scope),
                start, end, caught, debugStatements));

        private BytecodeResult ExecuteTryRegion(BytecodeBody body, Scope scope, int address, int limit,
            BasicException? enclosingCatch, bool debugStatements, out int nextAddress)
        {
            var instructions = body.Instructions;
            var entry = instructions[address];
            int first = entry.Operand;
            var firstMarker = Boundary(address, first);
            int catchStart = firstMarker.Code == OpCode.CatchStart ? first : -1;
            int afterCatch = catchStart >= 0 ? firstMarker.Operand : first;
            var afterCatchMarker = Boundary(catchStart >= 0 ? catchStart : address, afterCatch);
            int finallyStart = afterCatchMarker.Code == OpCode.FinallyStart ? afterCatch : -1;
            int end = finallyStart >= 0 ? afterCatchMarker.Operand : afterCatch;
            var endMarker = Boundary(finallyStart >= 0 ? finallyStart : (catchStart >= 0 ? catchStart : address), end);
            if (endMarker.Code != OpCode.EndTry || (catchStart < 0 && finallyStart < 0))
                throw InvalidRegion();
            nextAddress = end + 1;

            bool cancelled = false;
            try
            {
                if (catchStart < 0)
                    return ExecuteBytecodeRange(body, new Scope(scope), address + 1, first,
                        enclosingCatch, debugStatements);

                BasicException? error = null;
                BytecodeResult protectedResult = default;
                EnterExceptionHandler();
                try
                {
                    protectedResult = ExecuteBytecodeRange(body, new Scope(scope), address + 1, first,
                        enclosingCatch, debugStatements);
                }
                catch (BasicException caught)
                {
                    error = caught;
                }
                finally
                {
                    LeaveExceptionHandler();
                }
                if (error is null)
                    return protectedResult;

                var catchScope = new Scope(scope);
                if (firstMarker.Text is { } variable)
                    catchScope.Declare(variable, "Exception", ExceptionValue(error));
                if (debugStatements)
                {
                    DebugPoint(firstMarker.Span, catchScope);
                    AsyncStatementBoundary();
                }
                return ExecuteBytecodeRange(body, catchScope, catchStart + 1, afterCatch, error, debugStatements);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                throw;
            }
            finally
            {
                if (finallyStart >= 0 && !cancelled)
                {
                    var finallyScope = new Scope(scope);
                    if (debugStatements)
                    {
                        DebugPoint(afterCatchMarker.Span, finallyScope);
                        AsyncStatementBoundary();
                    }
                    var result = ExecuteBytecodeRange(body, finallyScope, finallyStart + 1, end,
                        enclosingCatch, debugStatements);
                    if (result.HasReturned || result.LeaveTarget != 0)
                        throw InvalidRegion();
                }
            }

            Instruction Boundary(int previous, int target)
            {
                if (target <= previous || target >= limit)
                    throw InvalidRegion();
                return instructions[target];
            }

            BasicException InvalidRegion() => new(entry.Span, "Invalid bytecode: invalid exception region.");
        }
    }
}
