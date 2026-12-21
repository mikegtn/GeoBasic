namespace BasicLang.Core;

/// <summary>Validates a complete program before any user code can execute.</summary>
public static class TypeChecker
{
    public static void Check(ProgramSyntax program) => new Checker(program).Check();

    private const string IntegerType = "Integer";
    private const string DoubleType = "Double";
    private const string BooleanType = "Boolean";
    private const string StringType = "String";
    private const string NothingType = "Nothing";
    private const string VoidType = "Void";

    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly string[] PrimitiveTypes = [IntegerType, DoubleType, BooleanType, StringType];
    private static bool NameIs(string left, string right) => Names.Equals(left, right);
    private static bool IsNumeric(string type) => type is IntegerType or DoubleType;

    private sealed record Variable(string Type, bool IsMutable);

    private sealed class Scope(Scope? parent = null)
    {
        private readonly Dictionary<string, Variable> variables = new(Names);

        public void Declare(string name, string type, SourceSpan span, bool mutable = true)
        {
            if (NameIs(name, "Me") && mutable)
                throw new BasicException(span, "'Me' is reserved for the current object.");

            if (!variables.TryAdd(name, new Variable(type, mutable)))
                throw new BasicException(span, $"Variable '{name}' is already declared in this scope.");
        }

        public Variable Lookup(string name, SourceSpan span)
        {
            if (variables.TryGetValue(name, out var variable))
                return variable;
            if (parent is not null)
                return parent.Lookup(name, span);

            throw new BasicException(span, $"Unknown variable '{name}'.");
        }
    }

    private sealed class ClassInfo(ClassDecl declaration)
    {
        public ClassDecl Declaration { get; } = declaration;
        public Dictionary<string, MemberDecl> Members { get; } = new(Names);
    }

    private sealed record Context(Scope Scope, ClassInfo? Class, string? ReturnType)
    {
        public Context Child() => this with { Scope = new Scope(Scope) };
    }

    private sealed class Checker(ProgramSyntax program)
    {
        private readonly Dictionary<string, ClassInfo> classes = new(Names);
        private readonly Dictionary<string, RoutineDecl> routines = new(Names);

        public void Check()
        {
            CollectDeclarations();

            foreach (var routine in program.Routines)
                CheckRoutine(routine, null);

            foreach (var info in classes.Values)
            {
                foreach (var member in info.Members.Values)
                {
                    switch (member)
                    {
                        case RoutineDecl routine:
                            CheckRoutine(routine, info);
                            break;
                        case PropertyDecl property:
                            CheckProperty(property, info);
                            break;
                    }
                }
            }

            CheckStatements(program.Statements, new Context(new Scope(), null, null));
        }

        private void CollectDeclarations()
        {
            foreach (var declaration in program.Classes)
            {
                if (PrimitiveTypes.Any(type => NameIs(type, declaration.Name)) ||
                    NameIs(declaration.Name, NothingType) || NameIs(declaration.Name, VoidType))
                {
                    throw new BasicException(declaration.Span,
                        $"Class name '{declaration.Name}' conflicts with a built-in type.");
                }

                if (!classes.TryAdd(declaration.Name, new ClassInfo(declaration)))
                    throw new BasicException(declaration.Span, $"Class '{declaration.Name}' is already declared.");
            }

            foreach (var routine in program.Routines)
            {
                if (NameIs(routine.Name, "New"))
                    throw new BasicException(routine.Span, "A constructor must belong to a class.");
                if (!routines.TryAdd(routine.Name, routine))
                    throw new BasicException(routine.Span, $"Routine '{routine.Name}' is already declared.");
                ValidateSignature(routine);
            }

            foreach (var info in classes.Values)
            {
                foreach (var member in info.Declaration.Members)
                {
                    if (!info.Members.TryAdd(member.Name, member))
                        throw new BasicException(member.Span, $"Member '{member.Name}' is already declared in class '{info.Declaration.Name}'.");

                    if (NameIs(member.Name, "New") &&
                        (member is not RoutineDecl constructor || constructor.ReturnType is not null))
                    {
                        throw new BasicException(member.Span, "A constructor must be declared as Sub New.");
                    }

                    switch (member)
                    {
                        case FieldDecl field:
                            ResolveType(field.TypeName, field.Span);
                            break;
                        case PropertyDecl property:
                            ResolveType(property.TypeName, property.Span);
                            break;
                        case RoutineDecl routine:
                            ValidateSignature(routine);
                            break;
                    }
                }
            }
        }

        private string ResolveType(string typeName, SourceSpan span)
        {
            var primitive = PrimitiveTypes.FirstOrDefault(type => NameIs(typeName, type));
            if (primitive is not null)
                return primitive;
            if (classes.TryGetValue(typeName, out var info))
                return info.Declaration.Name;

            throw new BasicException(span, $"Unknown type '{typeName}'.");
        }

