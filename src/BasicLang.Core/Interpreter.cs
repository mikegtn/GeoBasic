using System.Globalization;

namespace BasicLang.Core;

public static class Interpreter
{
    public static void Execute(ProgramSyntax program, TextWriter output) =>
        new Execution(program, output).Run();

    private sealed class Cell(string typeName, object? value)
    {
        public object? Value { get; set; } = ConvertValue(typeName, value);

        public void Assign(object? value) => Value = ConvertValue(typeName, value);
    }

    private sealed class Scope(Scope? parent = null)
    {
        private readonly Dictionary<string, Cell> variables = new(StringComparer.OrdinalIgnoreCase);

        public void Declare(string name, string typeName, object? value) =>
            variables.Add(name, new Cell(typeName, value));

        public Cell Find(string name) => variables.TryGetValue(name, out var cell)
            ? cell
            : parent?.Find(name) ?? throw new InvalidOperationException($"Unresolved variable '{name}'.");
    }

    private sealed class ObjectInstance
    {
        private readonly Dictionary<string, MemberDecl> members;
        public string TypeName { get; }
        public Dictionary<string, Cell> Storage { get; } = new(StringComparer.OrdinalIgnoreCase);

        public ObjectInstance(ClassDecl declaration)
        {
            TypeName = declaration.Name;
            members = declaration.Members.ToDictionary(member => member.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var member in declaration.Members)
            {
                switch (member)
                {
                    case FieldDecl field:
                        Storage.Add(field.Name, new Cell(field.TypeName, DefaultValue(field.TypeName)));
                        break;
                    case PropertyDecl { Getter: null, Setter: null } property:
                        Storage.Add(property.Name, new Cell(property.TypeName, DefaultValue(property.TypeName)));
                        break;
                }
            }
        }

        public MemberDecl FindMember(string name) => members[name];
    }

    private sealed class ReturnSignal(object? value) : Exception
    {
        public object? Value { get; } = value;
    }

    private sealed class Execution(ProgramSyntax program, TextWriter output)
    {
        private const int MaxRoutineDepth = 256;
        private int routineDepth;
        private readonly Dictionary<string, ClassDecl> classes =
            program.Classes.ToDictionary(declaration => declaration.Name, StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RoutineDecl> routines =
            program.Routines.ToDictionary(declaration => declaration.Name, StringComparer.OrdinalIgnoreCase);

        public void Run() => ExecuteBlock(program.Statements, new Scope());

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
            if (target is NameExpr name)
            {
                scope.Find(name.Name).Assign(Evaluate(value, scope));
                return;
            }

            var member = (MemberExpr)target;
            var instance = GetInstance(member.Receiver, scope);
            var newValue = Evaluate(value, scope);
            if (instance.FindMember(member.Name) is PropertyDecl { Setter: not null } property)
            {
                var setterScope = InstanceScope(instance);
                setterScope.Declare("Value", property.TypeName, newValue);
                ExecuteRoutineBody(property.Setter, setterScope, member.Span);
                return;
            }

            instance.Storage[member.Name].Assign(newValue);
        }

