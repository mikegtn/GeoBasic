using System.Globalization;

namespace BasicLang.Core;

public static class Interpreter
{
    public static void Execute(ProgramSyntax program, TextWriter output) => Execute(program, output, null);

    public static void Execute(ProgramSyntax program, TextWriter output, TextReader? input) =>
        new Execution(program, output, input ?? TextReader.Null).Run();

    private sealed class Scope(Scope? parent = null, ClassDecl? declaringClass = null)
    {
        private readonly Dictionary<string, Cell> variables = new(StringComparer.OrdinalIgnoreCase);
        public ClassDecl? DeclaringClass { get; } = declaringClass ?? parent?.DeclaringClass;

        public void Declare(string name, string typeName, object? value) =>
            variables.Add(name, new Cell(typeName, value));

        public Cell? TryFind(string name) => variables.TryGetValue(name, out var cell)
            ? cell
            : parent?.TryFind(name);

        public Cell Find(string name) => TryFind(name) ??
            throw new InvalidOperationException($"Unresolved variable '{name}'.");
    }

    private sealed record BoundMember(ClassDecl Owner, MemberDecl Declaration);

    private sealed class ObjectInstance
    {
        private readonly IReadOnlyList<ClassDecl> hierarchy;
        private readonly Dictionary<string, BoundMember> members = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<MemberDecl, Cell> storage = new(ReferenceEqualityComparer.Instance);
        public string TypeName => hierarchy[^1].Name;

        public ObjectInstance(IReadOnlyList<ClassDecl> hierarchy, Func<string, object?> defaultValue)
        {
            this.hierarchy = hierarchy;
            foreach (var type in hierarchy)
            {
                foreach (var member in type.Members)
                {
                    members[member.Name] = new BoundMember(type, member);
                    switch (member)
                    {
                        case FieldDecl field:
                            storage.Add(field, new Cell(field.TypeName, defaultValue(field.TypeName)));
                            break;
                        case PropertyDecl { Getter: null, Setter: null, VirtualKind: not VirtualKind.Abstract } property:
                            storage.Add(property, new Cell(property.TypeName, defaultValue(property.TypeName)));
                            break;
                    }
                }
            }
        }

        public BoundMember FindMember(string name, string? startType)
        {
            if (startType is null)
                return members[name];

            bool withinBase = false;
            for (int i = hierarchy.Count - 1; i >= 0; i--)
            {
                var type = hierarchy[i];
                if (type.Name.Equals(startType, StringComparison.OrdinalIgnoreCase))
                    withinBase = true;
                if (!withinBase)
                    continue;

                var member = type.Members.FirstOrDefault(candidate =>
                    candidate.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (member is not null)
                    return new BoundMember(type, member);
            }
            throw new InvalidOperationException($"Unresolved base member '{name}'.");
        }

        public Cell FindStorage(MemberDecl declaration) => storage[declaration];

        public bool IsAssignableTo(string targetType, IReadOnlyDictionary<string, InterfaceDecl> interfaces)
        {
            if (hierarchy.Any(type => type.Name.Equals(targetType, StringComparison.OrdinalIgnoreCase)))
                return true;
            if (!interfaces.ContainsKey(targetType))
                return false;

            var remaining = new Stack<string>(hierarchy.SelectMany(type => type.Interfaces));
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (remaining.TryPop(out var name))
            {
                if (!visited.Add(name))
                    continue;
                if (name.Equals(targetType, StringComparison.OrdinalIgnoreCase))
                    return true;

                foreach (var parent in interfaces[name].BaseInterfaces)
                    remaining.Push(parent);
            }

            return false;
        }
    }

    private sealed class ReturnSignal(object? value) : Exception
    {
        public object? Value { get; } = value;
    }