        private bool IsAssignable(string expected, string actual) =>
            expected == actual ||
            (expected == DoubleType && actual == IntegerType) ||
            (actual == NothingType && classes.ContainsKey(expected));

        private void RequireAssignable(string expected, string actual, SourceSpan span, string subject)
        {
            if (!IsAssignable(expected, actual))
                throw new BasicException(span, $"{subject} expects {expected}, but received {actual}.");
        }

        private string ReturnType(RoutineDecl routine) =>
            routine.ReturnType is null ? VoidType : ResolveType(routine.ReturnType, routine.Span);

        private void ValidateSignature(RoutineDecl routine)
        {
            ReturnType(routine);
            var parameters = new Scope();
            foreach (var parameter in routine.Parameters)
                parameters.Declare(parameter.Name, ResolveType(parameter.TypeName, parameter.Span), parameter.Span);
        }

        private Context MakeRoutineContext(ClassInfo? info, string returnType, SourceSpan span)
        {
            var scope = new Scope();
            if (info is not null)
                scope.Declare("Me", info.Declaration.Name, span, mutable: false);
            return new Context(scope, info, returnType);
        }

        private void CheckRoutine(RoutineDecl routine, ClassInfo? info)
        {
            var returnType = ReturnType(routine);
            var context = MakeRoutineContext(info, returnType, routine.Span);

            foreach (var parameter in routine.Parameters)
                context.Scope.Declare(parameter.Name, ResolveType(parameter.TypeName, parameter.Span), parameter.Span);

            if (!CheckStatements(routine.Body, context) && returnType != VoidType)
                throw new BasicException(routine.Span, $"Function '{routine.Name}' must return a value on every path.");
        }

        private void CheckProperty(PropertyDecl property, ClassInfo info)
        {
            var type = ResolveType(property.TypeName, property.Span);
            if (property.Getter is null)
            {
                if (property.IsReadOnly || property.Setter is not null)
                    throw new BasicException(property.Span, $"Property '{property.Name}' requires a Get block.");
                return;
            }

            if (property.IsReadOnly && property.Setter is not null)
                throw new BasicException(property.Span, $"Read-only property '{property.Name}' cannot have a Set block.");

            if (!property.IsReadOnly && property.Setter is null)
                throw new BasicException(property.Span, $"Writable property '{property.Name}' requires a Set block.");

            var getterContext = MakeRoutineContext(info, type, property.Span);
            if (!CheckStatements(property.Getter, getterContext))
                throw new BasicException(property.Span, $"Getter for '{property.Name}' must return a value on every path.");

            if (property.Setter is not null)
            {
                var setterContext = MakeRoutineContext(info, VoidType, property.Span);
                setterContext.Scope.Declare("Value", type, property.Span);
                CheckStatements(property.Setter, setterContext);
            }
        }

        private bool CheckStatements(IReadOnlyList<Stmt> statements, Context context)
        {
            var alwaysReturns = false;
            foreach (var statement in statements)
            {
                // Even unreachable statements must have valid types.
                alwaysReturns = CheckStatement(statement, context) || alwaysReturns;
            }

            return alwaysReturns;
        }

        private bool CheckStatement(Stmt statement, Context context)
        {
            switch (statement)
            {
                case DimStmt dim:
                    CheckDeclaration(dim, context);
                    return false;
                case AssignStmt assignment:
                    var targetType = CheckAssignmentTarget(assignment.Target, context);
                    var valueType = CheckValue(assignment.Value, context);
                    RequireAssignable(targetType, valueType, assignment.Value.Span, "Assignment");
                    return false;
                case PrintStmt print:
                    CheckValue(print.Value, context);
                    return false;
                case ExprStmt { Expression: CallExpr call }:
                    CheckCall(call, context);
                    return false;
                case ExprStmt expression:
                    throw new BasicException(expression.Span, "Only a routine or method call can be used as a statement.");
                case ReturnStmt returned:
                    CheckReturn(returned, context);
                    return true;
                case IfStmt conditional:
                    CheckCondition(conditional.Condition, context);
                    var thenReturns = CheckStatements(conditional.Then, context.Child());
                    var elseReturns = CheckStatements(conditional.Else, context.Child());
                    return thenReturns && elseReturns;
                case WhileStmt loop:
                    CheckCondition(loop.Condition, context);
                    CheckStatements(loop.Body, context.Child());
                    return false;
                case ForStmt loop:
                    CheckFor(loop, context);
                    return false;
                default:
                    throw new InvalidOperationException($"Unhandled statement {statement.GetType().Name}.");
            }
        }

