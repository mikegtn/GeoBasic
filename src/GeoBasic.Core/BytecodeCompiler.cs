namespace GeoBasic.Core;

internal static class BytecodeCompiler
{
    internal static BytecodeProgram Compile(ProgramSyntax linked)
    {
        var bodies = new List<BytecodeBody>
        {
            CompileBody(BytecodeKeys.Main, linked.Statements, linked.Span)
        };

        foreach (var routine in linked.Routines)
            bodies.Add(CompileBody(BytecodeKeys.Routine(null, routine), routine.Body, routine.Span));

        foreach (var owner in linked.Classes)
        {
            if (owner.IsNativeApi)
                continue;
            foreach (var member in owner.Members)
            {
                if (member.VirtualKind == VirtualKind.Abstract)
                    continue;

                switch (member)
                {
                    case RoutineDecl routine:
                        CompileRoutine(bodies, owner, routine);
                        break;
                    case PropertyDecl property:
                        if (property.Getter is not null)
                            bodies.Add(CompileBody(BytecodeKeys.Getter(owner, property), property.Getter, property.Span));
                        if (property.Setter is not null)
                            bodies.Add(CompileBody(BytecodeKeys.Setter(owner, property), property.Setter, property.Span));
                        break;
                }
            }
        }

        return new BytecodeProgram(bodies);
    }

    private static void CompileRoutine(List<BytecodeBody> bodies, ClassDecl owner, RoutineDecl routine)
    {
        var body = routine.Body;
        if (routine.Name.Equals("New", StringComparison.OrdinalIgnoreCase) &&
            owner.BaseTypeName is not null &&
            body.Count > 0 &&
            body[0] is ExprStmt { Expression: CallExpr { Callee: MemberExpr { Receiver: BaseExpr, Name: var name } } call } &&
            name.Equals("New", StringComparison.OrdinalIgnoreCase))
        {
            var emitter = new Emitter();
            foreach (var argument in call.Arguments)
                emitter.Expression(argument);
            emitter.Emit(OpCode.PackArguments, call.Span, operand: call.Arguments.Count);
            emitter.Emit(OpCode.Return, call.Span);
            bodies.Add(emitter.Body(BytecodeKeys.BaseArguments(owner)));
            body = body.Skip(1).ToArray();
        }

        bodies.Add(CompileBody(BytecodeKeys.Routine(owner, routine), body, routine.Span));
    }

    private static BytecodeBody CompileBody(string key, IReadOnlyList<Stmt> statements, SourceSpan span)
    {
        var emitter = new Emitter();
        emitter.Statements(statements);
        emitter.Emit(OpCode.PushNothing, span);
        emitter.Emit(OpCode.Return, span);
        return emitter.Body(key);
    }

    internal static BytecodeProgram Verify(ProgramSyntax linked, BytecodeProgram supplied, string? moduleName = null)
    {
        var expected = Compile(linked).Bodies
            .Where(body => moduleName is null || BytecodeKeys.BelongsToModule(body.Key, moduleName))
            .ToArray();

        if (supplied.Bodies.Count != expected.Length)
            throw new BasicException(linked.Span, "Compiled bytecode has an invalid set of bodies.");

        foreach (var body in expected)
        {
            var actual = supplied.Find(body.Key);
            if (actual is null || !string.Equals(body.Key, actual.Key, StringComparison.Ordinal))
                throw new BasicException(body.Instructions[0].Span, $"Compiled bytecode is missing body '{body.Key}'.");

            if (body.Instructions.Count != actual.Instructions.Count)
                throw new BasicException(body.Instructions[0].Span, $"Compiled bytecode body '{body.Key}' has an invalid instruction count.");

            for (int i = 0; i < body.Instructions.Count; i++)
            {
                var expectedInstruction = body.Instructions[i];
                var actualInstruction = actual.Instructions[i];
                if (expectedInstruction != actualInstruction ||
                    BitConverter.DoubleToInt64Bits(expectedInstruction.Double) !=
                    BitConverter.DoubleToInt64Bits(actualInstruction.Double))
                {
                    throw new BasicException(expectedInstruction.Span,
                        $"Compiled bytecode body '{body.Key}' does not match its metadata at instruction {i}.");
                }
            }
            NativeLoopCatalog.CopyVerified(body, actual);
        }

        return supplied;
    }

