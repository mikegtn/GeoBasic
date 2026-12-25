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
        "Integer", "Double", "Boolean", "String", "String?", "DateTime", "Duration", "CsvTable", "JsonValue", "Exception", "HttpResponse", "Nothing", "Void", "List", "Dictionary", "KeyValuePair", "Integer?",
        McpBindings.ServerType, McpBindings.ToolType, McpBindings.PromptType, McpBindings.ResourceType, McpBindings.BinaryType,
        InferenceBindings.ConversationType, InferenceBindings.StreamType, MapBindings.ViewType, MapBindings.LayerType,
        UiBindings.WindowType, UiBindings.ElementType, UiBindings.EventType, UiBindings.CanvasType,
        DatabaseBindings.DatabaseType, DatabaseBindings.QueryType, DatabaseBindings.ValueType, DatabaseBindings.ExpressionType,
        DatabaseBindings.ColumnType, DatabaseBindings.TableType, DatabaseBindings.MigrationType, DatabaseBindings.WindowType,
        ApiType.Name
    };

    public static ProgramSyntax Link(ModuleLoadResult result, IReadOnlySet<string> knownModules,
        IEnumerable<string> existingVariables, IEnumerable<string>? existingEnums = null)
    {
        var modules = knownModules.ToHashSet(Names);
        var units = result.NewModules
            .Select(unit => new UnitLinker(unit, modules, result.BundledModules).Rewrite([], []))
            .ToList();
        var entry = new UnitLinker(result.Entry, modules, result.BundledModules).Rewrite(existingVariables, existingEnums ?? []);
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

    private sealed class UnitLinker(SourceUnit unit, HashSet<string> knownModules, IReadOnlySet<string> bundledModules)
    {
        private readonly HashSet<string> visibleModules = unit.Imports.ToHashSet(Names);
        private readonly HashSet<string> routines = unit.Syntax.Routines.Select(routine => routine.Name).ToHashSet(Names);
        private readonly HashSet<string> enums = unit.Syntax.Enums.Select(declaration => declaration.Name).ToHashSet(Names);

        private string? Module => unit.Syntax.ModuleName;
        private HashSet<string> activeTypeParameters = new(Names);

        public ProgramSyntax Rewrite(IEnumerable<string> existingVariables, IEnumerable<string> existingEnums)
        {
            if (Module is not null)
                visibleModules.Add(Module);
            enums.UnionWith(existingEnums);

            var syntax = unit.Syntax;
            return new ProgramSyntax(
                syntax.Classes.Select(RewriteClass).ToArray(),
                syntax.Routines.Select(routine => RewriteRoutine(routine, isMember: false)).ToArray(),
                RewriteStatements(syntax.Statements, existingVariables.ToHashSet(Names)),
                syntax.Span)
            {
                Records = syntax.Records.Select(RewriteRecord).ToArray(),
                Enums = syntax.Enums.Select(enumeration => enumeration with
                    { Name = DeclareType(enumeration.Name, enumeration.Span) }).ToArray(),
                Interfaces = syntax.Interfaces.Select(RewriteInterface).ToArray()
            };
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
                return name;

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
            Getter = property.Getter is null ? null : RewriteStatements(property.Getter, new HashSet<string>(Names) { "Me" }),
            Setter = property.Setter is null ? null : RewriteStatements(property.Setter, new HashSet<string>(Names) { "Me", "Value" })
        };

        private RoutineDecl RewriteRoutine(RoutineDecl routine, bool isMember)
        {
            if (isMember && routine.TypeParameters is not null && Names.Equals(routine.Name, "New"))
                throw new BasicException(routine.Span, "A constructor cannot declare generic type parameters.");
            var locals = routine.Parameters.Select(parameter => parameter.Name).ToHashSet(Names);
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

        private static HashSet<string> ChildScope(HashSet<string> locals) => new(locals, Names);

        private IReadOnlyList<Stmt> RewriteStatements(IReadOnlyList<Stmt> statements, HashSet<string> locals)
        {
            var rewritten = new List<Stmt>(statements.Count);
            foreach (var statement in statements)
            {
                rewritten.Add(RewriteStatement(statement, locals));

                // As in the checker, the initializer cannot access the variable being declared.
                if (statement is DimStmt declaration)
                    locals.Add(declaration.Name);
            }

            return rewritten;
        }

        private Stmt RewriteStatement(Stmt statement, HashSet<string> locals) => statement switch
        {
            DimStmt declaration => declaration with
            {
                TypeName = OptionalTypeName(declaration.TypeName, declaration.Span),
                Initializer = OptionalExpression(declaration.Initializer, locals)
            },
            AssignStmt assignment => assignment with
            {
                Target = RewriteExpression(assignment.Target, locals),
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
            _ => throw new InvalidOperationException($"Unhandled statement {statement.GetType().Name}.")
        };

        private TryStmt RewriteTry(TryStmt attempt, HashSet<string> locals)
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

        private ForStmt RewriteFor(ForStmt loop, HashSet<string> locals)
        {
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

        private ForEachStmt RewriteForEach(ForEachStmt loop, HashSet<string> locals)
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

        private Expr? OptionalExpression(Expr? expression, HashSet<string> locals) =>
            expression is null ? null : RewriteExpression(expression, locals);

        private Expr RewriteExpression(Expr expression, HashSet<string> locals) => expression switch
        {
            // A compiled module can name a native routine without an import that the loader would see.
            BuiltinNameExpr builtin when Module is not null && OptionalLibraryModules.IsCredentialRoutine(builtin.Name) =>
                throw new BasicException(builtin.Span, $"Only a program can use Credentials, but '{Module}' is a module."),
            LiteralExpr or NameExpr or BaseExpr or BuiltinNameExpr => expression,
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

        // A handler given to Watch is written as an argument, but names a routine in this unit.
        // An argument that is not a local value has no other meaning within a module.
        private Expr RewriteWatchHandler(Expr expression, HashSet<string> locals)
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

        private Expr RewriteAsyncReference(Expr reference, HashSet<string> locals) =>
            reference is NameExpr name
                ? name with { Name = Qualify(name.Name) }
                : RewriteExpression(reference, locals);

        private Expr RewriteCallee(Expr callee, HashSet<string> locals)
        {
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

            return RewriteExpression(callee, locals);
        }

        private Expr RewriteMemberAccess(MemberExpr member, HashSet<string> locals)
        {
            if (member.Receiver is NameExpr receiver && !locals.Contains(receiver.Name))
            {
                if (visibleModules.Contains(receiver.Name))
                    return new NameExpr($"{receiver.Name}.{member.Name}", member.Span);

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
