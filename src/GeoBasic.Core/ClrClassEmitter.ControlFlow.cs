using System.Reflection.Emit;

namespace GeoBasic.Core;

internal sealed partial class ClrClassEmitter
{
    // Next starts the following pass of the loop and Exit is the first instruction after it.
    private readonly Stack<(string Kind, Label Next, Label Exit)> loops = new();

    private void EmitLoopBody(string kind, IReadOnlyList<Stmt> body, Label next, Label exit)
    {
        loops.Push((kind, next, exit));
        EmitScoped(body);
        loops.Pop();
    }

    private void EmitIf(IfStmt conditional)
    {
        Require(EmitExpression(conditional.Condition), typeof(bool));
        var otherwise = il.DefineLabel();
        var done = il.DefineLabel();
        il.Emit(OpCodes.Brfalse, otherwise);
        EmitScoped(conditional.Then);
        il.Emit(OpCodes.Br, done);
        il.MarkLabel(otherwise);
        EmitScoped(conditional.Else);
        il.MarkLabel(done);
    }

    private void EmitWhile(WhileStmt loop)
    {
        var test = il.DefineLabel();
        var done = il.DefineLabel();
        il.MarkLabel(test);
        Require(EmitExpression(loop.Condition), typeof(bool));
        il.Emit(OpCodes.Brfalse, done);
        EmitLoopBody("While", loop.Body, test, done);
        il.Emit(OpCodes.Br, test);
        il.MarkLabel(done);
    }

    private LocalBuilder IntegerTemporary(Expr expression)
    {
        Require(EmitExpression(expression), typeof(long));
        var local = il.DeclareLocal(typeof(long));
        il.Emit(OpCodes.Stloc, local);
        return local;
    }