    private sealed class Emitter
    {
        private readonly List<Instruction> instructions = [];
        private readonly List<NativeLoopRegion> nativeLoops = [];
        private sealed record LoopExits(string Kind, List<int> Exits, List<int> Continues);
        private readonly Stack<LoopExits> loops = new();

        public BytecodeBody Body(string key)
        {
            var body = new BytecodeBody(key, instructions.ToArray());
            NativeLoopCatalog.Register(body, nativeLoops.ToArray());
            return body;
        }

        public void Emit(OpCode code, SourceSpan span, string? text = null, string? typeName = null,
            int operand = 0, long integer = 0, double number = 0, bool flag = false) =>
            instructions.Add(new Instruction(code, span, text, typeName, operand, integer, number, flag));

        private int Jump(OpCode code, SourceSpan span)
        {
            int address = instructions.Count;
            Emit(code, span);
            return address;
        }

        private void PatchJump(int address) =>
            instructions[address] = instructions[address] with { Operand = instructions.Count };

        public void Statements(IReadOnlyList<Stmt> statements)
        {
            foreach (var statement in statements)
                Statement(statement);
        }

        private void ScopedBlock(IReadOnlyList<Stmt> statements, SourceSpan span)
        {
            Emit(OpCode.EnterScope, span);
            Statements(statements);
            Emit(OpCode.ExitScope, span);
        }

        private void Statement(Stmt statement)
        {
            switch (statement)
            {
                case DimStmt declaration:
                    if (declaration.Initializer is not null)
                        Expression(declaration.Initializer);
                    else
                        Emit(OpCode.LoadDefault, declaration.Span, declaration.TypeName);
                    Emit(OpCode.Declare, declaration.Span, declaration.Name, declaration.TypeName ?? declaration.InferredType);
                    break;
                case AssignStmt assignment:
                    Address(assignment.Target);
                    Expression(assignment.Value);
                    Emit(OpCode.Store, assignment.Span);
                    break;
                case PrintStmt print:
                    Expression(print.Value);
                    Emit(OpCode.Print, print.Span);
                    break;
                case ExprStmt { BoundWatch: { } watch }:
                    ScheduleAsync(watch);
                    break;
                case ExprStmt expression:
                    Expression(expression.Expression);
                    Emit(OpCode.Pop, expression.Span);
                    break;
                case ReturnStmt result:
                    if (result.Value is not null)
                        Expression(result.Value);
                    else
                        Emit(OpCode.PushNothing, result.Span);
                    Emit(OpCode.Return, result.Span);
                    break;
                case IfStmt conditional:
                    Conditional(conditional);
                    break;
                case WhileStmt loop:
                    While(loop);
                    break;
                case ForStmt loop:
                    For(loop);
                    break;
                case ForEachStmt loop:
                    ForEach(loop);
                    break;
                case ExitStmt exit:
                    loops.First(loop => loop.Kind == exit.Loop).Exits.Add(Jump(OpCode.LeaveLoop, exit.Span));
                    break;
                case ContinueStmt next:
                    loops.First(loop => loop.Kind == next.Loop).Continues.Add(Jump(OpCode.LeaveLoop, next.Span));
                    break;
                case TryStmt attempt:
                    Try(attempt);
                    break;
                case TransactionStmt transaction:
                    int entry = Jump(OpCode.TransactionEnter, transaction.Span);
                    Statements(transaction.Body);
                    PatchJump(entry);
                    Emit(OpCode.EndTransaction, transaction.Span);
                    break;
                case AsyncStmt schedule:
                    ScheduleAsync(schedule);
                    break;
                case ThrowStmt thrown:
                    if (thrown.Value is not null)
                    {
                        Expression(thrown.Value);
                        Emit(OpCode.Throw, thrown.Span);
                    }
                    else
                        Emit(OpCode.Rethrow, thrown.Span);
                    break;
                default:
                    throw new InvalidOperationException($"Unknown statement '{statement.GetType().Name}'.");
            }
        }

