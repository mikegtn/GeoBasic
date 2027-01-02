using System.Globalization;

namespace GeoBasic.Core;

public sealed class Parser
{
    private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "Dim", "As", "Print", "If", "Then", "Else", "End", "While", "For", "To",
        "Step", "Next", "Each", "In", "Class", "Sub", "Function", "Public", "Private", "Property",
        "ReadOnly", "Get", "Set", "New", "Me", "Return", "Let", "True", "False",
        "Nothing", "And", "Or", "Not", "Mod", "Type", "Enum", "Interface", "Inherits",
        "Implements", "Protected", "Overridable", "Overrides", "MyBase", "Abstract", "Cast", "TryCast",
        "Module", "Import", "Try", "Catch", "Finally", "Throw", "Structure", "Async", "Wait", "Transaction"
    };

    private readonly IReadOnlyList<Token> tokens;
    private readonly string? sourceName;
    private int position;

    private Parser(string source, string? sourceName)
    {
        this.sourceName = sourceName;
        tokens = Lexer.Scan(source, sourceName);
    }

    public static ProgramSyntax Parse(string source) => Parse(source, null);

    public static ProgramSyntax Parse(string source, string? sourceName) =>
        new Parser(source, sourceName).ParseProgram();

    private Token Current => tokens[position];
    private bool AtEnd => Current.Kind == TokenKind.End;
    private bool AtLineEnd => Current.Kind is TokenKind.End or TokenKind.NewLine;
    private bool At(string text) => IsToken(Current, text);

    private static bool IsToken(Token token, string text) =>
        token.Kind is TokenKind.Word or TokenKind.Symbol &&
        string.Equals(token.Text, text, StringComparison.OrdinalIgnoreCase);

    private bool AtPair(string first, string second) =>
        At(first) && position + 1 < tokens.Count && IsToken(tokens[position + 1], second);

    private Token Take()
    {
        if (AtEnd)
            throw Error("Unexpected end of file.");
        return tokens[position++];
    }

    private bool Match(string text)
    {
        if (!At(text))
            return false;
        position++;
        return true;
    }

    private Token Expect(string text)
    {
        if (At(text))
            return Take();
        throw Error($"Expected '{text}'.");
    }

    private static bool IsIdentifier(Token token) => token.Kind == TokenKind.Word && !Keywords.Contains(token.Text);

    private Token Identifier()
    {
        if (!IsIdentifier(Current))
            throw Error("Expected an identifier.");
        return Take();
    }

    private string ParseTypeName()
    {
        var name = ParseConstructedTypeName();
        if (!Match("["))
            return name;

        Expect("]");
        return name + "[]";
    }

    private string ParseConstructedTypeName()
    {
        var name = ParseQualifiedName();
        if (AtPair("(", "Of"))
            name = GenericTypeNames.Format(name, ParseTypeArguments());
        if (Match("?"))
            name += "?";
        return name;
    }

    private IReadOnlyList<string> ParseTypeArguments()
    {
        Expect("(");
        Expect("Of");
        var types = new List<string>();
        do
            types.Add(ParseTypeName());
        while (Match(","));
        Expect(")");
        return types;
    }

    private (IReadOnlyList<string>? Parameters, IReadOnlyDictionary<string, IReadOnlyList<string>>? Constraints) ParseTypeParameters()
    {
        if (!AtPair("(", "Of"))
            return (null, null);

        Expect("(");
        Expect("Of");
        var names = new List<string>();
        var uniqueNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var constraints = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        do
        {
            Token parameter = Identifier();
            if (!uniqueNames.Add(parameter.Text))
                throw new BasicException(parameter.Span, $"Duplicate generic type parameter '{parameter.Text}'.");
            names.Add(parameter.Text);
            if (Match("As"))
                constraints.Add(parameter.Text, ParseTypeConstraints(parameter));
        }
        while (Match(","));
        Expect(")");
        return (names, constraints.Count == 0 ? null : constraints);
    }

    private IReadOnlyList<string> ParseTypeConstraints(Token parameter)
    {
        var requirements = new List<string>();
        if (Match("{"))
        {
            if (At("}"))
                throw Error("Expected a type constraint.");
            do
                requirements.Add(ParseTypeConstraint());
            while (Match(","));
            Expect("}");
        }
        else
            requirements.Add(ParseTypeConstraint());

        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string requirement in requirements)
            if (!unique.Add(requirement))
                throw new BasicException(parameter.Span, $"Duplicate type constraint '{requirement}' for '{parameter.Text}'.");
        if (unique.Contains("Class") && unique.Contains("Structure"))
            throw new BasicException(parameter.Span, $"Class and Structure constraints cannot be combined for '{parameter.Text}'.");
        return requirements;
    }

    private string ParseTypeConstraint()
    {
        if (Match("Class"))
            return "Class";
        if (Match("Structure"))
            return "Structure";
        if (Match("New"))
            return "New";
        if (Current.Kind != TokenKind.Word || Keywords.Contains(Current.Text))
            throw Error("Expected a type constraint.");
        return ParseTypeName();
    }

    private string ParseQualifiedName(bool allowPostfixCall = false)
    {
        var name = Identifier().Text;
        if (allowPostfixCall && At(".") && position + 2 < tokens.Count &&
            IsIdentifier(tokens[position + 1]) && IsToken(tokens[position + 2], "("))
            return name;
        return Match(".") ? name + "." + Identifier().Text : name;
    }

    private BasicException Error(string message) => new(Current.Span, message);
    private BasicException Incomplete(string message) => new(Current.Span, message, true);

    private void SkipLines()
    {
        while (Current.Kind == TokenKind.NewLine)
            position++;
    }

    private void EndLine()
    {
        if (!AtLineEnd)
            throw Error("Expected the end of the line.");
        SkipLines();
    }

    private void CloseBlock(string keyword)
    {
        Expect("End");
        Expect(keyword);
        EndLine();
    }

    private ProgramSyntax ParseProgram()
    {
        var classes = new List<ClassDecl>();
        var records = new List<RecordDecl>();
        var enums = new List<EnumDecl>();
        var interfaces = new List<InterfaceDecl>();
        var routines = new List<RoutineDecl>();
        var statements = new List<Stmt>();
        var imports = new List<ImportDecl>();
        var constants = new List<ConstStmt>();

        SkipLines();
        string? moduleName = null;
        var sourceSpan = new SourceSpan(1, 1) { SourceName = sourceName };
        if (At("Module"))
        {
            sourceSpan = Take().Span;
            moduleName = Identifier().Text;
            EndLine();
        }

        while (At("Import"))
        {
            var span = Take().Span;
            bool isPath = Current.Kind == TokenKind.String;
            var target = isPath ? Take().Text : Identifier().Text;
            EndLine();
            imports.Add(new ImportDecl(target, isPath, span));
        }

        while (!AtEnd && !(moduleName is not null && AtPair("End", "Module")))
        {
            if (At("Class") || At("Abstract"))
                classes.Add(ParseClass());
            else if (At("Type"))
                records.Add(ParseRecord());
            else if (At("Enum"))
                enums.Add(ParseEnum());
            else if (At("Interface"))
                interfaces.Add(ParseInterface());
            else if (AtPair("Delegate", "Function"))
                interfaces.Add(ParseDelegate());
            else if (At("Sub") || At("Function") && !AtPair("Function", "("))
                routines.Add(ParseRoutine(Access.Public, false));
            else if (AtConstant())
                constants.Add(ParseConstant());
            else if (At("Import"))
                throw Error("Import declarations must precede all other declarations and statements.");
            else if (At("Module"))
                throw Error("A module declaration must be the first declaration in its source file.");
            else if (moduleName is not null)
                throw Error("A module may contain declarations but no executable top-level statements.");
            else
                statements.Add(ParseStatement());
        }

        if (moduleName is not null)
        {
            if (AtEnd)
                throw Incomplete("Expected End Module.");
            CloseBlock("Module");
            if (!AtEnd)
                throw Error("A module must be the only module or program in its source file.");
        }

        return new ProgramSyntax(classes, routines, statements, sourceSpan)
        {
            Records = records,
            Enums = enums,
            Interfaces = interfaces,
            ModuleName = moduleName,
            Imports = imports,
            Constants = constants.Count == 0 ? null : constants
        };
    }

    private RecordDecl ParseRecord()
    {
        Token start = Expect("Type");
        Token name = Identifier();
        EndLine();

        var fields = new List<FieldDecl>();
        while (!AtPair("End", "Type"))
        {
            if (AtEnd)
                throw Incomplete("Expected End Type.");
            Token field = Identifier();
            Expect("As");
            string type = ParseTypeName();
            EndLine();
            fields.Add(new FieldDecl(field.Text, Access.Public, type, field.Span));
        }

        CloseBlock("Type");
        return new RecordDecl(name.Text, fields, start.Span);
    }

    private EnumDecl ParseEnum()
    {
        Token start = Expect("Enum");
        Token name = Identifier();
        EndLine();

        var members = new List<EnumMemberDecl>();
        while (!AtPair("End", "Enum"))
        {
            if (AtEnd)
                throw Incomplete("Expected End Enum.");
            Token member = Identifier();
            long value;
            if (Match("="))
            {
                value = ParseEnumValue();
            }
            else
            {
                try
                {
                    value = members.Count == 0 ? 0 : checked(members[^1].Value + 1);
                }
                catch (OverflowException)
                {
                    throw new BasicException(member.Span, "Implicit enum value overflows the Integer range.");
                }
            }

            EndLine();
            members.Add(new EnumMemberDecl(member.Text, value, member.Span));
        }

        CloseBlock("Enum");
        return new EnumDecl(name.Text, members, start.Span);
    }

    private long ParseEnumValue()
    {
        Token start = Current;
        string sign = Match("-") ? "-" : Match("+") ? "+" : "";
        if (Current.Kind != TokenKind.Number)
            throw Error("Expected an integer literal for the enum value.");

        var literal = Take();
        if (!long.TryParse(sign + literal.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value))
            throw new BasicException(start.Span, "Enum values must be signed 64-bit integer literals.");
        return value;
    }

    private ClassDecl ParseClass()
    {
        Token start = Current;
        bool isAbstract = Match("Abstract");
        Expect("Class");
        Token name = Identifier();
        var (typeParameters, typeConstraints) = ParseTypeParameters();
        string? baseTypeName = Match("Inherits") ? ParseConstructedTypeName() : null;
        var interfaces = new List<string>();
        if (Match("Implements"))
        {
            do
            {
                interfaces.Add(ParseConstructedTypeName());
            }
            while (Match(","));
        }
        EndLine();

        var members = new List<MemberDecl>();
        while (!AtPair("End", "Class"))
        {
            if (AtEnd)
                throw Incomplete("Expected End Class.");

            members.Add(ParseMember());
        }

        CloseBlock("Class");
        return new ClassDecl(name.Text, members, start.Span)
        {
            IsAbstract = isAbstract,
            TypeParameters = typeParameters,
            TypeConstraints = typeConstraints,
            BaseTypeName = baseTypeName,
            Interfaces = interfaces
        };
    }

    private InterfaceDecl ParseDelegate()
    {
        var start = Take();
        var signature = ParseRoutine(Access.Public, false, signatureOnly: true);
        if (signature.TypeParameters is not null)
            throw new BasicException(start.Span, "A delegate signature cannot be generic.");
        return new InterfaceDecl(signature.Name, [signature with { Name = "Invoke" }], start.Span);
    }

    private InterfaceDecl ParseInterface()
    {
        Token start = Expect("Interface");
        Token name = Identifier();
        var (typeParameters, typeConstraints) = ParseTypeParameters();
        var baseInterfaces = new List<string>();
        if (Match("Inherits"))
        {
            do
            {
                baseInterfaces.Add(ParseConstructedTypeName());
            }
            while (Match(","));
        }
        EndLine();

        var members = new List<MemberDecl>();
        while (!AtPair("End", "Interface"))
        {
            if (AtEnd)
                throw Incomplete("Expected End Interface.");

            Match("Public");
            if (At("Sub") || At("Function"))
                members.Add(ParseRoutine(Access.Public, false, signatureOnly: true));
            else
            {
                bool readOnly = Match("ReadOnly");
                if (!At("Property"))
                    throw Error("Expected a Sub, Function or Property declaration in the interface.");
                members.Add(ParseProperty(Access.Public, readOnly, signatureOnly: true));
            }
        }

        CloseBlock("Interface");
        return new InterfaceDecl(name.Text, members, start.Span)
        {
            TypeParameters = typeParameters,
            TypeConstraints = typeConstraints,
            BaseInterfaces = baseInterfaces
        };
    }

    private MemberDecl ParseMember()
    {
        Access access;
        if (Match("Public"))
            access = Access.Public;
        else if (Match("Protected"))
            access = Access.Protected;
        else if (Match("Private"))
            access = Access.Private;
        else
            throw Error("Expected Public, Protected or Private class member.");

        VirtualKind virtualKind = VirtualKind.None;
        if (Match("Overridable"))
            virtualKind = VirtualKind.Overridable;
        else if (Match("Overrides"))
            virtualKind = VirtualKind.Overrides;
        else if (Match("Abstract"))
            virtualKind = VirtualKind.Abstract;

        bool signatureOnly = virtualKind == VirtualKind.Abstract;

        if (At("Sub") || At("Function"))
            return ParseRoutine(access, true, signatureOnly) with { VirtualKind = virtualKind };

        bool readOnly = Match("ReadOnly");
        if (At("Property"))
            return ParseProperty(access, readOnly, signatureOnly) with { VirtualKind = virtualKind };

        if (readOnly)
            throw Error("Expected Property after ReadOnly.");
        if (virtualKind != VirtualKind.None)
            throw Error("Fields cannot be Overridable, Overrides or Abstract.");

        Token name = Identifier();
        Expect("As");
        string type = ParseTypeName();
        EndLine();
        return new FieldDecl(name.Text, access, type, name.Span);
    }

    private PropertyDecl ParseProperty(Access access, bool readOnly, bool signatureOnly = false)
    {
        Token start = Expect("Property");
        Token name = Identifier();
        Expect("As");
        string type = ParseTypeName();
        EndLine();

        if (signatureOnly)
            return new PropertyDecl(name.Text, access, type, readOnly, null, null, start.Span);

        IReadOnlyList<Stmt>? getter = null;
        IReadOnlyList<Stmt>? setter = null;

        if (At("Get") || At("Set") || AtPair("End", "Property"))
        {
            while (!AtPair("End", "Property"))
            {
                if (AtEnd)
                    throw Incomplete("Expected End Property.");

                if (At("Get"))
                {
                    if (getter is not null)
                        throw Error("A property can have only one Get accessor.");
                    Take();
                    EndLine();
                    getter = ParseBlock(() => AtPair("End", "Get"), "End Get");
                    CloseBlock("Get");
                }
                else if (At("Set"))
                {
                    if (readOnly)
                        throw Error("A read-only property cannot have a Set accessor.");
                    if (setter is not null)
                        throw Error("A property can have only one Set accessor.");
                    Take();
                    EndLine();
                    setter = ParseBlock(() => AtPair("End", "Set"), "End Set");
                    CloseBlock("Set");
                }
                else
                {
                    throw Error("Expected Get, Set or End Property.");
                }
            }

            if (getter is null)
                throw Error("A custom property requires a Get accessor.");
            if (!readOnly && setter is null)
                throw Error("A writable custom property requires a Set accessor.");

            CloseBlock("Property");
        }

        if (readOnly && getter is null)
        {
            if (AtEnd)
                throw new BasicException(start.Span, "A read-only property requires an explicit Get accessor.", true);
            throw new BasicException(start.Span, "A read-only property requires an explicit Get accessor.");
        }

        return new PropertyDecl(name.Text, access, type, readOnly, getter, setter, start.Span);
    }

    private IReadOnlyList<Parameter> ParseParameters()
    {
        Expect("(");
        var parameters = new List<Parameter>();

        if (!At(")"))
        {
            do
            {
                Token parameter = Identifier();
                Expect("As");
                string type = ParseTypeName();
                parameters.Add(new Parameter(parameter.Text, type, parameter.Span));
            }
            while (Match(","));
        }

        Expect(")");
        return parameters;
    }

    private RoutineDecl ParseRoutine(Access access, bool inClass, bool signatureOnly = false)
    {
        Token start = Take();
        bool isFunction = IsToken(start, "Function");
        Token name = inClass && !isFunction && At("New") ? Take() : Identifier();
        var (typeParameters, typeConstraints) = ParseTypeParameters();
        if (typeParameters is not null && IsToken(name, "New"))
            throw new BasicException(name.Span, "A constructor cannot declare generic type parameters.");

        var parameters = ParseParameters();
        string? returnType = null;
        if (isFunction)
        {
            Expect("As");
            returnType = ParseTypeName();
        }
        EndLine();

        if (signatureOnly)
            return new RoutineDecl(name.Text, access, parameters, returnType, [], start.Span)
            {
                TypeParameters = typeParameters,
                TypeConstraints = typeConstraints
            };

        string kind = isFunction ? "Function" : "Sub";
        var body = ParseBlock(() => AtPair("End", kind), $"End {kind}");
        CloseBlock(kind);

        return new RoutineDecl(name.Text, access, parameters, returnType, body, start.Span)
        {
            TypeParameters = typeParameters,
            TypeConstraints = typeConstraints
        };
    }

    private IReadOnlyList<Stmt> ParseBlock(Func<bool> finished, string expected)
    {
        var statements = new List<Stmt>();
        SkipLines();
        while (!finished())
        {
            if (AtEnd)
                throw Incomplete($"Expected {expected}.");
            statements.Add(ParseStatement());
        }
        return statements;
    }

    private Stmt ParseStatement()
    {
        Token start = Current;
        if (Match("Dim"))
            return ParseDim(start);

        if (Match("Print"))
        {
            Expr value = ParseExpression();
            EndLine();
            return new PrintStmt(value, start.Span);
        }

        if (Match("Return"))
        {
            Expr? value = AtLineEnd ? null : ParseExpression();
            EndLine();
            return new ReturnStmt(value, start.Span);
        }

        if (Match("Throw"))
        {
            Expr? value = AtLineEnd ? null : ParseExpression();
            EndLine();
            return new ThrowStmt(value, start.Span);
        }

        if (Match("Async"))
            return ParseAsync(start, false);
        if (Match("Wait"))
            return ParseAsync(start, true);
        if (Match("Try"))
            return ParseTry(start);
        if (Match("Transaction"))
            return ParseTransaction(start);
        if (Match("If"))
            return ParseIf(start);
        if (AtPair("Select", "Case"))
            return ParseSelectCase(start);
        if (Match("While"))
            return ParseWhile(start);
        if (Match("For"))
            return ParseFor(start);
        if (AtConstant())
            return ParseConstant();
        if (AtLoopControl("Exit"))
            return new ExitStmt(ParseLoopControl("Exit"), start.Span);
        if (AtLoopControl("Continue"))
            return new ContinueStmt(ParseLoopControl("Continue"), start.Span);
        if (AtElseIf())
            throw Error("ElseIf must follow the Then part of an If block.");

        bool explicitLet = Match("Let");
        Expr target = ParsePostfix();
        if (Match("="))
        {
            if (target is not (NameExpr or MemberExpr or IndexExpr))
                throw new BasicException(target.Span, "Expected a variable, member or array element as the assignment target.");
            Expr value = ParseExpression();
            EndLine();
            return new AssignStmt(target, value, start.Span);
        }

        if (Current is { Kind: TokenKind.Symbol, Text: "+=" or "-=" or "*=" or "/=" or "&=" })
            return ParseShorthandAssignment(start, target);

        if (explicitLet || target is not CallExpr)
            throw new BasicException(start.Span, "Expected an assignment or a routine call.");
        EndLine();
        return new ExprStmt(target, start.Span);
    }

    private AsyncStmt ParseAsync(Token start, bool isWait)
    {
        string operation = isWait ? "Wait" : "Async";
        Expect("(");
        Expr sender = ParsePostfix();
        if (sender is not (NameExpr or MemberExpr or CallExpr))
            throw new BasicException(sender.Span, $"{operation} sender must be a routine or method call or name.");
        Expect("As");
        string resultType = ParseTypeName();
        Expect(",");
        Expr handler = ParseAsyncReference(operation, "handler");
        Expr? timeout = isWait && Match(",") ? ParseExpression() : null;
        Expect(")");
        EndLine();
        return new AsyncStmt(sender, resultType, handler, start.Span) { IsWait = isWait, Timeout = timeout };
    }

    private Expr ParseAsyncReference(string operation, string role)
    {
        Expr reference = ParsePostfix();
        if (reference is not (NameExpr or MemberExpr))
            throw new BasicException(reference.Span, $"{operation} {role} must be a routine or method name without arguments.");
        return reference;
    }

    private DimStmt ParseDim(Token start)
    {
        Token name = Identifier();
        string? type = Match("As") ? ParseTypeName() : null;
        Expr? initializer = Match("=") ? ParseExpression() : null;

        if (type is null && initializer is null)
            throw new BasicException(start.Span, "A Dim declaration requires a type or an initializer.");

        EndLine();
        return new DimStmt(name.Text, type, initializer, start.Span);
    }

    private Stmt ParseShorthandAssignment(Token start, Expr target)
    {
        if (target is not (NameExpr or MemberExpr or IndexExpr))
            throw new BasicException(target.Span, "Expected a variable, member or array element as the assignment target.");
        Token op = Take();
        Expr value = ParseExpression();
        EndLine();

        // Lower to an ordinary assignment. A call or calculation within the target
        // is stored first, so that it happens once although the target is read and written.
        var body = new List<Stmt>();
        target = HoldTarget(target);
        body.Add(new AssignStmt(target, new BinaryExpr(target, op.Text[..1], value, op.Span), start.Span));
        return body.Count == 1 ? body[0] : new IfStmt(new LiteralExpr(true, start.Span), body, [], start.Span);

        Expr HoldTarget(Expr part) => part switch
        {
            MemberExpr member => member with { Receiver = HoldTarget(member.Receiver) },
            IndexExpr index => index with
            {
                Receiver = HoldTarget(index.Receiver),
                Index = index.Index is NameExpr or LiteralExpr ? index.Index : Hold(index.Index)
            },
            NameExpr or BaseExpr => part,
            _ => Hold(part)
        };

        NameExpr Hold(Expr part)
        {
            string temporary = FormattableString.Invariant($"$update_{start.Span.Line}_{start.Span.Column}_{body.Count}");
            body.Add(new DimStmt(temporary, null, part, part.Span));
            return new NameExpr(temporary, part.Span);
        }
    }

    // The statement words below are not reserved. They were ordinary names before 0.48,
    // so each is recognised only where a name could not begin a statement.
    private bool AtConstant() => At("Const") && tokens[position + 1].Kind == TokenKind.Word;

    private ConstStmt ParseConstant()
    {
        Token start = Take();
        Token name = Identifier();
        string? type = Match("As") ? ParseTypeName() : null;
        if (!Match("="))
            throw new BasicException(start.Span, "A Const declaration requires a value.");
        Expr value = ParseExpression();
        EndLine();
        return new ConstStmt(name.Text, type, value, start.Span);
    }

    private bool AtLoopControl(string word) =>
        At(word) && tokens[position + 1].Kind is TokenKind.Word or TokenKind.NewLine or TokenKind.End;

    private string ParseLoopControl(string word)
    {
        Token start = Take();
        string? loop = Match("For") ? "For" : Match("While") ? "While" : null;
        if (loop is null)
            throw new BasicException(start.Span, $"Expected {word} For or {word} While. Use Return to leave a routine.");
        EndLine();
        return loop;
    }

    private bool AtElseIf()
    {
        if (!At("ElseIf"))
            return false;
        Token next = tokens[position + 1];
        if (next.Kind != TokenKind.Symbol || next.Text is not ("(" or "=" or "." or "[" or "+=" or "-=" or "*=" or "/=" or "&="))
            return next.Kind is not (TokenKind.NewLine or TokenKind.End);
        // Only a condition can be followed by Then, which is a reserved word.
        for (int index = position + 1; tokens[index].Kind is not (TokenKind.NewLine or TokenKind.End); index++)
            if (IsToken(tokens[index], "Then"))
                return true;
        return false;
    }

    private Stmt ParseIf(Token start)
    {
        var clauses = new List<IfStmt>();
        IReadOnlyList<Stmt> fallback = [];
        Token clause = start;
        while (true)
        {
            Expr condition = ParseExpression();
            Expect("Then");
            EndLine();
            clauses.Add(new IfStmt(condition,
                ParseBlock(() => At("Else") || AtElseIf() || AtPair("End", "If"), "End If"), [], clause.Span));

            clause = Current;
            if (AtElseIf() || AtPair("Else", "If"))
            {
                if (Take().Text.Equals("Else", StringComparison.OrdinalIgnoreCase))
                    Take();
                continue;
            }
            if (Match("Else"))
            {
                EndLine();
                fallback = ParseBlock(() => AtElseIf() || AtPair("End", "If"), "End If");
                if (AtElseIf())
                    throw Error("Else must be the final clause in an If block, so ElseIf cannot follow it.");
            }
            break;
        }
        CloseBlock("If");

        if (clauses.Count <= InlineClauseLimit)
            return (IfStmt)NestClauses(clauses, fallback)[0];
        var body = new List<Stmt>();
        AddFlatClauses(body, clauses, fallback,
            FormattableString.Invariant($"$if_{start.Span.Line}_{start.Span.Column}_case"), start.Span);
        return ClauseScope(body, "Invalid If dispatch.", start.Span);
    }

    private Stmt ParseSelectCase(Token start)
    {
        Expect("Select");
        Expect("Case");
        Expr selector = ParseExpression();
        EndLine();
        SkipLines();
        if (AtEnd) throw Incomplete("Expected Case or End Select.");
        if (!At("Case")) throw Error("Select Case requires at least one Case clause.");

        string temporary = FormattableString.Invariant($"$select_{start.Span.Line}_{start.Span.Column}");
        Expr Compare(Expr value) => new BinaryExpr(new NameExpr(temporary, value.Span), "=", value, value.Span);
        bool AtBoundary() => At("Case") || At("End");

        var cases = new List<IfStmt>();
        IReadOnlyList<Stmt> fallback = [];
        while (At("Case"))
        {
            Token clause = Take();
            if (Match("Else"))
            {
                EndLine();
                fallback = ParseBlock(AtBoundary, "Case or End Select");
                if (At("Case")) throw Error("Case Else must be the final clause in Select Case.");
                break;
            }

            var alternatives = new List<Expr> { Compare(ParseExpression()) };
            while (Match(","))
                alternatives.Add(Compare(ParseExpression()));
            Expr CombineAlternatives(int first, int end)
            {
                if (end - first == 1) return alternatives[first];
                int middle = first + (end - first) / 2;
                return new BinaryExpr(CombineAlternatives(first, middle), "OR",
                    CombineAlternatives(middle, end), clause.Span);
            }
            EndLine();
            cases.Add(new IfStmt(CombineAlternatives(0, alternatives.Count),
                ParseBlock(AtBoundary, "Case or End Select"), [], clause.Span));
        }
        CloseBlock("Select");

        return LowerSelectCase(selector, temporary, cases, fallback, start.Span);
    }

    private static IfStmt LowerSelectCase(Expr selector, string temporary, IReadOnlyList<IfStmt> cases,
        IReadOnlyList<Stmt> fallback, SourceSpan span)
    {
        // Lower to existing scoped statements so both compilers use the same portable bytecode.
        var body = new List<Stmt> { new DimStmt(temporary, null, selector, span) };
        if (cases.Count <= InlineClauseLimit)
            body.AddRange(NestClauses(cases, fallback));
        else
            AddFlatClauses(body, cases, fallback, temporary + "_case", span);
        return ClauseScope(body, "Invalid Select Case dispatch.", span);
    }

    private const int InlineClauseLimit = 32;

    private static IReadOnlyList<Stmt> NestClauses(IReadOnlyList<IfStmt> clauses, IReadOnlyList<Stmt> fallback)
    {
        for (int index = clauses.Count - 1; index >= 0; index--)
            fallback = [clauses[index] with { Else = fallback }];
        return fallback;
    }

    // A long list of clauses must not create an arbitrarily deep metadata tree.
    // Find the first matching clause lazily, then dispatch using a balanced tree.
    private static void AddFlatClauses(List<Stmt> body, IReadOnlyList<IfStmt> clauses,
        IReadOnlyList<Stmt> fallback, string selected, SourceSpan span)
    {
        Expr TestIndex(string op, int value, SourceSpan location) =>
            new BinaryExpr(new NameExpr(selected, location), op, new LiteralExpr((long)value, location), location);

        body.Add(new DimStmt(selected, null, new LiteralExpr(-1L, span), span));
        for (int index = 0; index < clauses.Count; index++)
        {
            var clause = clauses[index];
            var condition = new BinaryExpr(TestIndex("=", -1, clause.Span), "AND", clause.Condition, clause.Span);
            var remember = new AssignStmt(new NameExpr(selected, clause.Span),
                new LiteralExpr((long)index, clause.Span), clause.Span);
            body.Add(new IfStmt(condition, [remember], [], clause.Span));
        }

        IReadOnlyList<Stmt> Dispatch(int first, int end)
        {
            if (end - first == 1) return clauses[first].Then;
            int middle = first + (end - first) / 2;
            return [new IfStmt(TestIndex("<", middle, span), Dispatch(first, middle), Dispatch(middle, end), span)];
        }

        body.Add(new IfStmt(TestIndex(">=", 0, span), Dispatch(0, clauses.Count), fallback, span));
    }

    // The scope always executes. The unreachable throw lets the existing return analysis
    // determine whether every real path through the clauses returns.
    private static IfStmt ClauseScope(IReadOnlyList<Stmt> body, string unreachable, SourceSpan span) =>
        new(new LiteralExpr(true, span), body, [new ThrowStmt(new LiteralExpr(unreachable, span), span)], span);

    private bool AtTryBoundary() => At("Catch") || At("Finally") || AtPair("End", "Try");

    private TryStmt ParseTry(Token start)
    {
        EndLine();
        var body = ParseBlock(AtTryBoundary, "Catch, Finally or End Try");
        CatchClause? handler = null;
        FinallyClause? cleanup = null;

        if (At("Catch"))
        {
            var span = Take().Span;
            string? variable = null;
            if (!AtLineEnd)
            {
                variable = Identifier().Text;
                if (Match("As"))
                {
                    var typeSpan = Current.Span;
                    if (!ParseTypeName().Equals("Exception", StringComparison.OrdinalIgnoreCase))
                        throw new BasicException(typeSpan, "Catch requires the built-in Exception type.");
                }
            }
            EndLine();
            handler = new CatchClause(variable, ParseBlock(AtTryBoundary, "Finally or End Try"), span);
            if (At("Catch"))
                throw Error("Try permits only one Catch clause.");
        }

        if (At("Finally"))
        {
            var span = Take().Span;
            EndLine();
            cleanup = new FinallyClause(ParseBlock(AtTryBoundary, "End Try"), span);
            if (At("Catch"))
                throw Error("Catch must occur before Finally.");
            if (At("Finally"))
                throw Error("Try permits only one Finally clause.");
        }

        if (handler is null && cleanup is null)
            throw Error("Try requires Catch or Finally.");
        CloseBlock("Try");
        return new TryStmt(body, handler, cleanup, start.Span);
    }

    private WhileStmt ParseWhile(Token start)
    {
        Expr condition = ParseExpression();
        EndLine();

        var body = ParseBlock(() => AtPair("End", "While"), "End While");
        CloseBlock("While");
        return new WhileStmt(condition, body, start.Span);
    }

    private TransactionStmt ParseTransaction(Token start)
    {
        EndLine();

        var body = ParseBlock(() => AtPair("End", "Transaction"), "End Transaction");
        CloseBlock("Transaction");
        return new TransactionStmt(body, start.Span);
    }

    private Stmt ParseFor(Token start)
    {
        if (Match("Each"))
            return ParseForEach(start);
        Token name = Identifier();
        string? type = Match("As") ? ParseTypeName() : null;
        Expect("=");
        Expr from = ParseExpression();
        Expect("To");
        Expr to = ParseExpression();
        Expr? step = Match("Step") ? ParseExpression() : null;
        EndLine();

        var body = ParseBlock(() => At("Next"), "Next");
        Expect("Next");

        if (!AtLineEnd)
        {
            Token closingName = Identifier();
            if (!string.Equals(name.Text, closingName.Text, StringComparison.OrdinalIgnoreCase))
                throw new BasicException(closingName.Span, $"Expected Next {name.Text}.");
        }

        EndLine();
        return new ForStmt(name.Text, type, from, to, step, body, start.Span);
    }

    private ForEachStmt ParseForEach(Token start)
    {
        Token name = Identifier();
        string? type = Match("As") ? ParseTypeName() : null;
        Expect("In");
        Expr collection = ParseExpression();
        EndLine();
        var body = ParseBlock(() => At("Next"), "Next");
        Expect("Next");
        if (!AtLineEnd)
        {
            Token closingName = Identifier();
            if (!string.Equals(name.Text, closingName.Text, StringComparison.OrdinalIgnoreCase))
                throw new BasicException(closingName.Span, $"Expected Next {name.Text}.");
        }
        EndLine();
        return new ForEachStmt(name.Text, type, collection, body, start.Span);
    }

    private Expr ParseExpression(int minimumPrecedence = 1)
    {
        Expr left = ParseUnary();
        while (TryPrecedence(Current, out int precedence) && precedence >= minimumPrecedence)
        {
            Token op = Take();
            Expr right = ParseExpression(precedence + 1);
            left = new BinaryExpr(left, op.Text.ToUpperInvariant(), right, op.Span);
        }
        return left;
    }

    private static bool TryPrecedence(Token token, out int precedence)
    {
        precedence = token.Kind switch
        {
            TokenKind.Word => token.Text.ToUpperInvariant() switch
            {
                "OR" => 1,
                "AND" => 2,
                "MOD" => 6,
                _ => 0
            },
            TokenKind.Symbol => token.Text switch
            {
                "=" or "<>" or "<" or ">" or "<=" or ">=" => 3,
                "&" => 4,
                "+" or "-" => 5,
                "*" or "/" or "\\" => 6,
                _ => 0
            },
            _ => 0
        };
        return precedence != 0;
    }

    private Expr ParseUnary()
    {
        if (At("+") || At("-") || At("Not"))
        {
            Token op = Take();
            if (IsToken(op, "-") && Current.Kind == TokenKind.Number &&
                ulong.TryParse(Current.Text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong magnitude) &&
                magnitude == 9223372036854775808UL)
            {
                Take();
                return new LiteralExpr(long.MinValue, op.Span);
            }

            return new UnaryExpr(op.Text.ToUpperInvariant(), ParseUnary(), op.Span);
        }

        return ParsePostfix();
    }

    private Expr ParsePostfix()
    {
        Expr expression = ParsePrimary();

        while (true)
        {
            if (Match("."))
            {
                // These native schema and expression member names remain
                // reserved keywords in declarations and variable names.
                Token member = (expression is BaseExpr && At("New")) || At("Type") ||
                    At("And") || At("Or") || At("Not") || At("In") || At("Get") ? Take() : Identifier();
                expression = new MemberExpr(expression, member.Text, member.Span);
            }
            else if (At("("))
            {
                var typeArguments = AtPair("(", "Of") ? ParseTypeArguments() : null;
                var arguments = ParseArguments();
                expression = new CallExpr(expression, arguments, expression.Span) { TypeArguments = typeArguments };
            }
            else if (At("["))
            {
                Token bracket = Take();
                Expr index = ParseExpression();
                Expect("]");
                expression = new IndexExpr(expression, index, bracket.Span);
            }
            else
            {
                return expression;
            }
        }
    }

    private IReadOnlyList<Expr> ParseArguments()
    {
        Expect("(");
        var arguments = new List<Expr>();
        if (!At(")"))
        {
            do
            {
                arguments.Add(ParseExpression());
            }
            while (Match(","));
        }

        Expect(")");
        return arguments;
    }

    // $"Platform {number}" means "Platform " & ToStr(number), with the ToStr of the library.
    private Expr ParseText()
    {
        Token piece = Take();
        SourceSpan opening = piece.Span;
        Expr? text = piece.Text.Length > 0 ? new LiteralExpr(piece.Text, opening) : null;
        do
        {
            SourceSpan start = Current.Span;
            if (AtTextPiece())
                throw Error("Expected an expression between { and }.");
            Add(new CallExpr(new BuiltinNameExpr("ToStr", start), [ParseExpression()], start));
            if (!AtTextPiece())
                throw Error($"Expected }} after the expression, but received '{Current.Text}'.");
            piece = Take();
            if (piece.Text.Length > 0)
                Add(new LiteralExpr(piece.Text, piece.Span));
        }
        while (piece.Kind == TokenKind.TextMiddle);
        return text!;

        void Add(Expr part) => text = text is null ? part : new BinaryExpr(text, "&", part, opening);
    }

    private bool AtTextPiece() => Current.Kind is TokenKind.TextMiddle or TokenKind.TextEnd;

    private ClosureExpr ParseClosure(SourceSpan span)
    {
        Expect("(");
        var parameters = new List<string>();
        if (!At(")"))
        {
            do
                parameters.Add(Identifier().Text);
            while (Match(","));
        }
        Expect(")");
        Expect("Captures");
        var captures = ParseParameters();
        Expect("As");
        string typeName = ParseQualifiedName();
        EndLine();
        var body = ParseBlock(() => AtPair("End", "Function"), "End Function");
        // The enclosing expression may continue with a member call or another argument.
        Expect("End");
        Expect("Function");
        return new ClosureExpr(parameters, captures, typeName, body, span);
    }

    private Expr ParsePrimary()
    {
        Token token = Current;

        if (token.Kind == TokenKind.Number)
        {
            Take();
            return ParseNumber(token);
        }

        if (token.Kind == TokenKind.String)
        {
            Take();
            return new LiteralExpr(token.Text, token.Span);
        }

        if (token.Kind == TokenKind.TextStart)
            return ParseText();

        if (Match("True"))
            return new LiteralExpr(true, token.Span);
        if (Match("False"))
            return new LiteralExpr(false, token.Span);
        if (Match("Nothing"))
            return new LiteralExpr(null, token.Span);
        if (Match("Me"))
            return new NameExpr(token.Text, token.Span);
        if (Match("MyBase"))
            return new BaseExpr(token.Span);
        if (Match("Function"))
            return ParseClosure(token.Span);

        if (At("AddressOf") && IsIdentifier(tokens[position + 1]))
        {
            Take();
            var target = ParseQualifiedName();
            Expect("As");
            return new FunctionRefExpr(target, ParseQualifiedName(allowPostfixCall: true), token.Span);
        }

        if (Match("Cast") || Match("TryCast"))
        {
            Expect("(");
            Expr value = ParseExpression();
            Expect(",");
            string type = ParseTypeName();
            Expect(")");
            return new CastExpr(value, type, IsToken(token, "TryCast"), token.Span);
        }

        if (Match("New"))
        {
            string type = ParseConstructedTypeName();
            if (Match("["))
            {
                Expr length = ParseExpression();
                Expect("]");
                return new NewArrayExpr(type, length, token.Span);
            }

            return new NewExpr(type, ParseArguments(), token.Span);
        }

        if (Match("("))
        {
            Expr expression = ParseExpression();
            Expect(")");
            return expression;
        }

        if (IsIdentifier(token))
            return new NameExpr(Take().Text, token.Span);

        throw Error("Expected an expression.");
    }

    private static LiteralExpr ParseNumber(Token token)
    {
        if (token.Text[^1] is 'D' or 'd')
        {
            if (DecimalSupport.TryParse(token.Text[..^1], out decimal amount))
                return new LiteralExpr(amount, token.Span);
            throw new BasicException(token.Span, "Decimal literal is invalid or outside the supported range.");
        }

        if (token.Text.Contains('.') || token.Text.Contains('e', StringComparison.OrdinalIgnoreCase))
        {
            if (double.TryParse(token.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) &&
                double.IsFinite(value))
                return new LiteralExpr(value, token.Span);
            throw new BasicException(token.Span, "Double literal is outside the supported range.");
        }

        if (long.TryParse(token.Text, NumberStyles.None, CultureInfo.InvariantCulture, out long integer))
            return new LiteralExpr(integer, token.Span);

        throw new BasicException(token.Span, "Integer literal is outside the signed 64-bit range.");
    }
}