        private object? Evaluate(Expr expression, Scope scope)
        {
            try
            {
                return expression switch
                {
                    LiteralExpr literal => literal.Value,
                    NameExpr name => scope.Find(name.Name).Value,
                    MemberExpr member => ReadMember(member, scope),
                    CallExpr call => Call(call, scope),
                    NewExpr creation => CreateInstance(creation, scope),
                    UnaryExpr unary => EvaluateUnary(unary, scope),
                    BinaryExpr binary => EvaluateBinary(binary, scope),
                    _ => throw new InvalidOperationException("Unknown expression.")
                };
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

        private ObjectInstance GetInstance(Expr receiver, Scope scope) =>
            Evaluate(receiver, scope) as ObjectInstance ??
            throw new BasicException(receiver.Span, "Cannot access a member of Nothing.");

        private object? ReadMember(MemberExpr member, Scope scope)
        {
            var instance = GetInstance(member.Receiver, scope);
            if (instance.FindMember(member.Name) is PropertyDecl { Getter: not null } property)
            {
                var value = ExecuteRoutineBody(property.Getter, InstanceScope(instance), member.Span);
                return ConvertValue(property.TypeName, value);
            }

            return instance.Storage[member.Name].Value;
        }

        private object? Call(CallExpr call, Scope scope)
        {
            if (call.Callee is NameExpr name)
                return Invoke(routines[name.Name], null, EvaluateArguments(call.Arguments, scope), call.Span);

            var member = (MemberExpr)call.Callee;
            var instance = GetInstance(member.Receiver, scope);
            var method = (RoutineDecl)instance.FindMember(member.Name);
            return Invoke(method, instance, EvaluateArguments(call.Arguments, scope), call.Span);
        }

        private ObjectInstance CreateInstance(NewExpr creation, Scope scope)
        {
            var declaration = classes[creation.TypeName];
            var arguments = EvaluateArguments(creation.Arguments, scope);
            var instance = new ObjectInstance(declaration);
            var constructor = declaration.Members.OfType<RoutineDecl>()
                .SingleOrDefault(method => method.Name.Equals("New", StringComparison.OrdinalIgnoreCase));
            if (constructor is not null)
                Invoke(constructor, instance, arguments, creation.Span);
            return instance;
        }

        private object?[] EvaluateArguments(IReadOnlyList<Expr> arguments, Scope scope) =>
            arguments.Select(argument => Evaluate(argument, scope)).ToArray();

        private static Scope InstanceScope(ObjectInstance? instance)
        {
            var scope = new Scope();
            if (instance is not null)
                scope.Declare("Me", instance.TypeName, instance);
            return scope;
        }

        private object? Invoke(RoutineDecl routine, ObjectInstance? instance, object?[] arguments, SourceSpan callSite)
        {
            var scope = InstanceScope(instance);
            for (int i = 0; i < routine.Parameters.Count; i++)
            {
                var parameter = routine.Parameters[i];
                scope.Declare(parameter.Name, parameter.TypeName, arguments[i]);
            }

            var value = ExecuteRoutineBody(routine.Body, scope, callSite);
            return routine.ReturnType is null ? null : ConvertValue(routine.ReturnType, value);
        }

        private object? ExecuteRoutineBody(IReadOnlyList<Stmt> body, Scope scope, SourceSpan callSite)
        {
            if (routineDepth >= MaxRoutineDepth)
                throw new BasicException(callSite, $"Routine nesting limit of {MaxRoutineDepth} exceeded.");

            routineDepth++;
            try
            {
                ExecuteBlock(body, scope);
                return null;
            }
            catch (ReturnSignal result)
            {
                return result.Value;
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
                "=" => AreEqual(left, right),
                "<>" => !AreEqual(left, right),
                "<" or "<=" or ">" or ">=" => Compare(binary.Operator, left!, right!),
                "&" => (string)left! + (string)right!,
                "/" => Divide(left!, right!),
                "\\" => checked((long)left! / (long)right!),
                "MOD" => Remainder((long)left!, (long)right!),
                "+" or "-" or "*" => Calculate(binary.Operator, left!, right!),
                _ => throw new InvalidOperationException($"Unknown binary operator '{binary.Operator}'.")
            };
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

        private static bool AreEqual(object? left, object? right)
        {
            if (left is long leftInteger && right is long rightInteger)
                return leftInteger == rightInteger;
            if (left is long or double && right is long or double)
                return AsDouble(left) == AsDouble(right);
            return Equals(left, right);
        }

        private static bool Compare(string operation, object left, object right)
        {
            if (left is long leftInteger && right is long rightInteger)
                return CompareOrder(operation, leftInteger.CompareTo(rightInteger));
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

    private static object? ConvertValue(string typeName, object? value) =>
        typeName.Equals("Double", StringComparison.OrdinalIgnoreCase) && value is long integer
            ? (object)(double)integer
            : value;

    private static string ValueTypeName(object? value) => value switch
    {
        long => "Integer",
        double => "Double",
        bool => "Boolean",
        string => "String",
        ObjectInstance instance => instance.TypeName,
        _ => "Nothing"
    };

    private static object? DefaultValue(string typeName) => typeName.ToUpperInvariant() switch
    {
        "INTEGER" => 0L,
        "DOUBLE" => 0.0,
        "BOOLEAN" => false,
        "STRING" => string.Empty,
        _ => null
    };

    private static string Format(object? value) => value switch
    {
        null => "Nothing",
        ObjectInstance instance => instance.TypeName,
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString()!
    };
}