        private void ScheduleAsync(AsyncStmt schedule)
        {
            var sender = schedule.BoundSender!;
            // Preserve the original instruction format for existing parameterless
            // named senders, including in already compiled modules.
            if (!schedule.IsWait && schedule.Sender is NameExpr && sender.Callee is NameExpr name)
            {
                AsyncHandler(schedule.Handler);
                Emit(OpCode.AsyncStart, schedule.Span, name.Name, schedule.ResultType);
                return;
            }
            var (routine, forceBuiltin, count) = PrepareCall(sender);
            AsyncHandler(schedule.Handler);
            if (schedule.IsWait)
            {
                if (schedule.Timeout is not null)
                    Expression(schedule.Timeout);
                else
                    Emit(OpCode.PushInteger, schedule.Span, integer: Interpreter.DefaultWaitSeconds);
            }
            OpCode operation = schedule.IsWait
                ? routine is null ? OpCode.WaitStartMethod : OpCode.WaitStartRoutine
                : routine is null ? OpCode.AsyncStartMethod : OpCode.AsyncStartRoutine;
            Emit(operation,
                sender.Span, routine, schedule.ResultType, operand: count, flag: forceBuiltin);
        }

        private void AsyncHandler(Expr handler)
        {
            switch (handler)
            {
                case NameExpr name:
                    Emit(OpCode.PushString, name.Span, name.Name);
                    break;
                case MemberExpr member:
                    RawReceiver(member.Receiver);
                    Emit(OpCode.PrepareMethod, member.Span, member.Name, flag: member.Receiver is BaseExpr);
                    break;
                default:
                    throw new InvalidOperationException("Unresolved Async handler.");
            }

        }

        private void Conditional(IfStmt conditional)
        {
            Expression(conditional.Condition);
            int elseJump = Jump(OpCode.JumpIfFalse, conditional.Condition.Span);
            ScopedBlock(conditional.Then, conditional.Span);
            int endJump = Jump(OpCode.Jump, conditional.Span);
            PatchJump(elseJump);
            ScopedBlock(conditional.Else, conditional.Span);
            PatchJump(endJump);
        }

        // Continue goes to the instruction after the body, which begins the next pass as
        // if the body had finished. The caller patches the exits when it knows their address.
        private LoopExits LoopBody(string kind, IReadOnlyList<Stmt> body, SourceSpan span)
        {
            var exits = new LoopExits(kind, [], []);
            loops.Push(exits);
            ScopedBlock(body, span);
            loops.Pop();
            foreach (int address in exits.Continues)
                PatchJump(address);
            return exits;
        }

        private void While(WhileStmt loop)
        {
            int test = instructions.Count;
            Expression(loop.Condition);
            int endJump = Jump(OpCode.JumpIfFalse, loop.Condition.Span);
            var exits = LoopBody("While", loop.Body, loop.Span);
            Emit(OpCode.Jump, loop.Span, operand: test);
            PatchJump(endJump);
            foreach (int address in exits.Exits)
                PatchJump(address);
            nativeLoops.Add(new NativeLoopRegion(test, instructions.Count, endJump, loop));
        }

        private void For(ForStmt loop)
        {
            int start = instructions.Count;
            Expression(loop.Start);
            Expression(loop.End);
            if (loop.Step is not null)
                Expression(loop.Step);
            else
                Emit(OpCode.PushInteger, loop.Span, integer: 1L);

            Emit(OpCode.ForStart, loop.Span, loop.Variable, loop.TypeName);
            int test = Jump(OpCode.ForTest, loop.Span);
            var exits = LoopBody("For", loop.Body, loop.Span);
            Emit(OpCode.ForNext, loop.Span, operand: test);
            PatchJump(test);
            foreach (int address in exits.Exits)
                PatchJump(address);
            Emit(OpCode.ForEnd, loop.Span);
            nativeLoops.Add(new NativeLoopRegion(start, instructions.Count, test, loop));
        }