    internal sealed class Execution(ProgramSyntax program, TextWriter output, TextReader input)
    {
        private const int MaxRoutineDepth = 256;
        private int routineDepth;
        private readonly Scope topLevelScope = new();
        private readonly Dictionary<string, ClassDecl> classes =
            program.Classes.ToDictionary(declaration => declaration.Name, StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RoutineDecl> routines =
            program.Routines.ToDictionary(declaration => declaration.Name, StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RecordDecl> records =
            program.Records.ToDictionary(declaration => declaration.Name, StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, EnumDecl> enums =
            program.Enums.ToDictionary(declaration => declaration.Name, StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, InterfaceDecl> interfaces =
            program.Interfaces.ToDictionary(declaration => declaration.Name, StringComparer.OrdinalIgnoreCase);

        public void Run() => ExecuteBlock(program.Statements, topLevelScope);

        internal void AddDeclarations(ProgramSyntax submission)
        {
            foreach (var declaration in submission.Classes)
                classes.Add(declaration.Name, declaration);
            foreach (var declaration in submission.Routines)
                routines.Add(declaration.Name, declaration);
            foreach (var declaration in submission.Records)
                records.Add(declaration.Name, declaration);
            foreach (var declaration in submission.Enums)
                enums.Add(declaration.Name, declaration);
            foreach (var declaration in submission.Interfaces)
                interfaces.Add(declaration.Name, declaration);
        }

        internal void ExecuteTopLevel(Stmt statement) => ExecuteStatement(statement, topLevelScope);

        private void ExecuteBlock(IReadOnlyList<Stmt> statements, Scope scope)
        {
            foreach (var statement in statements)
                ExecuteStatement(statement, scope);
        }

        private void ExecuteStatement(Stmt statement, Scope scope)
        {
            switch (statement)
            {
                case DimStmt declaration:
                    var initialValue = declaration.Initializer is null
                        ? DefaultValue(declaration.TypeName!)
                        : Evaluate(declaration.Initializer, scope);
                    var typeName = declaration.TypeName ?? ValueTypeName(initialValue);
                    scope.Declare(declaration.Name, typeName, initialValue);
                    break;
                case AssignStmt assignment:
                    Assign(assignment.Target, assignment.Value, scope);
                    break;
                case PrintStmt print:
                    output.WriteLine(Format(Evaluate(print.Value, scope)));
                    break;
                case ExprStmt expression:
                    Evaluate(expression.Expression, scope);
                    break;
                case ReturnStmt result:
                    throw new ReturnSignal(result.Value is null ? null : Evaluate(result.Value, scope));
                case IfStmt conditional:
                    var branch = (bool)Evaluate(conditional.Condition, scope)! ? conditional.Then : conditional.Else;
                    ExecuteBlock(branch, new Scope(scope));
                    break;
                case WhileStmt loop:
                    while ((bool)Evaluate(loop.Condition, scope)!)
                        ExecuteBlock(loop.Body, new Scope(scope));
                    break;
                case ForStmt loop:
                    ExecuteFor(loop, scope);
                    break;
            }
        }

        private void ExecuteFor(ForStmt loop, Scope scope)
        {
            var start = (long)Evaluate(loop.Start, scope)!;
            var end = (long)Evaluate(loop.End, scope)!;
            var step = loop.Step is null ? 1L : (long)Evaluate(loop.Step, scope)!;
            if (step == 0)
                throw new BasicException(loop.Span, "For Step cannot be zero.");

            var loopScope = new Scope(scope);
            if (loop.TypeName is not null)
                loopScope.Declare(loop.Variable, loop.TypeName, start);
            var variable = loopScope.Find(loop.Variable);
            variable.Assign(start);

            while (step > 0 ? (long)variable.Value! <= end : (long)variable.Value! >= end)
            {
                ExecuteBlock(loop.Body, new Scope(loopScope));
                try
                {
                    variable.Assign(checked((long)variable.Value! + step));
                }
                catch (OverflowException)
                {
                    // The next mathematical counter value is beyond every representable bound.
                    // Preserve the last counter value and complete the loop.
                    break;
                }
            }
        }

        private void Assign(Expr target, Expr value, Scope scope)
        {
            switch (target)
            {
                case NameExpr name:
                    scope.Find(name.Name).Assign(Evaluate(value, scope));
                    return;
                case IndexExpr index:
                    GetArrayElement(index, scope).Assign(Evaluate(value, scope));
                    return;
                case MemberExpr member:
                    AssignMember(member, value, scope);
                    return;
                default:
                    throw new InvalidOperationException("Unresolved assignment target.");
            }
        }

        private void AssignMember(MemberExpr member, Expr value, Scope scope)
        {
            var receiver = ReadRawValue(member.Receiver, scope);
            if (receiver is BasicRecord record)
            {
                record.Fields[member.Name].Assign(Evaluate(value, scope));
                return;
            }

            var instance = receiver as ObjectInstance ??
                throw new BasicException(member.Receiver.Span, "Cannot access a member of Nothing.");
            var bound = ResolveMember(instance, member, scope);
            var newValue = Evaluate(value, scope);
            if (bound.Declaration is PropertyDecl { Setter: not null } property)
            {
                var setterScope = InstanceScope(instance, bound.Owner);
                setterScope.Declare("Value", property.TypeName, newValue);
                ExecuteRoutineBody(property.Setter, setterScope, member.Span);
                return;
            }

            instance.FindStorage(bound.Declaration).Assign(newValue);
        }

        // Assignment through nested record fields must reach the original storage cells.
        // Evaluate copies record values when they are used as expressions.
        private object? ReadRawValue(Expr expression, Scope scope) => expression switch
        {
            NameExpr name => scope.Find(name.Name).Value,
            BaseExpr => scope.Find("Me").Value,
            MemberExpr member => ReadMember(member, scope),
            IndexExpr index => GetArrayElement(index, scope).Value,
            _ => Evaluate(expression, scope)
        };

        private Cell GetArrayElement(IndexExpr expression, Scope scope)
        {
            var array = Evaluate(expression.Receiver, scope) as BasicArray ??
                throw new BasicException(expression.Receiver.Span, "Cannot index Nothing.");
            var index = (long)Evaluate(expression.Index, scope)!;
            return array.ElementAt(index, expression.Span);
        }

        private object? Evaluate(Expr expression, Scope scope)
        {
            try
            {
                var value = expression switch
                {
                    LiteralExpr literal => literal.Value,
                    NameExpr name => scope.Find(name.Name).Value,
                    MemberExpr member => ReadMember(member, scope),
                    IndexExpr index => GetArrayElement(index, scope).Value,
                    CallExpr call => Call(call, scope),
                    NewExpr creation => CreateInstance(creation, scope),
                    CastExpr cast => EvaluateCast(cast, scope),
                    NewArrayExpr array => new BasicArray(CanonicalTypeName(array.ElementType),
                        (long)Evaluate(array.Length, scope)!, DefaultValue, array.Span),
                    UnaryExpr unary => EvaluateUnary(unary, scope),
                    BinaryExpr binary => EvaluateBinary(binary, scope),
                    _ => throw new InvalidOperationException("Unknown expression.")
                };
                return RuntimeValues.CopyValue(value);
            }
            catch (OverflowException)
            {
                throw new BasicException(expression.Span, "Integer overflow.");
            }
            catch (DivideByZeroException)
            {
                throw new BasicException(expression.Span, "Division by zero.");
            }
        }

        private object? EvaluateCast(CastExpr cast, Scope scope)
        {
            var value = Evaluate(cast.Value, scope);
            if (value is null)
                return null;
            if (value is ObjectInstance instance && instance.IsAssignableTo(cast.TypeName, interfaces))
                return instance;
            if (cast.IsTry)
                return null;

            throw new BasicException(cast.Span,
                $"Cannot cast '{ValueTypeName(value)}' to '{CanonicalTypeName(cast.TypeName)}'.");
        }

        private ObjectInstance GetInstance(Expr receiver, Scope scope) =>
            ReadRawValue(receiver, scope) as ObjectInstance ??
            throw new BasicException(receiver.Span, "Cannot access a member of Nothing.");

        private static BoundMember ResolveMember(ObjectInstance instance, MemberExpr member, Scope scope)
        {
            var startType = member.Receiver is BaseExpr ? scope.DeclaringClass!.BaseTypeName : null;
            var bound = instance.FindMember(member.Name, startType);
            if (bound.Declaration.VirtualKind == VirtualKind.Abstract)
                throw new BasicException(member.Span, $"Cannot access abstract member '{member.Name}'.");

            return bound;
        }

        private object? ReadMember(MemberExpr member, Scope scope)
        {
            if (member.Receiver is NameExpr name && scope.TryFind(name.Name) is null &&
                enums.TryGetValue(name.Name, out var enumeration))
            {
                var declaredMember = enumeration.Members.First(item =>
                    item.Name.Equals(member.Name, StringComparison.OrdinalIgnoreCase));
                return EnumValue(enumeration, declaredMember);
            }

            var receiver = ReadRawValue(member.Receiver, scope);
            if (receiver is BasicArray array)
                return array.Length;
            if (receiver is BasicRecord record)
                return record.Fields[member.Name].Value;

            var instance = receiver as ObjectInstance ??
                throw new BasicException(member.Receiver.Span, "Cannot access a member of Nothing.");
            var bound = ResolveMember(instance, member, scope);
            if (bound.Declaration is PropertyDecl { Getter: not null } property)
            {
                var value = ExecuteRoutineBody(property.Getter, InstanceScope(instance, bound.Owner), member.Span);
                return RuntimeValues.ConvertValue(property.TypeName, value);
            }

            var storedValue = instance.FindStorage(bound.Declaration).Value;
            return bound.Declaration is PropertyDecl ? RuntimeValues.CopyValue(storedValue) : storedValue;
        }

        private object? Call(CallExpr call, Scope scope)
        {
            if (call.Callee is BuiltinNameExpr builtin)
                return StandardLibrary.Invoke(builtin.Name, EvaluateArguments(call.Arguments, scope), call.Span, input);

            if (call.Callee is NameExpr name)
            {
                var arguments = EvaluateArguments(call.Arguments, scope);
                return routines.TryGetValue(name.Name, out var routine)
                    ? Invoke(routine, null, arguments, call.Span)
                    : StandardLibrary.Invoke(name.Name, arguments, call.Span, input);
            }

            var member = (MemberExpr)call.Callee;
            var instance = GetInstance(member.Receiver, scope);
            var bound = ResolveMember(instance, member, scope);
            var method = (RoutineDecl)bound.Declaration;
            return Invoke(method, instance, EvaluateArguments(call.Arguments, scope), call.Span, bound.Owner);
        }

        private object CreateInstance(NewExpr creation, Scope scope)
        {
            if (records.TryGetValue(creation.TypeName, out var record))
                return CreateRecord(record);

            var declaration = classes[creation.TypeName];
            if (declaration.IsAbstract)
                throw new BasicException(creation.Span, $"Cannot create an instance of abstract class '{declaration.Name}'.");

            var arguments = EvaluateArguments(creation.Arguments, scope);
            var hierarchy = GetHierarchy(declaration);
            var instance = new ObjectInstance(hierarchy, DefaultValue);
            InvokeConstructor(declaration, instance, arguments, creation.Span);
            return instance;
        }

        private IReadOnlyList<ClassDecl> GetHierarchy(ClassDecl declaration)
        {
            var hierarchy = new Stack<ClassDecl>();
            for (ClassDecl? type = declaration; type is not null;
                 type = type.BaseTypeName is null ? null : classes[type.BaseTypeName])
                hierarchy.Push(type);
            return hierarchy.ToArray();
        }

        private static RoutineDecl? FindConstructor(ClassDecl declaration) =>
            declaration.Members.OfType<RoutineDecl>()
                .SingleOrDefault(method => method.Name.Equals("New", StringComparison.OrdinalIgnoreCase));

        private void InvokeConstructor(ClassDecl declaration, ObjectInstance instance, object?[] arguments, SourceSpan callSite)
        {
            EnterRoutine(callSite);
            try
            {
                var constructor = FindConstructor(declaration);
                var scope = InstanceScope(instance, declaration);
                if (constructor is not null)
                    DeclareParameters(scope, constructor, arguments);

                var body = constructor?.Body ?? [];
                var bodyStart = 0;
                if (declaration.BaseTypeName is not null)
                {
                    object?[] baseArguments = [];
                    var baseCallSite = callSite;
                    if (body.Count > 0 &&
                        body[0] is ExprStmt { Expression: CallExpr {
                            Callee: MemberExpr { Receiver: BaseExpr, Name: var name }
                        } baseCall } &&
                        name.Equals("New", StringComparison.OrdinalIgnoreCase))
                    {
                        baseArguments = EvaluateArguments(baseCall.Arguments, scope);
                        baseCallSite = baseCall.Span;
                        bodyStart = 1;
                    }

                    InvokeConstructor(classes[declaration.BaseTypeName], instance, baseArguments, baseCallSite);
                }

                ExecuteBody(bodyStart == 0 ? body : body.Skip(bodyStart).ToArray(), scope);
            }
            finally
            {
                routineDepth--;
            }
        }

        private BasicRecord CreateRecord(RecordDecl declaration)
        {
            var record = new BasicRecord(declaration.Name);
            foreach (var field in declaration.Fields)
                record.Fields.Add(field.Name, new Cell(field.TypeName, DefaultValue(field.TypeName)));
            return record;
        }

        private string CanonicalTypeName(string typeName)
        {
            if (classes.TryGetValue(typeName, out var classDeclaration))
                return classDeclaration.Name;
            if (records.TryGetValue(typeName, out var record))
                return record.Name;
            if (enums.TryGetValue(typeName, out var enumeration))
                return enumeration.Name;
            if (interfaces.TryGetValue(typeName, out var interfaceDeclaration))
                return interfaceDeclaration.Name;

            return typeName.ToUpperInvariant() switch
            {
                "INTEGER" => "Integer",
                "DOUBLE" => "Double",
                "BOOLEAN" => "Boolean",
                "STRING" => "String",
                "DATETIME" => "DateTime",
                "DURATION" => "Duration",
                "CSVTABLE" => "CsvTable",
                "JSONVALUE" => "JsonValue",
                _ => typeName
            };
        }

        private object? DefaultValue(string typeName)
        {
            if (records.TryGetValue(typeName, out var record))
                return CreateRecord(record);
            if (enums.TryGetValue(typeName, out var enumeration))
                return EnumValue(enumeration, enumeration.Members[0]);

            return typeName.ToUpperInvariant() switch
            {
                "INTEGER" => 0L,
                "DOUBLE" => 0.0,
                "BOOLEAN" => false,
                "STRING" => string.Empty,
                "DATETIME" => DateTimeOffset.MinValue,
                "DURATION" => TimeSpan.Zero,
                _ => null
            };
        }

        private static BasicEnum EnumValue(EnumDecl enumeration, EnumMemberDecl member) =>
            new(enumeration.Name, member.Name, member.Value);

        private object?[] EvaluateArguments(IReadOnlyList<Expr> arguments, Scope scope) =>
            arguments.Select(argument => Evaluate(argument, scope)).ToArray();

        private static Scope InstanceScope(ObjectInstance? instance, ClassDecl? owner = null)
        {
            var scope = new Scope(declaringClass: owner);
            if (instance is not null)
                scope.Declare("Me", owner?.Name ?? instance.TypeName, instance);
            return scope;
        }

        private static void DeclareParameters(Scope scope, RoutineDecl routine, object?[] arguments)
        {
            for (int i = 0; i < routine.Parameters.Count; i++)
            {
                var parameter = routine.Parameters[i];
                scope.Declare(parameter.Name, parameter.TypeName, arguments[i]);
            }
        }

        private object? Invoke(RoutineDecl routine, ObjectInstance? instance, object?[] arguments,
            SourceSpan callSite, ClassDecl? owner = null)
        {
            var scope = InstanceScope(instance, owner);
            DeclareParameters(scope, routine, arguments);

            var value = ExecuteRoutineBody(routine.Body, scope, callSite);
            return routine.ReturnType is null ? null : RuntimeValues.ConvertValue(routine.ReturnType, value);
        }

        private void EnterRoutine(SourceSpan callSite)
        {
            if (routineDepth >= MaxRoutineDepth)
                throw new BasicException(callSite, $"Routine nesting limit of {MaxRoutineDepth} exceeded.");

            routineDepth++;
        }

        private object? ExecuteBody(IReadOnlyList<Stmt> body, Scope scope)
        {
            try
            {
                ExecuteBlock(body, scope);
                return null;
            }
            catch (ReturnSignal result)
            {
                return result.Value;
            }
        }

        private object? ExecuteRoutineBody(IReadOnlyList<Stmt> body, Scope scope, SourceSpan callSite)
        {
            EnterRoutine(callSite);
            try
            {
                return ExecuteBody(body, scope);
            }
            finally
            {
                routineDepth--;
            }
        }

        private object EvaluateUnary(UnaryExpr unary, Scope scope)
        {
            var operand = Evaluate(unary.Operand, scope)!;
            return unary.Operator switch
            {
                "+" => operand,
                "-" when operand is long integer => (object)checked(-integer),
                "-" when operand is TimeSpan duration => NegateDuration(duration, unary.Span),
                "-" => -(double)operand,
                "NOT" => !(bool)operand,
                _ => throw new InvalidOperationException($"Unknown unary operator '{unary.Operator}'.")
            };
        }

        private object EvaluateBinary(BinaryExpr binary, Scope scope)
        {
            var left = Evaluate(binary.Left, scope);
            if (binary.Operator == "AND")
                return (bool)left! && (bool)Evaluate(binary.Right, scope)!;
            if (binary.Operator == "OR")
                return (bool)left! || (bool)Evaluate(binary.Right, scope)!;

            var right = Evaluate(binary.Right, scope);
            return binary.Operator switch
            {
                "=" => RuntimeValues.AreEqual(left, right),
                "<>" => !RuntimeValues.AreEqual(left, right),
                "<" or "<=" or ">" or ">=" => Compare(binary.Operator, left!, right!),
                "&" => (string)left! + (string)right!,
                "/" => Divide(left!, right!),
                "\\" => checked((long)left! / (long)right!),
                "MOD" => Remainder((long)left!, (long)right!),
                "+" or "-" when left is DateTimeOffset or TimeSpan => CalculateTemporal(binary.Operator, left, right!, binary.Span),
                "+" or "-" or "*" => Calculate(binary.Operator, left!, right!),
                _ => throw new InvalidOperationException($"Unknown binary operator '{binary.Operator}'.")
            };
        }

        private static TimeSpan NegateDuration(TimeSpan duration, SourceSpan span)
        {
            try
            {
                return duration.Negate();
            }
            catch (OverflowException)
            {
                throw new BasicException(span, "Duration result is outside the supported range.");
            }
        }

        private static object CalculateTemporal(string operation, object left, object right, SourceSpan span)
        {
            try
            {
                return (left, right, operation) switch
                {
                    (DateTimeOffset date, TimeSpan duration, "+") => date.Add(duration),
                    (TimeSpan duration, DateTimeOffset date, "+") => date.Add(duration),
                    (DateTimeOffset date, TimeSpan duration, "-") => date.Subtract(duration),
                    (DateTimeOffset first, DateTimeOffset second, "-") => first.Subtract(second),
                    (TimeSpan first, TimeSpan second, "+") => first.Add(second),
                    (TimeSpan first, TimeSpan second, "-") => first.Subtract(second),
                    _ => throw new InvalidOperationException("Unsupported temporal operation.")
                };
            }
            catch (Exception error) when (error is OverflowException or ArgumentOutOfRangeException)
            {
                throw new BasicException(span, "DateTime or Duration result is outside the supported range.");
            }
        }

        private static object Calculate(string operation, object left, object right)
        {
            if (left is long leftInteger && right is long rightInteger)
            {
                return operation switch
                {
                    "+" => checked(leftInteger + rightInteger),
                    "-" => checked(leftInteger - rightInteger),
                    "*" => checked(leftInteger * rightInteger),
                    _ => throw new InvalidOperationException($"Unknown arithmetic operator '{operation}'.")
                };
            }

            var leftDouble = AsDouble(left);
            var rightDouble = AsDouble(right);
            return operation switch
            {
                "+" => leftDouble + rightDouble,
                "-" => leftDouble - rightDouble,
                "*" => leftDouble * rightDouble,
                _ => throw new InvalidOperationException($"Unknown arithmetic operator '{operation}'.")
            };
        }

        private static double Divide(object left, object right)
        {
            var denominator = AsDouble(right);
            if (denominator == 0)
                throw new DivideByZeroException();
            return AsDouble(left) / denominator;
        }

        private static long Remainder(long dividend, long divisor) => divisor == -1 ? 0L : dividend % divisor;

        private static bool Compare(string operation, object left, object right)
        {
            if (left is long leftInteger && right is long rightInteger)
                return CompareOrder(operation, leftInteger.CompareTo(rightInteger));
            if (left is DateTimeOffset leftDateTime && right is DateTimeOffset rightDateTime)
                return CompareOrder(operation, leftDateTime.CompareTo(rightDateTime));
            if (left is TimeSpan leftDuration && right is TimeSpan rightDuration)
                return CompareOrder(operation, leftDuration.CompareTo(rightDuration));
            if (left is string leftString && right is string rightString)
                return CompareOrder(operation, string.CompareOrdinal(leftString, rightString));

            var leftDouble = AsDouble(left);
            var rightDouble = AsDouble(right);
            return operation switch
            {
                "<" => leftDouble < rightDouble,
                "<=" => leftDouble <= rightDouble,
                ">" => leftDouble > rightDouble,
                ">=" => leftDouble >= rightDouble,
                _ => throw new InvalidOperationException($"Unknown comparison '{operation}'.")
            };
        }

        private static bool CompareOrder(string operation, int order) => operation switch
        {
            "<" => order < 0,
            "<=" => order <= 0,
            ">" => order > 0,
            ">=" => order >= 0,
            _ => throw new InvalidOperationException($"Unknown comparison '{operation}'.")
        };
    }

    private static double AsDouble(object value) => value is long integer ? integer : (double)value;

    private static string ValueTypeName(object? value) => value switch
    {
        long => "Integer",
        double => "Double",
        bool => "Boolean",
        string => "String",
        DateTimeOffset => "DateTime",
        TimeSpan => "Duration",
        CsvTable => "CsvTable",
        JsonValue => "JsonValue",
        ObjectInstance instance => instance.TypeName,
        BasicRecord record => record.TypeName,
        BasicArray array => array.ElementType + "[]",
        BasicEnum enumeration => enumeration.TypeName,
        _ => "Nothing"
    };

    private static string Format(object? value) => value switch
    {
        null => "Nothing",
        ObjectInstance instance => instance.TypeName,
        BasicRecord record => record.TypeName,
        BasicArray array => array.ElementType + "[]",
        BasicEnum enumeration => $"{enumeration.TypeName}.{enumeration.MemberName}",
        DateTimeOffset dateTime => dateTime.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        TimeSpan duration => duration.ToString("c", CultureInfo.InvariantCulture),
        CsvTable => "CsvTable",
        JsonValue => "JsonValue",
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString()!
    };
}
