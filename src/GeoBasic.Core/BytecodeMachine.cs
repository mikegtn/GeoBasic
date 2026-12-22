using System.Runtime.CompilerServices;

namespace GeoBasic.Core;

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        private readonly record struct StackValue(object? Value, SourceSpan Span);

        private sealed record ForFrame(Cell Variable, long End, long Step);
        private readonly record struct BytecodeResult(bool HasReturned, object? Value);

        private object? ExecuteBytecode(BytecodeBody body, Scope scope, bool debugStatements = true)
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
            var values = new Stack<StackValue>();
            var scopes = new Stack<Scope>();
            var loops = new Stack<ForFrame>();
            var collections = new Stack<ForEachFrame>();
            int address = rangeStart;
            int previousAddress = -1;
            SourceSpan? previousLocation = null;
            SourceSpan? previousExecutableSpan = null;
            // Each routine or protected range owns its transient stacks. A range
            // shares the surrounding scope's cells, so completed writes persist.
            while (address < limit)
            {
                int currentAddress = address++;
                var instruction = body.Instructions[currentAddress];
                var span = instruction.Span;
                // The compiler emits structural operations and a final implicit return.
                // Ignore them when finding source statements and repeated loop tests.
                bool executable = debugStatements && currentAddress < body.Instructions.Count - 2 &&
                    instruction.Code is not (OpCode.Jump or OpCode.EnterScope or OpCode.ExitScope or
                        OpCode.ForNext or OpCode.ForEnd or OpCode.ForEachNext or OpCode.ForEachEnd);
                bool loopTest = currentAddress <= previousAddress;
                bool newStatement = executable &&
                    (previousExecutableSpan?.Line != span.Line ||
                        previousExecutableSpan?.SourceName != span.SourceName || loopTest);
                if (executable)
                {
                    previousExecutableSpan = span;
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

                    switch (instruction.Code)
                    {
                        case OpCode.PushNothing:
                            Push(null);
                            break;
                        case OpCode.PushInteger:
                            Push(instruction.Integer);
                            break;
                        case OpCode.PushDouble:
                            Push(instruction.Double);
                            break;
                        case OpCode.PushBoolean:
                            Push(instruction.Flag);
                            break;
                        case OpCode.PushString:
                            Push(instruction.Text);
                            break;
                        case OpCode.LoadName:
                            Push(RuntimeValues.CopyValue(scope.Find(instruction.Text!).Value));
                            break;
                        case OpCode.LoadReceiver:
                            Push(LoadReceiver(instruction.Text!, scope));
                            break;
                        case OpCode.LoadBase:
                            Push(scope.Find("Me").Value);
                            break;
                        case OpCode.LoadDefault:
                            Push(DefaultValue(instruction.Text!));
                            break;
                        case OpCode.ReadMember:
                        {
                            var receiver = Pop();
                            var value = ReadMember(receiver.Value, instruction.Text!, instruction.Flag,
                                scope, span, receiver.Span);
                            Push(instruction.Operand == 1 ? value : RuntimeValues.CopyValue(value));
                            break;
                        }
                        case OpCode.RequireArray:
                            Push(RequireIndexedCollection(Take(), span));
                            break;
                        case OpCode.ReadIndex:
                        {
                            var index = Take();
                            var cell = ReadIndexCell(Take()!, index, span);
                            Push(instruction.Flag ? cell.Value : RuntimeValues.CopyValue(cell.Value));
                            break;
                        }
                        case OpCode.AddressName:
                            Push(scope.Find(instruction.Text!));
                            break;
                        case OpCode.AddressMember:
                        {
                            var receiver = Pop();
                            Push(MemberAddress(receiver.Value, instruction.Text!, instruction.Flag,
                                scope, span, receiver.Span));
                            break;
                        }
                        case OpCode.AddressIndex:
                        {
                            var index = Take();
                            Push(IndexAddress(Take()!, index, span));
                            break;
                        }
                        case OpCode.Store:
                        {
                            var value = Take();
                            Store(Take()!, value);
                            break;
                        }
                        case OpCode.CallRoutine:
                            Push(RuntimeValues.CopyValue(CallRoutine(instruction.Text!,
                                TakeArguments(instruction.Operand), instruction.Flag, span)));
                            break;
                        case OpCode.PrepareMethod:
                        {
                            var receiver = Pop();
                            Push(PrepareMethod(receiver.Value, instruction.Text!, instruction.Flag,
                                scope, span, receiver.Span));
                            break;
                        }
                        case OpCode.CallMethod:
                        {
                            var arguments = TakeArguments(instruction.Operand);
                            var method = (PreparedMethod)Take()!;
                            Push(RuntimeValues.CopyValue(CallMethod(method, arguments, span)));
                            break;
                        }
                        case OpCode.NewObject:
                            Push(CreateInstance(instruction.Text!, TakeArguments(instruction.Operand), span));
                            break;
                        case OpCode.NewArray:
                            Push(new BasicArray(CanonicalTypeName(instruction.Text!), (long)Take()!, DefaultValue, span));
                            break;
                        case OpCode.Cast:
                            Push(CastValue(Take(), instruction.Text!, instruction.Flag, span));
                            break;
                        case OpCode.Unary:
                            Push(ApplyUnary(instruction.Text!, Take()!, span));
                            break;
                        case OpCode.Binary:
                        {
                            var right = Take();
                            Push(ApplyBinary(instruction.Text!, Take(), right, span));
                            break;
                        }
                        case OpCode.Jump:
                            Jump(instruction.Operand);
                            break;
                        case OpCode.JumpIfTrue:
                            if ((bool)Take()!)
                                Jump(instruction.Operand);
                            break;
                        case OpCode.JumpIfFalse:
                            if (!(bool)Take()!)
                                Jump(instruction.Operand);
                            break;
                        case OpCode.EnterScope:
                            EnterScope();
                            break;
                        case OpCode.ExitScope:
                            ExitScope();
                            break;
                        case OpCode.Declare:
                        {
                            var value = Take();
                            scope.Declare(instruction.Text!, instruction.TypeName ?? ValueTypeName(value), value);
                            break;
                        }
                        case OpCode.Print:
                            PrintValue(Take());
                            break;
                        case OpCode.Pop:
                            Take();
                            break;
                        case OpCode.Return:
                        {
                            var result = Take();
                            if (values.Count != 0)
                                throw InvalidBytecode("unbalanced operand stack at return");
                            return new BytecodeResult(true, result);
                        }
                        case OpCode.ForStart:
                        {
                            var step = (long)Take()!;
                            var end = (long)Take()!;
                            var start = (long)Take()!;
                            if (step == 0)
                                throw new BasicException(span, "For Step cannot be zero.");

                            EnterScope();
                            if (instruction.TypeName is not null)
                                scope.Declare(instruction.Text!, instruction.TypeName, start);
                            var variable = scope.Find(instruction.Text!);
                            variable.Assign(start);
                            loops.Push(new ForFrame(variable, end, step));
                            break;
                        }
                        case OpCode.ForTest:
                        {
                            var loop = CurrentLoop();
                            var value = (long)loop.Variable.Value!;
                            if (loop.Step > 0 ? value > loop.End : value < loop.End)
                                Jump(instruction.Operand);
                            break;
                        }
                        case OpCode.ForNext:
                        {
                            var loop = CurrentLoop();
                            try
                            {
                                loop.Variable.Assign(checked((long)loop.Variable.Value! + loop.Step));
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
                            break;
                        }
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
                catch (OverflowException)
                {
                    var error = new BasicException(span, "Integer overflow.");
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

                void Push(object? value) => values.Push(new StackValue(value, span));

                StackValue Pop() => values.TryPop(out var value)
                    ? value
                    : throw InvalidBytecode("operand stack underflow");

                object? Take() => Pop().Value;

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
                }

                void ExitScope() => scope = scopes.TryPop(out var parent)
                    ? parent
                    : throw InvalidBytecode("scope stack underflow");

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

                BasicException InvalidBytecode(string message) => new(span, $"Invalid bytecode: {message}.");
            }

            if (values.Count != 0 || scopes.Count != 0 || loops.Count != 0 || collections.Count != 0)
                throw new BasicException(body.Instructions[limit - 1].Span, "Invalid bytecode: unbalanced stacks at region boundary.");
            return default;
        }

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
                    if (result.HasReturned)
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