        private void CheckDeclaration(DimStmt declaration, Context context)
        {
            var initializerType = declaration.Initializer is null
                ? null
                : CheckValue(declaration.Initializer, context);

            if (declaration.TypeName is null)
            {
                if (initializerType is null || initializerType == NothingType)
                    throw new BasicException(declaration.Span, $"Specify a type for '{declaration.Name}'.");

                context.Scope.Declare(declaration.Name, initializerType, declaration.Span);
                return;
            }

            var declaredType = ResolveType(declaration.TypeName, declaration.Span);
            if (initializerType is not null)
                RequireAssignable(declaredType, initializerType, declaration.Initializer!.Span, $"Variable '{declaration.Name}'");

            context.Scope.Declare(declaration.Name, declaredType, declaration.Span);
        }

        private void CheckReturn(ReturnStmt returned, Context context)
        {
            if (context.ReturnType is null)
                throw new BasicException(returned.Span, "Return is only permitted inside a routine or property accessor.");

            if (context.ReturnType == VoidType)
            {
                if (returned.Value is not null)
                    throw new BasicException(returned.Span, "This routine cannot return a value.");
                return;
            }

            if (returned.Value is null)
                throw new BasicException(returned.Span, $"Return requires a value of type {context.ReturnType}.");

            RequireAssignable(context.ReturnType, CheckValue(returned.Value, context), returned.Value.Span, "Return");
        }

        private void CheckCondition(Expr condition, Context context) =>
            RequireAssignable(BooleanType, CheckValue(condition, context), condition.Span, "Condition");

        private void CheckFor(ForStmt loop, Context context)
        {
            RequireAssignable(IntegerType, CheckValue(loop.Start, context), loop.Start.Span, "For start");
            RequireAssignable(IntegerType, CheckValue(loop.End, context), loop.End.Span, "For end");
            if (loop.Step is not null)
                RequireAssignable(IntegerType, CheckValue(loop.Step, context), loop.Step.Span, "For step");

            var body = context.Child();
            if (loop.TypeName is not null)
            {
                RequireAssignable(IntegerType, ResolveType(loop.TypeName, loop.Span), loop.Span, "For variable");
                body.Scope.Declare(loop.Variable, IntegerType, loop.Span);
            }
            else
            {
                var variable = context.Scope.Lookup(loop.Variable, loop.Span);
                RequireAssignable(IntegerType, variable.Type, loop.Span, "For variable");
                if (!variable.IsMutable)
                    throw new BasicException(loop.Span, $"For variable '{loop.Variable}' is read-only.");
            }

            CheckStatements(loop.Body, body);
        }

        private string CheckAssignmentTarget(Expr target, Context context)
        {
            switch (target)
            {
                case NameExpr name:
                    var variable = context.Scope.Lookup(name.Name, name.Span);
                    if (!variable.IsMutable)
                        throw new BasicException(name.Span, $"Variable '{name.Name}' is read-only.");
                    return variable.Type;
                case MemberExpr member:
                    var declaration = ResolveMember(member, context);
                    if (declaration is PropertyDecl { IsReadOnly: true })
                        throw new BasicException(member.Span, $"Property '{member.Name}' is read-only.");
                    return MemberValueType(declaration, member.Span);
                default:
                    throw new BasicException(target.Span, "Assignment requires a variable, field or writable property.");
            }
        }

        private string CheckValue(Expr expression, Context context)
        {
            var type = CheckExpression(expression, context);
            if (type == VoidType)
                throw new BasicException(expression.Span, "A Sub call does not produce a value.");
            return type;
        }

        private string CheckExpression(Expr expression, Context context) =>
            expression switch
            {
                LiteralExpr literal => LiteralType(literal),
                NameExpr name => context.Scope.Lookup(name.Name, name.Span).Type,
                MemberExpr member => MemberValueType(ResolveMember(member, context), member.Span),
                CallExpr call => CheckCall(call, context),
                NewExpr creation => CheckCreation(creation, context),
                UnaryExpr unary => CheckUnary(unary, context),
                BinaryExpr binary => CheckBinary(binary, context),
                _ => throw new InvalidOperationException($"Unhandled expression {expression.GetType().Name}.")
            };

        private static string LiteralType(LiteralExpr literal) =>
            literal.Value switch
            {
                null => NothingType,
                long => IntegerType,
                double => DoubleType,
                bool => BooleanType,
                string => StringType,
                _ => throw new BasicException(literal.Span, "Invalid literal.")
            };

        private MemberDecl ResolveMember(MemberExpr member, Context context)
        {
            var receiverType = CheckValue(member.Receiver, context);
            if (!classes.TryGetValue(receiverType, out var info))
                throw new BasicException(member.Span, $"Type {receiverType} has no members.");
            if (!info.Members.TryGetValue(member.Name, out var declaration))
                throw new BasicException(member.Span, $"Class '{receiverType}' has no member named '{member.Name}'.");

            CheckAccess(info, declaration, member.Span, context);
            return declaration;
        }