        private void ForEach(ForEachStmt loop)
        {
            int start = instructions.Count;
            Expression(loop.Collection);
            Emit(OpCode.ForEachStart, loop.Span, loop.Variable, loop.InferredType ?? loop.TypeName);
            int test = Jump(OpCode.ForEachTest, loop.Span);
            var exits = LoopBody("For", loop.Body, loop.Span);
            Emit(OpCode.ForEachNext, loop.Span, operand: test);
            PatchJump(test);
            foreach (int address in exits.Exits)
                PatchJump(address);
            Emit(OpCode.ForEachEnd, loop.Span);
            nativeLoops.Add(new NativeLoopRegion(start, instructions.Count, test, loop));
        }

        private void Try(TryStmt attempt)
        {
            // Each region marker points to its boundary. The VM executes these
            // ranges as nested activations, unwinding their local stacks on exit.
            int protectedRegion = Jump(OpCode.TryEnter, attempt.Span);
            Statements(attempt.Body);
            PatchJump(protectedRegion);
            if (attempt.Catch is { } handler)
            {
                int catchRegion = instructions.Count;
                Emit(OpCode.CatchStart, handler.Span, text: handler.Variable);
                Statements(handler.Body);
                PatchJump(catchRegion);
            }
            if (attempt.Finally is { } cleanup)
            {
                int finallyRegion = Jump(OpCode.FinallyStart, cleanup.Span);
                Statements(cleanup.Body);
                PatchJump(finallyRegion);
            }
            Emit(OpCode.EndTry, attempt.Span);
        }

        private void Address(Expr target)
        {
            switch (target)
            {
                case NameExpr name:
                    Emit(OpCode.AddressName, name.Span, name.Name);
                    break;
                case MemberExpr member:
                    RawReceiver(member.Receiver);
                    Emit(OpCode.AddressMember, member.Span, member.Name, flag: member.Receiver is BaseExpr);
                    break;
                case IndexExpr index:
                    ArrayAndIndex(index);
                    Emit(OpCode.AddressIndex, index.Span);
                    break;
                default:
                    throw new InvalidOperationException("Unresolved assignment target.");
            }
        }

        public void Expression(Expr expression)
        {
            switch (expression)
            {
                case LiteralExpr literal:
                    Literal(literal);
                    break;
                case NameExpr name:
                    Emit(OpCode.LoadName, name.Span, name.Name);
                    break;
                case MemberExpr member:
                    Member(member, raw: false);
                    break;
                case IndexExpr index:
                    Index(index, raw: false);
                    break;
                case CallExpr call:
                    Call(call);
                    break;
                case NewExpr creation:
                    foreach (var argument in creation.Arguments)
                        Expression(argument);
                    Emit(OpCode.NewObject, creation.Span, creation.TypeName, operand: creation.Arguments.Count);
                    break;
                case NewArrayExpr array:
                    Expression(array.Length);
                    Emit(OpCode.NewArray, array.Span, array.ElementType);
                    break;
                case CastExpr cast:
                    Expression(cast.Value);
                    Emit(OpCode.Cast, cast.Span, cast.TypeName, flag: cast.IsTry);
                    break;
                case UnaryExpr unary:
                    Expression(unary.Operand);
                    Emit(OpCode.Unary, unary.Span, unary.Operator);
                    break;
                case BinaryExpr binary:
                    Binary(binary);
                    break;
                default:
                    throw new InvalidOperationException($"Unknown expression '{expression.GetType().Name}'.");
            }
        }

        private void Literal(LiteralExpr literal)
        {
            switch (literal.Value)
            {
                case null:
                    Emit(OpCode.PushNothing, literal.Span);
                    break;
                case long value:
                    Emit(OpCode.PushInteger, literal.Span, integer: value);
                    break;
                case decimal value:
                    Emit(OpCode.PushDecimal, literal.Span, text: DecimalSupport.Format(value));
                    break;
                case double value:
                    Emit(OpCode.PushDouble, literal.Span, number: value);
                    break;
                case bool value:
                    Emit(OpCode.PushBoolean, literal.Span, flag: value);
                    break;
                case string value:
                    Emit(OpCode.PushString, literal.Span, text: value);
                    break;
                default:
                    throw new InvalidOperationException("Unsupported literal.");
            }
        }

