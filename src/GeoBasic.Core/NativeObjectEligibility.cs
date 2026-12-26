namespace GeoBasic.Core;

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        // Native loops do not execute the VM's asynchronous statement boundary.
        // Prove that every dynamic target reached through an object has only
        // synchronous, in-memory effects before such a loop may use it.
        private readonly Dictionary<string, bool> nativeObjectEligibility = new(StringComparer.OrdinalIgnoreCase);

        private bool IsNativeObjectType(string type)
        {
            if (!classes.ContainsKey(type) && !interfaces.ContainsKey(type))
                return false;
            if (!nativeObjectEligibility.TryGetValue(type, out bool safe))
            {
                safe = new NativeObjectProof(this).Check(type);
                nativeObjectEligibility.Add(type, safe);
            }
            return safe;
        }

        private sealed class NativeObjectProof(Execution execution)
        {
            // Worklists make recursive call graphs terminate without approving
            // only part of a cyclic dependency.
            private readonly HashSet<string> types = new(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<ClassDecl> classes = new(ReferenceEqualityComparer.Instance);
            private readonly HashSet<RoutineDecl> routines = new(ReferenceEqualityComparer.Instance);
            private readonly Stack<string> pendingTypes = new();
            private readonly Stack<RoutineDecl> pendingRoutines = new();

            internal bool Check(string rootType)
            {
                RequireType(rootType);
                while (pendingTypes.Count > 0 || pendingRoutines.Count > 0)
                {
                    if (pendingTypes.TryPop(out var type))
                    {
                        foreach (var declaration in execution.classes.Values)
                        {
                            if (!Compatible(declaration, type))
                                continue;
                            for (ClassDecl? owner = declaration; owner is not null;
                                 owner = owner.BaseTypeName is { } baseName ? execution.classes[baseName] : null)
                            {
                                if (classes.Add(owner) && !CheckClass(owner))
                                    return false;
                            }
                        }
                    }
                    else if (!StatementsSafe(pendingRoutines.Pop().Body))
                        return false;
                }
                return true;
            }

            private bool RequireType(string type)
            {
                if (!execution.classes.ContainsKey(type) && !execution.interfaces.ContainsKey(type))
                    return false;
                if (types.Add(type))
                    pendingTypes.Push(type);
                return true;
            }

            private bool Compatible(ClassDecl declaration, string type)
            {
                var pendingInterfaces = new Stack<string>();
                for (ClassDecl? current = declaration; current is not null;
                     current = current.BaseTypeName is { } baseName ? execution.classes[baseName] : null)
                {
                    if (current.Name.Equals(type, StringComparison.OrdinalIgnoreCase))
                        return true;
                    if (execution.interfaces.ContainsKey(type))
                        foreach (var implemented in current.Interfaces)
                            pendingInterfaces.Push(implemented);
                }
                var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                while (pendingInterfaces.TryPop(out var implemented))
                {
                    if (!visited.Add(implemented))
                        continue;
                    if (implemented.Equals(type, StringComparison.OrdinalIgnoreCase))
                        return true;
                    foreach (var parent in execution.interfaces[implemented].BaseInterfaces)
                        pendingInterfaces.Push(parent);
                }
                return false;
            }

            private bool CheckClass(ClassDecl declaration)
            {
                if (declaration.IsNativeApi || declaration.TypeParameters is { Count: > 0 })
                    return false;
                foreach (var member in declaration.Members)
                {
                    if (member is RoutineDecl routine && !RequireRoutine(routine))
                        return false;
                    if (member is PropertyDecl property &&
                        (!StatementsSafe(property.Getter ?? []) || !StatementsSafe(property.Setter ?? [])))
                        return false;
                }
                return true;
            }

            private bool RequireRoutine(RoutineDecl routine)
            {
                if (routine.TypeParameters is { Count: > 0 })
                    return false;
                if (routines.Add(routine))
                    pendingRoutines.Push(routine);
                return true;
            }

            private bool StatementsSafe(IReadOnlyList<Stmt> statements) => statements.All(StatementSafe);

            private bool StatementSafe(Stmt statement) => statement switch
            {
                DimStmt declaration => ExpressionSafe(declaration.Initializer),
                AssignStmt assignment => ExpressionSafe(assignment.Target) && ExpressionSafe(assignment.Value),
                ExprStmt expression => ExpressionSafe(expression.Expression),
                ReturnStmt returned => ExpressionSafe(returned.Value),
                IfStmt conditional => ExpressionSafe(conditional.Condition) &&
                    StatementsSafe(conditional.Then) && StatementsSafe(conditional.Else),
                WhileStmt loop => ExpressionSafe(loop.Condition) && StatementsSafe(loop.Body),
                ForStmt loop => ExpressionSafe(loop.Start) && ExpressionSafe(loop.End) &&
                    ExpressionSafe(loop.Step) && StatementsSafe(loop.Body),
                ForEachStmt loop => ExpressionSafe(loop.Collection) && StatementsSafe(loop.Body),
                TryStmt attempt => StatementsSafe(attempt.Body) && StatementsSafe(attempt.Catch?.Body ?? []) &&
                    StatementsSafe(attempt.Finally?.Body ?? []),
                ThrowStmt thrown => ExpressionSafe(thrown.Value),
                ExitStmt or ContinueStmt => true,
                // Print can invoke an external TextWriter. Async/Wait and other
                // unrecognised statements may enter asynchronous or host execution.
                _ => false
            };

            private bool ExpressionSafe(Expr? expression) => expression switch
            {
                null or LiteralExpr or NameExpr or BaseExpr => true,
                UnaryExpr unary => ExpressionSafe(unary.Operand),
                BinaryExpr binary => ExpressionSafe(binary.Left) && ExpressionSafe(binary.Right),
                IndexExpr index => ExpressionSafe(index.Receiver) && ExpressionSafe(index.Index),
                MemberExpr member => MemberSafe(member),
                CallExpr call => CallSafe(call),
                NewExpr creation => creation.Arguments.All(ExpressionSafe) && CreationSafe(creation.CheckedType ?? creation.TypeName),
                NewArrayExpr array => ExpressionSafe(array.Length),
                CastExpr cast => ExpressionSafe(cast.Value),
                _ => false
            };

            private bool MemberSafe(MemberExpr member)
            {
                if (!ExpressionSafe(member.Receiver))
                    return false;
                var type = member.Receiver.CheckedType;
                if (type is null)
                    return member.Receiver is NameExpr name && execution.enums.ContainsKey(name.Name);
                return RequireType(type) || type.EndsWith("[]", StringComparison.Ordinal) ||
                    execution.records.ContainsKey(type) || execution.enums.ContainsKey(type) ||
                    type.Equals("Exception", StringComparison.OrdinalIgnoreCase) || IsInMemoryCollection(type);
            }

            private bool CallSafe(CallExpr call)
            {
                if (!call.Arguments.All(ExpressionSafe))
                    return false;
                if (call.ReceiverRoutine is { } receiverRoutine && call.Callee is MemberExpr extension)
                    return ExpressionSafe(extension.Receiver) && SafeCallName(receiverRoutine.Name, receiverRoutine.IsBuiltin);
                if (call.BoundBuiltinName is { } builtinName)
                    return SafeCallName(builtinName, true);
                switch (call.Callee)
                {
                    case BuiltinNameExpr builtin:
                        return SafeCallName(builtin.Name, true);
                    case NameExpr routine:
                        return SafeCallName(routine.Name, false);
                    case MemberExpr { Receiver: BaseExpr, Name: var name } when name.Equals("New", StringComparison.OrdinalIgnoreCase):
                        // Base constructor arguments were checked above and all
                        // ancestor constructors are included in CheckClass.
                        return true;
                    case MemberExpr member when ExpressionSafe(member.Receiver) && member.Receiver.CheckedType is { } type:
                        return RequireType(type) || IsInMemoryCollection(type);
                    default:
                        return false;
                }
            }

            private bool SafeCallName(string name, bool forceBuiltin)
            {
                if (!forceBuiltin && execution.routines.TryGetValue(name, out var routine))
                    return RequireRoutine(routine);
                return CollectionLibrary.IsBuiltIn(name) || DateTimeLibrary.IsBuiltIn(name) || name.ToUpperInvariant() is
                    "LEN" or "LEFT" or "RIGHT" or "MID" or "TRIM" or "UCASE" or "LCASE" or "INSTR" or "INSTRANY" or "INSTRNOTANY" or "REPLACE" or
                    "URLENCODE" or "URLDECODE" or "CHARCODE" or "CHARFROMCODE" or "CHARISLETTER" or "CHARISDIGIT" or "CHARISWHITESPACE" or
                    "TOINT" or "TODBL" or "TOBOOL" or "TOSTR" or "ABS" or "MIN" or "MAX" or "SQRT" or "ROUND" or
                    "FLOOR" or "CEILING" or "TODAY" or "NOW";
            }

            private bool CreationSafe(string type) => RequireType(type) || execution.records.ContainsKey(type) ||
                type.Equals("Exception", StringComparison.OrdinalIgnoreCase) || IsInMemoryCollection(type);

            private static bool IsInMemoryCollection(string type) =>
                GenericTypeNames.TryParse(type, out var definition, out _) &&
                (definition.Equals("List", StringComparison.OrdinalIgnoreCase) ||
                 definition.Equals("Dictionary", StringComparison.OrdinalIgnoreCase) ||
                 definition.Equals("KeyValuePair", StringComparison.OrdinalIgnoreCase));
        }
    }
}
