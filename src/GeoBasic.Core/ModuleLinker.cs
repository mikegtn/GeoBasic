namespace GeoBasic.Core;

/// <summary>
/// Qualifies declarations and references in their source unit before combining the
/// units into the single program consumed by the checker and interpreter.
/// </summary>
internal static class ModuleLinker
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> BuiltinTypes = new(Names)
    {
        "Integer", "Double", "Decimal", "Decimal?", "Boolean", "String", "String?", "DateTime", "Duration", "CsvTable", "DataSnapshot", "DataCursor", "JsonValue", "Exception", "HttpResponse", "Nothing", "Void", "List", "Dictionary", "KeyValuePair", "Integer?",
        McpBindings.ServerType, McpBindings.ToolType, McpBindings.PromptType, McpBindings.ResourceType, McpBindings.BinaryType, McpBindings.ProgramResultType, PatternLibrary.MatchResultType,
        InferenceBindings.ConversationType, InferenceBindings.StreamType, MapBindings.ViewType, MapBindings.LayerType,
        UiBindings.WindowType, UiBindings.ElementType, UiBindings.EventType, UiBindings.CanvasType,
        DatabaseBindings.DatabaseType, DatabaseBindings.QueryType, DatabaseBindings.ValueType, DatabaseBindings.ExpressionType,
        DatabaseBindings.ColumnType, DatabaseBindings.TableType, DatabaseBindings.MigrationType, DatabaseBindings.WindowType,
        ApiType.Name
    };

    /// <param name="constants">Values by qualified name. A session passes those of its earlier
    /// submissions, and this adds the ones declared by the new units.</param>
    public static ProgramSyntax Link(ModuleLoadResult result, IReadOnlySet<string> knownModules,
        IEnumerable<string> existingVariables, IEnumerable<string>? existingEnums = null,
        Dictionary<string, LiteralExpr>? constants = null, ProgramSyntax? previous = null)
    {
        var modules = knownModules.ToHashSet(Names);
        constants ??= new Dictionary<string, LiteralExpr>(Names);
        // Modules follow their imports, so constants and function signatures are already linked.
        var units = new List<ProgramSyntax>();
        IEnumerable<ProgramSyntax> earlier = previous is null ? units : units.Prepend(previous);
        foreach (var unit in result.NewModules)
            units.Add(new UnitLinker(unit, modules, result.BundledModules, constants, earlier).Rewrite([], []));
        var entry = new UnitLinker(result.Entry, modules, result.BundledModules, constants, earlier)
            .Rewrite(existingVariables, existingEnums ?? []);
        units.Add(entry);

        return new ProgramSyntax(
            units.SelectMany(unit => unit.Classes).ToArray(),
            units.SelectMany(unit => unit.Routines).ToArray(),
            entry.Statements,
            entry.Span)
        {
            Records = units.SelectMany(unit => unit.Records).ToArray(),
            Enums = units.SelectMany(unit => unit.Enums).ToArray(),
            Interfaces = units.SelectMany(unit => unit.Interfaces).ToArray()
        };
    }

    /// <summary>Names declared by the statements around an expression, which hide those of the file.</summary>
    private sealed class LocalNames(IEnumerable<string> declared)
    {
        // A null value marks a variable.
        private readonly Dictionary<string, LiteralExpr?> visible = declared.Distinct(Names).ToDictionary(name => name, _ => (LiteralExpr?)null, Names);
        private readonly HashSet<string> sameScope = declared.ToHashSet(Names);

        public bool Contains(string name) => visible.ContainsKey(name);
        public LiteralExpr? Constant(string name) => visible.GetValueOrDefault(name);
        public bool IsDeclaredHere(string name) => sameScope.Contains(name);

        public void Add(string name, LiteralExpr? constant = null)
        {
            visible[name] = constant;
            sameScope.Add(name);
        }

        public LocalNames Child()
        {
            var child = new LocalNames([]);
            foreach (var (name, constant) in visible)
                child.visible.Add(name, constant);
            return child;
        }
    }

    private sealed class UnitLinker(SourceUnit unit, HashSet<string> knownModules, IReadOnlySet<string> bundledModules,
        Dictionary<string, LiteralExpr> constants, IEnumerable<ProgramSyntax> earlier)
    {
        private readonly HashSet<string> visibleModules = unit.Imports.ToHashSet(Names);
        private readonly HashSet<string> routines = unit.Syntax.Routines.Select(routine => routine.Name).ToHashSet(Names);
        private readonly HashSet<string> enums = unit.Syntax.Enums.Select(declaration => declaration.Name).ToHashSet(Names);

        private string? Module => unit.Syntax.ModuleName;
        private HashSet<string> activeTypeParameters = new(Names);
        private Dictionary<string, FunctionRefExpr>? references;
        private Dictionary<string, ClosureExpr>? closures;
        private int closureDepth;
        private HashSet<string>? usedClassNames;
        private HashSet<string> UsedClassNames => usedClassNames ??=
            earlier.SelectMany(source => source.Classes).Select(item => item.Name).ToHashSet(Names);

        public ProgramSyntax Rewrite(IEnumerable<string> existingVariables, IEnumerable<string> existingEnums)
        {
            if (Module is not null)
                visibleModules.Add(Module);
            enums.UnionWith(existingEnums);

            var syntax = unit.Syntax;
            var topLevel = new LocalNames(existingVariables);
            foreach (var constant in syntax.Constants ?? [])
                DeclareConstant(constant, topLevel);
            RejectVariablesNamedAsConstants(syntax.Statements);
            var linked = new ProgramSyntax(
                syntax.Classes.Select(RewriteClass).ToArray(),
                syntax.Routines.Select(routine => RewriteRoutine(routine, isMember: false)).ToArray(),
                RewriteStatements(syntax.Statements, topLevel),
                syntax.Span)
            {
                Records = syntax.Records.Select(RewriteRecord).ToArray(),
                Enums = syntax.Enums.Select(enumeration => enumeration with
                    { Name = DeclareType(enumeration.Name, enumeration.Span) }).ToArray(),
                Interfaces = syntax.Interfaces.Select(RewriteInterface).ToArray()
            };
            return references is null && closures is null ? linked : AddAdapters(linked);
        }

        private string Qualify(string name) => Module is null ? name : $"{Module}.{name}";

        private string DeclareType(string name, SourceSpan span)
        {
            if (Module is not null && BuiltinTypes.Contains(name))
                throw new BasicException(span, $"Type name '{name}' conflicts with a built-in type.");

            return Qualify(name);
        }

        private string TypeName(string name, SourceSpan span)
        {
            if (name.EndsWith("[]", StringComparison.Ordinal))
                return TypeName(name[..^2], span) + "[]";
            if (name.EndsWith('?'))
                return TypeName(name[..^1], span) + "?";
            if (GenericTypeNames.TryParse(name, out var definition, out var arguments))
                return GenericTypeNames.Format(TypeName(definition, span), arguments.Select(argument => TypeName(argument, span)));
            if (activeTypeParameters.Contains(name))
            {
                // The generated class has no enclosing generic scope. A file type with
                // the same name must never silently replace an outer type parameter.
                if (closureDepth > 0)
                    throw new BasicException(span, $"An anonymous Function cannot use enclosing type parameter '{name}'.");
                return name;
            }

            int separator = name.IndexOf('.');
            if (separator >= 0)
            {
                string qualifier = name[..separator];
                RequireVisibleModule(qualifier, span);
                return name;
            }

            return BuiltinTypes.Contains(name) ? name : Qualify(name);
        }

        private void RequireVisibleModule(string qualifier, SourceSpan span)
        {
            if (visibleModules.Contains(qualifier))
                return;

            throw NotImported(qualifier, span);
        }

        private static BasicException NotImported(string qualifier, SourceSpan span) =>
            new(span, $"Module '{qualifier}' is not imported in this source unit.");

        private string? OptionalTypeName(string? name, SourceSpan span) =>
            name is null ? null : TypeName(name, span);

        private ClassDecl RewriteClass(ClassDecl declaration) => WithTypeParameters(declaration.TypeParameters, declaration.Span, () =>
            declaration with
            {
                Name = DeclareType(declaration.Name, declaration.Span),
                TypeConstraints = RewriteConstraints(declaration.TypeParameters, declaration.TypeConstraints, declaration.Span),
                BaseTypeName = OptionalTypeName(declaration.BaseTypeName, declaration.Span),
                Interfaces = declaration.Interfaces.Select(name => TypeName(name, declaration.Span)).ToArray(),
                Members = declaration.Members.Select(RewriteMember).ToArray()
            });

        private T WithTypeParameters<T>(IReadOnlyList<string>? parameters, SourceSpan span, Func<T> rewrite)
        {
            if (parameters is null)
                return rewrite();
            if (parameters.Count == 0)
                throw new BasicException(span, "A generic declaration must specify at least one type parameter.");
            var prior = activeTypeParameters;
            activeTypeParameters = new HashSet<string>(prior, Names);
            try
            {
                foreach (string parameter in parameters)
                    if (BuiltinTypes.Contains(parameter) || ConstraintMarker(parameter) is not null || !activeTypeParameters.Add(parameter))
                        throw new BasicException(span, $"Duplicate or reserved generic type parameter '{parameter}'.");
                return rewrite();
            }
            finally
            {
                activeTypeParameters = prior;
            }
        }

        private static string? ConstraintMarker(string requirement) => requirement.ToUpperInvariant() switch
        {
            "CLASS" => "Class",
            "STRUCTURE" => "Structure",
            "NEW" => "New",
            _ => null
        };

        private IReadOnlyDictionary<string, IReadOnlyList<string>>? RewriteConstraints(IReadOnlyList<string>? parameters,
            IReadOnlyDictionary<string, IReadOnlyList<string>>? constraints, SourceSpan span)
        {
            if (constraints is null)
                return null;
            if (parameters is null)
                throw new BasicException(span, "Type constraints require generic type parameters.");

            var rewritten = new Dictionary<string, IReadOnlyList<string>>(Names);
            foreach (var (parameter, requirements) in constraints)
            {
                string? name = parameters.FirstOrDefault(candidate => Names.Equals(candidate, parameter));
                if (name is null || requirements is null || requirements.Count == 0 || requirements.Any(string.IsNullOrWhiteSpace))
                    throw new BasicException(span, $"Invalid type constraint for generic parameter '{parameter}'.");
                var qualified = requirements.Select(requirement => ConstraintMarker(requirement) ?? TypeName(requirement, span)).ToArray();
                var unique = qualified.ToHashSet(Names);
                if (unique.Count != qualified.Length || !rewritten.TryAdd(name, qualified))
                    throw new BasicException(span, $"Duplicate type constraint for '{parameter}'.");
                if (unique.Contains("Class") && unique.Contains("Structure"))
                    throw new BasicException(span, $"Class and Structure constraints cannot be combined for '{parameter}'.");
            }
            return rewritten;
        }

        private RecordDecl RewriteRecord(RecordDecl declaration) => declaration with
        {
            Name = DeclareType(declaration.Name, declaration.Span),
            Fields = declaration.Fields.Select(RewriteField).ToArray()
        };

        private InterfaceDecl RewriteInterface(InterfaceDecl declaration) => WithTypeParameters(declaration.TypeParameters, declaration.Span, () =>
            declaration with
            {
                Name = DeclareType(declaration.Name, declaration.Span),
                TypeConstraints = RewriteConstraints(declaration.TypeParameters, declaration.TypeConstraints, declaration.Span),
                BaseInterfaces = declaration.BaseInterfaces.Select(name => TypeName(name, declaration.Span)).ToArray(),
                Members = declaration.Members.Select(RewriteMember).ToArray()
            });

        private MemberDecl RewriteMember(MemberDecl member) => member switch
        {
            FieldDecl field => RewriteField(field),
            PropertyDecl property => RewriteProperty(property),
            RoutineDecl routine => RewriteRoutine(routine, isMember: true),
            _ => throw new InvalidOperationException($"Unhandled member {member.GetType().Name}.")
        };

        private FieldDecl RewriteField(FieldDecl field) =>
            field with { TypeName = TypeName(field.TypeName, field.Span) };

        private PropertyDecl RewriteProperty(PropertyDecl property) => property with
        {
            TypeName = TypeName(property.TypeName, property.Span),
            Getter = property.Getter is null ? null : RewriteStatements(property.Getter, new LocalNames(["Me"])),
            Setter = property.Setter is null ? null : RewriteStatements(property.Setter, new LocalNames(["Me", "Value"]))
        };

        private RoutineDecl RewriteRoutine(RoutineDecl routine, bool isMember)
        {
            if (isMember && routine.TypeParameters is not null && Names.Equals(routine.Name, "New"))
                throw new BasicException(routine.Span, "A constructor cannot declare generic type parameters.");
            var locals = new LocalNames(routine.Parameters.Select(parameter => parameter.Name));
            if (isMember)
                locals.Add("Me");

            return WithTypeParameters(routine.TypeParameters, routine.Span, () => routine with
            {
                Name = isMember ? routine.Name : Qualify(routine.Name),
                TypeConstraints = RewriteConstraints(routine.TypeParameters, routine.TypeConstraints, routine.Span),
                Parameters = routine.Parameters.Select(parameter => parameter with
                    { TypeName = TypeName(parameter.TypeName, parameter.Span) }).ToArray(),
                ReturnType = OptionalTypeName(routine.ReturnType, routine.Span),
                Body = RewriteStatements(routine.Body, locals)
            });
        }

        private static LocalNames ChildScope(LocalNames locals) => locals.Child();

        private IReadOnlyList<Stmt> RewriteStatements(IReadOnlyList<Stmt> statements, LocalNames locals)
        {
            var rewritten = new List<Stmt>(statements.Count);
            foreach (var statement in statements)
            {
                if (statement is ConstStmt constant)
                {
                    RequireNewConstant(constant, locals.IsDeclaredHere(constant.Name));
                    locals.Add(constant.Name, ConstantValue(constant, locals));
                    continue;
                }
                rewritten.Add(RewriteStatement(statement, locals));

                // As in the checker, the initializer cannot access the variable being declared.
                if (statement is DimStmt declaration)
                {
                    if (locals.IsDeclaredHere(declaration.Name) && locals.Constant(declaration.Name) is not null)
                        throw AlreadyDeclared(declaration.Name, declaration.Span);
                    locals.Add(declaration.Name);
                }
            }

            return rewritten;
        }

        private Stmt RewriteStatement(Stmt statement, LocalNames locals) => statement switch
        {
            DimStmt declaration => declaration with
            {
                TypeName = OptionalTypeName(declaration.TypeName, declaration.Span),
                Initializer = OptionalExpression(declaration.Initializer, locals)
            },
            AssignStmt assignment => assignment with
            {
                Target = RewriteTarget(assignment.Target, locals),
                Value = RewriteExpression(assignment.Value, locals)
            },
            PrintStmt print => print with { Value = RewriteExpression(print.Value, locals) },
            ExprStmt expression => expression with { Expression = RewriteWatchHandler(RewriteExpression(expression.Expression, locals), locals) },
            ReturnStmt returned => returned with { Value = OptionalExpression(returned.Value, locals) },
            IfStmt conditional => conditional with
            {
                Condition = RewriteExpression(conditional.Condition, locals),
                Then = RewriteStatements(conditional.Then, ChildScope(locals)),
                Else = RewriteStatements(conditional.Else, ChildScope(locals))
            },
            WhileStmt loop => loop with
            {
                Condition = RewriteExpression(loop.Condition, locals),
                Body = RewriteStatements(loop.Body, ChildScope(locals))
            },
            ForStmt loop => RewriteFor(loop, locals),
            ForEachStmt loop => RewriteForEach(loop, locals),
            AsyncStmt async => async with
            {
                Sender = async.Sender is CallExpr call ? RewriteExpression(call, locals) : RewriteCallee(async.Sender, locals),
                ResultType = TypeName(async.ResultType, async.Span),
                Handler = RewriteAsyncReference(async.Handler, locals),
                Timeout = async.Timeout is null ? null : RewriteExpression(async.Timeout, locals)
            },
            ThrowStmt thrown => thrown with { Value = OptionalExpression(thrown.Value, locals) },
            TryStmt attempt => RewriteTry(attempt, locals),
            TransactionStmt transaction => transaction with { Body = RewriteStatements(transaction.Body, ChildScope(locals)) },
            ExitStmt or ContinueStmt => statement,
            _ => throw new InvalidOperationException($"Unhandled statement {statement.GetType().Name}.")
        };

        private TryStmt RewriteTry(TryStmt attempt, LocalNames locals)
        {
            var body = RewriteStatements(attempt.Body, ChildScope(locals));
            CatchClause? handler = null;
            if (attempt.Catch is { } clause)
            {
                var catchLocals = ChildScope(locals);
                if (clause.Variable is not null)
                    catchLocals.Add(clause.Variable);
                handler = clause with { Body = RewriteStatements(clause.Body, catchLocals) };
            }
            var cleanup = attempt.Finally is { } finalClause
                ? finalClause with { Body = RewriteStatements(finalClause.Body, ChildScope(locals)) }
                : null;
            return attempt with { Body = body, Catch = handler, Finally = cleanup };
        }

        private static BasicException AlreadyDeclared(string name, SourceSpan span) =>
            new(span, $"'{name}' is already declared in this scope.");

        private static void RequireNewConstant(ConstStmt constant, bool isDeclared)
        {
            if (isDeclared)
                throw AlreadyDeclared(constant.Name, constant.Span);
        }

        private void DeclareConstant(ConstStmt constant, LocalNames topLevel)
        {
            var syntax = unit.Syntax;
            string name = Qualify(constant.Name);
            RequireNewConstant(constant, constants.ContainsKey(name) || topLevel.Contains(constant.Name) ||
                routines.Contains(constant.Name) || enums.Contains(constant.Name) || visibleModules.Contains(constant.Name) ||
                syntax.Classes.Any(type => Names.Equals(type.Name, constant.Name)) ||
                syntax.Records.Any(type => Names.Equals(type.Name, constant.Name)) ||
                syntax.Interfaces.Any(type => Names.Equals(type.Name, constant.Name)));
            constants.Add(name, ConstantValue(constant, topLevel));
        }

        // A constant and a variable of the program itself share one scope, whichever is written first.
        private void RejectVariablesNamedAsConstants(IReadOnlyList<Stmt> statements)
        {
            foreach (var declaration in statements.OfType<DimStmt>())
                if (constants.ContainsKey(Qualify(declaration.Name)))
                    throw AlreadyDeclared(declaration.Name, declaration.Span);
        }

        // The value of a name that means a constant here, or null for any other name.
        private LiteralExpr? FindConstant(string name, SourceSpan span, LocalNames locals)
        {
            var value = locals.Contains(name) ? locals.Constant(name) : constants.GetValueOrDefault(Qualify(name));
            return value is null ? null : value with { Span = span };
        }

        private LiteralExpr ConstantValue(ConstStmt declaration, LocalNames locals)
        {
            object value = Calculate(RewriteExpression(declaration.Value, locals));
            string type = ConstantType(value, declaration.Value.Span);
            if (declaration.TypeName is { } expected)
            {
                string? supported = new[] { "Integer", "Double", "Decimal", "String", "Boolean" }.FirstOrDefault(name => Names.Equals(name, expected));
                if (supported is null)
                    throw InvalidConstantType(declaration.Span);
                if (supported == "Double" && value is long integer)
                    value = (double)integer;
                else if (supported == "Decimal" && value is long whole)
                    value = (decimal)whole;
                else if (supported != type)
                    throw new BasicException(declaration.Value.Span, $"Constant '{declaration.Name}' expects {supported}, but received {type}.");
            }
            return new LiteralExpr(value, declaration.Span);
        }

        private static BasicException InvalidConstantType(SourceSpan span) =>
            new(span, "A constant must be an Integer, Double, Decimal, String or Boolean.");

        private static string ConstantType(object? value, SourceSpan span) => value switch
        {
            long => "Integer",
            double => "Double",
            decimal => "Decimal",
            string => "String",
            bool => "Boolean",
            _ => throw InvalidConstantType(span)
        };

        // Constants are calculated here, before type checking, so this applies the operator rules itself.
        private static object Calculate(Expr expression)
        {
            try
            {
                switch (expression)
                {
                    case LiteralExpr literal:
                        ConstantType(literal.Value, literal.Span);
                        return literal.Value!;
                    case UnaryExpr unary:
                    {
                        object operand = Calculate(unary.Operand);
                        if (unary.Operator == "NOT" ? operand is not bool : operand is not (long or double or decimal))
                            throw new BasicException(unary.Span,
                                $"Operator '{unary.Operator}' does not accept {ConstantType(operand, unary.Span)}.");
                        return Interpreter.Execution.ApplyUnary(unary.Operator, operand, unary.Span);
                    }
                    case BinaryExpr { Operator: "AND" or "OR" or "&" or "+" or "-" or "*" or "/" or "\\" or "MOD" } binary:
                    {
                        object left = Calculate(binary.Left);
                        object right = Calculate(binary.Right);
                        bool accepted = binary.Operator switch
                        {
                            "AND" or "OR" => left is bool && right is bool,
                            "&" => left is string && right is string,
                            "\\" or "MOD" => left is long && right is long,
                            _ => (left is long or double && right is long or double) ||
                                (left is long or decimal && right is long or decimal)
                        };
                        if (!accepted)
                            throw new BasicException(binary.Span, $"Operator '{binary.Operator}' does not accept " +
                                $"{ConstantType(left, binary.Span)} and {ConstantType(right, binary.Span)}.");
                        object result = binary.Operator switch
                        {
                            "AND" => (bool)left && (bool)right,
                            "OR" => (bool)left || (bool)right,
                            _ => Interpreter.Execution.ApplyBinary(binary.Operator, left, right, binary.Span)
                        };
                        // Compiled programs store only finite numbers.
                        return result is double number && !double.IsFinite(number) ? throw new OverflowException() : result;
                    }
                    default:
                        throw new BasicException(expression.Span, "A constant's value can use only literals, " +
                            "constants declared before it and the operators + - * / \\ Mod & And Or Not.");
                }
            }
            catch (Exception error) when (error is OverflowException or DivideByZeroException)
            {
                throw new BasicException(expression.Span,
                    "The value of this constant cannot be calculated, because it divides by zero or is out of range.");
            }
        }

        private Expr RewriteTarget(Expr target, LocalNames locals)
        {
            var rewritten = RewriteExpression(target, locals);
            // A target is a name, member or element, so only a constant becomes a literal.
            if (rewritten is not LiteralExpr)
                return rewritten;
            string name = target is MemberExpr { Receiver: NameExpr module } member ? $"{module.Name}.{member.Name}" : ((NameExpr)target).Name;
            throw AssignedConstant(name, target.Span);
        }

        private static BasicException AssignedConstant(string name, SourceSpan span) =>
            new(span, $"Cannot assign to constant '{name}'.");

        private ForStmt RewriteFor(ForStmt loop, LocalNames locals)
        {
            if (loop.TypeName is null && FindConstant(loop.Variable, loop.Span, locals) is not null)
                throw AssignedConstant(loop.Variable, loop.Span);
            var bodyLocals = ChildScope(locals);
            if (loop.TypeName is not null)
                bodyLocals.Add(loop.Variable);

            return loop with
            {
                TypeName = OptionalTypeName(loop.TypeName, loop.Span),
                Start = RewriteExpression(loop.Start, locals),
                End = RewriteExpression(loop.End, locals),
                Step = OptionalExpression(loop.Step, locals),
                Body = RewriteStatements(loop.Body, bodyLocals)
            };
        }

        private ForEachStmt RewriteForEach(ForEachStmt loop, LocalNames locals)
        {
            var bodyLocals = ChildScope(locals);
            bodyLocals.Add(loop.Variable);
            return loop with
            {
                TypeName = OptionalTypeName(loop.TypeName, loop.Span),
                Collection = RewriteExpression(loop.Collection, locals),
                Body = RewriteStatements(loop.Body, bodyLocals)
            };
        }

        private Expr? OptionalExpression(Expr? expression, LocalNames locals) =>
            expression is null ? null : RewriteExpression(expression, locals);

        private bool IsClosureReceiver(Expr expression) => closureDepth > 0 &&
            (expression is BaseExpr || expression is NameExpr name && Names.Equals(name.Name, "Me"));

        private Expr RewriteExpression(Expr expression, LocalNames locals) => expression switch
        {
            // A compiled module can name a native routine without an import that the loader would see.
            BuiltinNameExpr builtin when Module is not null && OptionalLibraryModules.IsCredentialRoutine(builtin.Name) =>
                throw new BasicException(builtin.Span, $"Only a program can use Credentials, but '{Module}' is a module."),
            NameExpr or BaseExpr when IsClosureReceiver(expression) =>
                throw new BasicException(expression.Span, "An anonymous Function cannot use Me or MyBase."),
            NameExpr name => FindConstant(name.Name, name.Span, locals) ?? expression,
            FunctionRefExpr reference => RewriteFunctionReference(reference, locals),
            ClosureExpr closure => RewriteClosure(closure, locals),
            LiteralExpr or BaseExpr or BuiltinNameExpr => expression,
            MemberExpr member => RewriteMemberAccess(member, locals),
            IndexExpr index => index with
            {
                Receiver = RewriteExpression(index.Receiver, locals),
                Index = RewriteExpression(index.Index, locals)
            },
            CallExpr call => call with
            {
                Callee = RewriteCallee(call.Callee, locals),
                Arguments = call.Arguments.Select(argument => RewriteExpression(argument, locals)).ToArray(),
                TypeArguments = call.TypeArguments?.Select(argument => TypeName(argument, call.Span)).ToArray()
            },
            NewExpr creation => creation with
            {
                TypeName = TypeName(creation.TypeName, creation.Span),
                Arguments = creation.Arguments.Select(argument => RewriteExpression(argument, locals)).ToArray()
            },
            NewArrayExpr creation => creation with
            {
                ElementType = TypeName(creation.ElementType, creation.Span),
                Length = RewriteExpression(creation.Length, locals)
            },
            CastExpr cast => cast with
            {
                Value = RewriteExpression(cast.Value, locals),
                TypeName = TypeName(cast.TypeName, cast.Span)
            },
            UnaryExpr unary => unary with { Operand = RewriteExpression(unary.Operand, locals) },
            BinaryExpr binary => binary with
            {
                Left = RewriteExpression(binary.Left, locals),
                Right = RewriteExpression(binary.Right, locals)
            },
            _ => throw new InvalidOperationException($"Unhandled expression {expression.GetType().Name}.")
        };

        private Expr RewriteFunctionReference(FunctionRefExpr reference, LocalNames locals)
        {
            var (target, typeName, span) = reference;
            int separator = target.IndexOf('.');
            if (separator < 0)
                target = Qualify(target);
            else
            {
                string qualifier = target[..separator];
                if (locals.Contains(qualifier))
                    throw InvalidFunction(target, span);
                RequireVisibleModule(qualifier, span);
            }
            if (activeTypeParameters.Contains(typeName))
                throw InvalidDelegate(typeName, span);
            typeName = TypeName(typeName, span);

            // '$' and '#' cannot occur in source identifiers. Keep the adapter in its
            // creating module even when both the function and signature are imported.
            string adapter = Qualify($"$ref${target.Replace('.', '#')}${typeName.Replace('.', '#')}");
            references ??= new(Names);
            references.TryAdd(adapter, new FunctionRefExpr(target, typeName, span));
            return new CastExpr(new NewExpr(adapter, [], span), typeName, false, span);
        }

        private static BasicException InvalidFunction(string target, SourceSpan span) =>
            new(span, $"AddressOf requires a named non-generic Function, found '{target}'.");

        private static BasicException InvalidDelegate(string typeName, SourceSpan span) =>
            new(span, $"AddressOf requires a delegate signature, found '{typeName}'.");

        private static BasicException InvalidClosureDelegate(string typeName, SourceSpan span) =>
            new(span, $"Anonymous Function requires a delegate signature, found '{typeName}'.");

        private static readonly HashSet<string> CaptureTypes = new(Names)
        {
            "Integer", "Integer?", "Double", "Decimal", "Decimal?", "String", "String?", "Boolean", "DateTime", "Duration"
        };

        private Expr RewriteClosure(ClosureExpr closure, LocalNames locals)
        {
            var (parameters, captures, typeName, body, span) = closure;
            if (activeTypeParameters.Contains(typeName))
                throw InvalidClosureDelegate(typeName, span);
            typeName = TypeName(typeName, span);

            var names = new HashSet<string>(Names);
            foreach (string name in parameters)
                if (!names.Add(name))
                    throw new BasicException(span, $"Duplicate closure parameter '{name}'.");
            foreach (var capture in captures)
            {
                string name = capture.Name;
                if (!names.Add(name))
                    throw new BasicException(capture.Span, $"Duplicate closure parameter or capture '{name}'.");
                if (!locals.Contains(name) || locals.Constant(name) is not null || Names.Equals(name, "Me"))
                    throw new BasicException(capture.Span, $"Closure capture '{name}' requires a visible variable or parameter.");
                if (!CaptureTypes.Contains(capture.TypeName))
                    throw new BasicException(capture.Span, $"Closure capture '{name}' requires a scalar type.");
            }

            // Repeated interactive submissions may use the same source location. Reserve the
            // name before linking the body so nested closures follow their enclosing class.
            string stem = Qualify(FormattableString.Invariant($"{ClosureExpr.AdapterPrefix}{span.Line}${span.Column}"));
            string adapter = stem;
            for (int suffix = 1; !UsedClassNames.Add(adapter); suffix++)
                adapter = FormattableString.Invariant($"{stem}${suffix}");
            closures ??= new(Names);
            closures.Add(adapter, closure);
            closureDepth++;
            try
            {
                closures[adapter] = closure with
                {
                    TypeName = typeName,
                    Body = RewriteStatements(body, new LocalNames(names))
                };
            }
            finally
            {
                closureDepth--;
            }
            var arguments = captures.Select(capture => new NameExpr(capture.Name, capture.Span)).ToArray();
            return new CastExpr(new NewExpr(adapter, arguments, span), typeName, false, span);
        }

        // Resolve after rewriting the whole unit so forward declarations and qualified
        // parameter types compare the same way for source and compiled modules.
        private ProgramSyntax AddAdapters(ProgramSyntax linked)
        {
            var available = earlier.Append(linked);
            var targets = available.SelectMany(unit => unit.Routines).ToLookup(item => item.Name, Names);
            var signatures = available.SelectMany(unit => unit.Interfaces).ToLookup(item => item.Name, Names);
            var classes = linked.Classes.ToList();
            foreach (var (adapter, reference) in references ?? [])
            {
                var (target, typeName, span) = reference;
                var function = targets[target].FirstOrDefault();
                if (function is not { TypeParameters: null, ReturnType: not null })
                    throw InvalidFunction(target, span);
                var invoke = signatures[typeName].FirstOrDefault()?.DelegateSignature() ?? throw InvalidDelegate(typeName, span);
                if (!Names.Equals(function.ReturnType, invoke.ReturnType) ||
                    !function.Parameters.Select(p => p.TypeName).SequenceEqual(invoke.Parameters.Select(p => p.TypeName), Names))
                    throw new BasicException(span, $"Function '{target}' does not match delegate signature '{typeName}'.");

                if (UsedClassNames.Contains(adapter))
                    continue; // A previous interactive submission already defined this adapter.
                var parameters = function.Parameters.Select(parameter => parameter with { Span = span }).ToArray();
                var arguments = parameters.Select(parameter => new NameExpr(parameter.Name, span)).ToArray();
                var call = new CallExpr(new NameExpr(target, span), arguments, span);
                var method = new RoutineDecl("Invoke", Access.Public, parameters, function.ReturnType,
                    [new ReturnStmt(call, span)], span);
                classes.Add(new ClassDecl(adapter, [method], span) { Interfaces = [typeName] });
            }
            foreach (var (adapter, closure) in closures ?? [])
            {
                var invoke = signatures[closure.TypeName].FirstOrDefault()?.DelegateSignature() ??
                    throw InvalidClosureDelegate(closure.TypeName, closure.Span);
                classes.Add(ClosureAdapter(adapter, closure, invoke));
            }
            return linked with { Classes = classes };
        }

        private static ClassDecl ClosureAdapter(string adapter, ClosureExpr closure, RoutineDecl signature)
        {
            var (parameters, captures, typeName, body, span) = closure;
            if (parameters.Count != signature.Parameters.Count)
            {
                string noun = signature.Parameters.Count == 1 ? "parameter" : "parameters";
                throw new BasicException(span, $"Anonymous Function expects {signature.Parameters.Count} {noun} " +
                    $"for delegate signature '{typeName}', but received {parameters.Count}.");
            }

            var members = new List<MemberDecl>();
            var assignments = new List<Stmt>();
            var statements = new List<Stmt>();
            foreach (var (name, type, location) in captures)
            {
                string field = ClosureExpr.CaptureField(name);
                MemberExpr FieldAccess() => new(new NameExpr("Me", location), field, location);
                members.Add(new FieldDecl(field, Access.Private, type, location));
                assignments.Add(new AssignStmt(FieldAccess(), new NameExpr(name, location), location));
                statements.Add(new DimStmt(name, type, FieldAccess(), location));
            }
            statements.AddRange(body);
            var arguments = parameters.Select((name, index) =>
                new Parameter(name, signature.Parameters[index].TypeName, span)).ToArray();
            members.Add(new RoutineDecl("New", Access.Public, captures, null, assignments, span));
            members.Add(new RoutineDecl("Invoke", Access.Public, arguments, signature.ReturnType, statements, span));
            return new ClassDecl(adapter, members, span) { Interfaces = [typeName] };
        }

        // A handler given to Watch is written as an argument, but names a routine in this unit.
        // An argument that is not a local value has no other meaning within a module.
        private Expr RewriteWatchHandler(Expr expression, LocalNames locals)
        {
            if (expression is not CallExpr call)
                return expression;
            int position = call.Callee switch
            {
                BuiltinNameExpr name when FileSystemLibrary.IsWatch(name.Name) => 1,
                MemberExpr member when FileSystemLibrary.IsWatch(member.Name) => 0,
                _ => call.Arguments.Count
            };
            if (position >= call.Arguments.Count || call.Arguments[position] is not NameExpr handler ||
                locals.Contains(handler.Name) || !routines.Contains(handler.Name))
                return expression;
            return call with
            {
                Arguments = call.Arguments.Select((argument, index) =>
                    index == position ? handler with { Name = Qualify(handler.Name) } : argument).ToArray()
            };
        }

        private Expr RewriteAsyncReference(Expr reference, LocalNames locals) =>
            reference is NameExpr name && !IsClosureReceiver(name)
                ? name with { Name = Qualify(name.Name) }
                : RewriteExpression(reference, locals);

        private Expr RewriteCallee(Expr callee, LocalNames locals)
        {
            if (IsClosureReceiver(callee))
                return RewriteExpression(callee, locals);
            if (callee is MemberExpr member && member.Receiver is NameExpr receiver && !locals.Contains(receiver.Name) &&
                bundledModules.Contains(receiver.Name))
            {
                RequireVisibleModule(receiver.Name, receiver.Span);
                string qualified = $"{receiver.Name}.{member.Name}";
                if (!OptionalLibraryModules.IsRoutine(qualified))
                    throw new BasicException(member.Span, $"Module '{receiver.Name}' has no routine '{member.Name}'.");
                return new BuiltinNameExpr(qualified, member.Span);
            }
            if (Module is not null && callee is NameExpr name)
            {
                if (!routines.Contains(name.Name) && StandardLibrary.IsBuiltIn(name.Name))
                    return new BuiltinNameExpr(name.Name, name.Span);

                return name with { Name = Qualify(name.Name) };
            }

            // A routine can have the name of a local constant, as it can have that of a variable.
            return callee is NameExpr ? callee : RewriteExpression(callee, locals);
        }

        private Expr RewriteMemberAccess(MemberExpr member, LocalNames locals)
        {
            if (member.Receiver is NameExpr name && FindConstant(name.Name, name.Span, locals) is { } constant)
                return member with { Receiver = constant };
            if (member.Receiver is NameExpr receiver && !locals.Contains(receiver.Name) && !IsClosureReceiver(receiver))
            {
                if (visibleModules.Contains(receiver.Name))
                {
                    string qualified = $"{receiver.Name}.{member.Name}";
                    return constants.TryGetValue(qualified, out var value)
                        ? value with { Span = member.Span }
                        : new NameExpr(qualified, member.Span);
                }

                if (enums.Contains(receiver.Name))
                    return member with { Receiver = receiver with { Name = Qualify(receiver.Name) } };

                if (knownModules.Contains(receiver.Name))
                    throw NotImported(receiver.Name, receiver.Span);

                // An unresolved member receiver in a module must not fall through
                // to an enumeration belonging to the entry program.
                if (Module is not null)
                    return member with { Receiver = receiver with { Name = Qualify(receiver.Name) } };
            }

            return member with { Receiver = RewriteExpression(member.Receiver, locals) };
        }
    }
}