        private void RawReceiver(Expr expression)
        {
            switch (expression)
            {
                case NameExpr name:
                    Emit(OpCode.LoadReceiver, name.Span, name.Name);
                    break;
                case BaseExpr baseExpression:
                    Emit(OpCode.LoadBase, baseExpression.Span);
                    break;
                case MemberExpr member:
                    Member(member, raw: true);
                    break;
                case IndexExpr index:
                    Index(index, raw: true);
                    break;
                default:
                    Expression(expression);
                    break;
            }
        }

        private void Member(MemberExpr member, bool raw)
        {
            if (member.IsNullableArrayLength)
            {
                Expression(member.Receiver);
                Emit(OpCode.CallRoutine, member.Span, "ArrayLen", operand: 1, flag: true);
                return;
            }
            RawReceiver(member.Receiver);
            Emit(OpCode.ReadMember, member.Span, member.Name,
                operand: raw ? 1 : 0, flag: member.Receiver is BaseExpr);
        }

        private void ArrayAndIndex(IndexExpr index)
        {
            Expression(index.Receiver);
            Emit(OpCode.RequireArray, index.Receiver.Span);
            Expression(index.Index);
        }

        private void Index(IndexExpr index, bool raw)
        {
            ArrayAndIndex(index);
            Emit(OpCode.ReadIndex, index.Span, flag: raw);
        }

        private void Call(CallExpr call)
        {
            var (routine, forceBuiltin, count) = PrepareCall(call);
            Emit(routine is null ? OpCode.CallMethod : OpCode.CallRoutine,
                call.Span, routine, operand: count, flag: forceBuiltin);
        }

        private (string? Routine, bool ForceBuiltin, int Count) PrepareCall(CallExpr call)
        {
            if (call.BoundBuiltinName is { } bound && call.ReceiverRoutine is null)
            {
                foreach (var argument in call.Arguments)
                    Expression(argument);
                return (bound, true, call.Arguments.Count);
            }

            switch (call.Callee)
            {
                case NameExpr name:
                    foreach (var argument in call.Arguments)
                        Expression(argument);
                    return (name.Name, false, call.Arguments.Count);
                case BuiltinNameExpr builtin:
                    foreach (var argument in call.Arguments)
                        Expression(argument);
                    return (builtin.Name, true, call.Arguments.Count);
                case MemberExpr member:
                    if (call.ReceiverRoutine is { } receiverRoutine)
                    {
                        Expression(member.Receiver);
                        foreach (var argument in call.Arguments)
                            Expression(argument);
                        return (receiverRoutine.Name, receiverRoutine.IsBuiltin, call.Arguments.Count + 1);
                    }
                    RawReceiver(member.Receiver);
                    Emit(OpCode.PrepareMethod, member.Span, call.BoundDatabaseMethodName ?? member.Name, flag: member.Receiver is BaseExpr);
                    foreach (var argument in call.Arguments)
                        Expression(argument);
                    return (null, false, call.Arguments.Count);
                default:
                    throw new InvalidOperationException("Unresolved routine call.");
            }
        }

        private void Binary(BinaryExpr binary)
        {
            Expression(binary.Left);
            if (binary.Operator is not ("AND" or "OR"))
            {
                Expression(binary.Right);
                Emit(OpCode.Binary, binary.Span, binary.Operator);
                return;
            }

            bool isOr = binary.Operator == "OR";
            int shortCircuit = Jump(isOr ? OpCode.JumpIfTrue : OpCode.JumpIfFalse, binary.Left.Span);
            Expression(binary.Right);
            int endJump = Jump(OpCode.Jump, binary.Span);
            PatchJump(shortCircuit);
            Emit(OpCode.PushBoolean, binary.Span, flag: isOr);
            PatchJump(endJump);
        }
    }
}