    private void EmitFor(ForStmt loop)
    {
        var start = IntegerTemporary(loop.Start);
        var end = IntegerTemporary(loop.End);
        var step = il.DeclareLocal(typeof(long));
        if (loop.Step is null)
            il.Emit(OpCodes.Ldc_I8, 1L);
        else
            Require(EmitExpression(loop.Step), typeof(long));
        il.Emit(OpCodes.Stloc, step);

        long? constantStep = loop.Step switch { null => 1L, LiteralExpr { Value: long value } => value, _ => null };
        if (constantStep is null || constantStep == 0)
        {
            var nonzero = il.DefineLabel();
            il.Emit(OpCodes.Ldloc, step);
            il.Emit(OpCodes.Brtrue, nonzero);
            EmitExplicitFault("ZeroStep", loop.Span);
            il.MarkLabel(nonzero);
        }

        EnterScope();
        var variable = loop.TypeName is { } typeName ? Declare(loop.Variable, plan.ResolveType(typeName)) : Find(loop.Variable);
        Require(variable.LocalType, typeof(long));
        il.Emit(OpCodes.Ldloc, start);
        il.Emit(OpCodes.Stloc, variable);

        var test = il.DefineLabel();
        var next = il.DefineLabel();
        var done = il.DefineLabel();
        if (constantStep == 1L)
            EmitGuardedFor(loop, variable, end, test, done);
        il.MarkLabel(test);
        if (constantStep is long constant && constant != 0)
        {
            il.Emit(OpCodes.Ldloc, variable);
            il.Emit(OpCodes.Ldloc, end);
            il.Emit(constant > 0 ? OpCodes.Bgt : OpCodes.Blt, done);
            EmitLoopBody("For", loop.Body, next, done);
            il.MarkLabel(next);
            il.Emit(OpCodes.Ldloc, variable);
            il.Emit(OpCodes.Ldc_I8, constant > 0 ? long.MaxValue - constant : long.MinValue - constant);
            il.Emit(constant > 0 ? OpCodes.Bgt : OpCodes.Blt, done);
        }
        else
        {
            var descendingTest = il.DefineLabel();
            var body = il.DefineLabel();
            var descendingAdvance = il.DefineLabel();
            var advance = il.DefineLabel();
            il.Emit(OpCodes.Ldloc, step);
            il.Emit(OpCodes.Ldc_I8, 0L);
            il.Emit(OpCodes.Blt, descendingTest);
            il.Emit(OpCodes.Ldloc, variable);
            il.Emit(OpCodes.Ldloc, end);
            il.Emit(OpCodes.Bgt, done);
            il.Emit(OpCodes.Br, body);
            il.MarkLabel(descendingTest);
            il.Emit(OpCodes.Ldloc, variable);
            il.Emit(OpCodes.Ldloc, end);
            il.Emit(OpCodes.Blt, done);
            il.MarkLabel(body);
            EmitLoopBody("For", loop.Body, next, done);
            il.MarkLabel(next);

            il.Emit(OpCodes.Ldloc, step);
            il.Emit(OpCodes.Ldc_I8, 0L);
            il.Emit(OpCodes.Blt, descendingAdvance);
            il.Emit(OpCodes.Ldloc, variable);
            il.Emit(OpCodes.Ldc_I8, long.MaxValue);
            il.Emit(OpCodes.Ldloc, step);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Bgt, done);
            il.Emit(OpCodes.Br, advance);
            il.MarkLabel(descendingAdvance);
            il.Emit(OpCodes.Ldloc, variable);
            il.Emit(OpCodes.Ldc_I8, long.MinValue);
            il.Emit(OpCodes.Ldloc, step);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Blt, done);
            il.MarkLabel(advance);
        }
        // Automatic increment overflow ends the loop without changing the
        // last representable control variable, even if its body changed it.
        il.Emit(OpCodes.Ldloc, variable);
        il.Emit(OpCodes.Ldloc, step);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, variable);
        il.Emit(OpCodes.Br, test);
        il.MarkLabel(done);
        ExitScope();
    }

    private void EmitForEach(ForEachStmt loop)
    {
        var arrayType = EmitExpression(loop.Collection);
        if (arrayType is null || !arrayType.IsArray && !IsClrList(arrayType))
            throw new ClrClassUnsupportedException();
        CheckNotNull("NullIteration", loop.Span);
        if (IsClrList(arrayType))
        {
            // Iteration observes a snapshot, so collection changes inside the
            // body do not invalidate the iteration or extend its length.
            il.Emit(OpCodes.Callvirt, arrayType.GetMethod("ToArray", Type.EmptyTypes)!);
            arrayType = arrayType.GetGenericArguments()[0].MakeArrayType();
        }
        else
        {
            il.Emit(OpCodes.Callvirt, typeof(Array).GetMethod(nameof(Array.Clone))!);
            il.Emit(OpCodes.Castclass, arrayType);
        }
        var snapshot = il.DeclareLocal(arrayType);
        il.Emit(OpCodes.Stloc, snapshot);
        var index = il.DeclareLocal(typeof(int));
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, index);
        EnterScope();
        var elementType = arrayType.GetElementType()!;
        var variable = Declare(loop.Variable, plan.ResolveType(loop.InferredType ?? loop.TypeName
            ?? throw new ClrClassUnsupportedException()));
        var test = il.DefineLabel();
        var next = il.DefineLabel();
        var done = il.DefineLabel();
        il.MarkLabel(test);
        il.Emit(OpCodes.Ldloc, index);
        il.Emit(OpCodes.Ldloc, snapshot);
        il.Emit(OpCodes.Ldlen);
        il.Emit(OpCodes.Conv_I4);
        il.Emit(OpCodes.Bge, done);
        il.Emit(OpCodes.Ldloc, snapshot);
        il.Emit(OpCodes.Ldloc, index);
        il.Emit(OpCodes.Ldelem, elementType);
        ConvertValue(elementType, variable.LocalType);
        il.Emit(OpCodes.Stloc, variable);
        EmitLoopBody("For", loop.Body, next, done);
        il.MarkLabel(next);
        il.Emit(OpCodes.Ldloc, index);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, index);
        il.Emit(OpCodes.Br, test);
        il.MarkLabel(done);
        ExitScope();
    }
}