        private static void CheckAccess(ClassInfo info, MemberDecl declaration, SourceSpan span, Context context)
        {
            if (declaration.Access == Access.Private && context.Class != info)
                throw new BasicException(span, $"Member '{declaration.Name}' of class '{info.Declaration.Name}' is private.");
        }

        private string MemberValueType(MemberDecl declaration, SourceSpan span) =>
            declaration switch
            {
                FieldDecl field => ResolveType(field.TypeName, span),
                PropertyDecl property => ResolveType(property.TypeName, span),
                _ => throw new BasicException(span, $"Method '{declaration.Name}' must be called.")
            };

        private string CheckCall(CallExpr call, Context context)
        {
            RoutineDecl routine;
            switch (call.Callee)
            {
                case NameExpr name:
                    if (!routines.TryGetValue(name.Name, out var globalRoutine))
                        throw new BasicException(name.Span, $"Unknown routine '{name.Name}'.");
                    routine = globalRoutine;
                    break;
                case MemberExpr member:
                    if (ResolveMember(member, context) is not RoutineDecl method)
                        throw new BasicException(member.Span, $"Member '{member.Name}' is not a method.");
                    if (NameIs(method.Name, "New"))
                        throw new BasicException(member.Span, "Use New ClassName(...) to invoke a constructor.");
                    routine = method;
                    break;
                default:
                    throw new BasicException(call.Span, "Only a routine or method can be called.");
            }

            CheckArguments(routine.Name, routine.Parameters, call.Arguments, call.Span, context);
            return ReturnType(routine);
        }

        private string CheckCreation(NewExpr creation, Context context)
        {
            if (!classes.TryGetValue(creation.TypeName, out var info))
                throw new BasicException(creation.Span, $"Unknown class '{creation.TypeName}'.");

            if (info.Members.TryGetValue("New", out var member) && member is RoutineDecl constructor)
            {
                CheckAccess(info, constructor, creation.Span, context);
                CheckArguments(info.Declaration.Name, constructor.Parameters, creation.Arguments, creation.Span, context);
            }
            else if (creation.Arguments.Count != 0)
            {
                throw new BasicException(creation.Span, $"Class '{info.Declaration.Name}' has a zero-argument default constructor.");
            }

            return info.Declaration.Name;
        }

        private void CheckArguments(string name, IReadOnlyList<Parameter> parameters,
            IReadOnlyList<Expr> arguments, SourceSpan span, Context context)
        {
            if (parameters.Count != arguments.Count)
                throw new BasicException(span, $"'{name}' expects {parameters.Count} arguments, but received {arguments.Count}.");

            for (var index = 0; index < arguments.Count; index++)
            {
                var parameter = parameters[index];
                var argument = arguments[index];
                RequireAssignable(ResolveType(parameter.TypeName, parameter.Span), CheckValue(argument, context),
                    argument.Span, $"Argument '{parameter.Name}' of '{name}'");
            }
        }

        private string CheckUnary(UnaryExpr unary, Context context)
        {
            var operand = CheckValue(unary.Operand, context);
            if (NameIs(unary.Operator, "Not") && operand == BooleanType)
                return BooleanType;
            if (unary.Operator is "+" or "-" && IsNumeric(operand))
                return operand;

            throw new BasicException(unary.Span, $"Operator '{unary.Operator}' does not accept {operand}.");
        }

        private string CheckBinary(BinaryExpr binary, Context context)
        {
            var left = CheckValue(binary.Left, context);
            var right = CheckValue(binary.Right, context);
            var op = binary.Operator.ToUpperInvariant();

            switch (op)
            {
                case "AND" or "OR" when left == BooleanType && right == BooleanType:
                    return BooleanType;
                case "&" when left == StringType && right == StringType:
                    return StringType;
                case "+" or "-" or "*" when IsNumeric(left) && IsNumeric(right):
                    return left == DoubleType || right == DoubleType ? DoubleType : IntegerType;
                case "/" when IsNumeric(left) && IsNumeric(right):
                    return DoubleType;
                case "\\" or "MOD" when left == IntegerType && right == IntegerType:
                    return IntegerType;
                case "=" or "<>" when IsAssignable(left, right) || IsAssignable(right, left):
                    return BooleanType;
                case "<" or "<=" or ">" or ">=" when
                    (IsNumeric(left) && IsNumeric(right)) || (left == StringType && right == StringType):
                    return BooleanType;
                default:
                    throw new BasicException(binary.Span, $"Operator '{binary.Operator}' does not accept {left} and {right}.");
            }
        }
    }
}
