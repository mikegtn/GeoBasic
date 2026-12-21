namespace BasicLang.Core;

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        private readonly record struct StackValue(object? Value, SourceSpan Span);

        private sealed record ForFrame(Cell Variable, long End, long Step);

        private object? ExecuteBytecode(BytecodeBody body, Scope scope, bool debugStatements = true)
        {
            var values = new Stack<StackValue>();
            var scopes = new Stack<Scope>();
            var loops = new Stack<ForFrame>();
            int address = 0;
            int previousAddress = -1;
            SourceSpan? previousLocation = null;
            // Each activation owns its operand stack and its lexical scope stack.
            while (address < body.Instructions.Count)
            {
                int currentAddress = address++;
                var instruction = body.Instructions[currentAddress];
                var span = instruction.Span;
                if (debugger is not null && debugStatements)
                {
                    // The compiler emits structural operations and a final implicit return.
                    // Ignore them, and notify once per source line or a repeated loop test.
                    if (currentAddress < body.Instructions.Count - 2 &&
                        instruction.Code is not (OpCode.Jump or OpCode.EnterScope or OpCode.ExitScope or
                            OpCode.ForNext or OpCode.ForEnd) &&
                        debugLocations!.TryGetValue((span.SourceName, span.Line), out var location) &&
                        (location != previousLocation || currentAddress <= previousAddress))
                    {
                        DebugPoint(location, scope);
                        previousLocation = location;
                    }
                    previousAddress = currentAddress;
                }
                try
                {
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
                            Push(RequireArray(Take(), span));
                            break;
                        case OpCode.ReadIndex:
                        {
                            var cell = ArrayCell();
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
                            Push(ArrayCell());
                            break;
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
                            return result;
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
                        case OpCode.PackArguments:
                            Push(TakeArguments(instruction.Operand));
                            break;
                        default:
                            throw InvalidBytecode($"unknown instruction '{instruction.Code}'");
                    }
                }
                catch (OverflowException)
                {
                    throw new BasicException(span, "Integer overflow.");
                }
                catch (DivideByZeroException)
                {
                    throw new BasicException(span, "Division by zero.");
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

                Cell ArrayCell()
                {
                    long index = (long)Take()!;
                    return ((BasicArray)Take()!).ElementAt(index, span);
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

                void Jump(int target)
                {
                    if (target < 0 || target >= body.Instructions.Count)
                        throw InvalidBytecode("invalid branch target");
                    address = target;
                }

                BasicException InvalidBytecode(string message) => new(span, $"Invalid bytecode: {message}.");
            }

            throw new BasicException(body.Instructions.LastOrDefault()?.Span ?? new SourceSpan(1, 1),
                "Invalid bytecode: execution reached the end of a body without a return.");
        }
    }
}
