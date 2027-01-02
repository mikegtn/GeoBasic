namespace GeoBasic.Core;

public readonly record struct SourceSpan(int Line, int Column)
{
    public string? SourceName { get; init; }
    public override string ToString() => $"{Line}:{Column}";
}

public class BasicException : Exception
{
    public SourceSpan Span { get; }
    public bool IsIncomplete { get; }

    public BasicException(SourceSpan span, string message) : this(span, message, false) { }

    public BasicException(SourceSpan span, string message, bool isIncomplete) : base(message)
    {
        Span = span;
        IsIncomplete = isIncomplete;
    }
}

public abstract record SyntaxNode(SourceSpan Span);
public sealed record ProgramSyntax(
    IReadOnlyList<ClassDecl> Classes,
    IReadOnlyList<RoutineDecl> Routines,
    IReadOnlyList<Stmt> Statements,
    SourceSpan Span) : SyntaxNode(Span)
{
    public IReadOnlyList<RecordDecl> Records { get; init; } = [];
    public IReadOnlyList<EnumDecl> Enums { get; init; } = [];
    public IReadOnlyList<InterfaceDecl> Interfaces { get; init; } = [];
    public string? ModuleName { get; init; }
    public IReadOnlyList<ImportDecl> Imports { get; init; } = [];
    // File-level constants. Linking replaces every use with the value, so only a module keeps them.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ConstStmt>? Constants { get; init; }
}

public enum Access { Public, Private, Protected }
public enum VirtualKind { None, Overridable, Overrides, Abstract }
public sealed record Parameter(string Name, string TypeName, SourceSpan Span) : SyntaxNode(Span);
public sealed record ClassDecl(string Name, IReadOnlyList<MemberDecl> Members, SourceSpan Span) : SyntaxNode(Span)
{
    // Native declarations are created only by the runtime; this flag is not persisted.
    internal bool IsNativeApi { get; init; }
    public IReadOnlyList<MemberDecl> Members { get; internal set; } = Members;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? TypeParameters { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? TypeConstraints { get; init; }
    public bool IsAbstract { get; init; }
    public string? BaseTypeName { get; init; }
    public IReadOnlyList<string> Interfaces { get; init; } = [];
}
public abstract record MemberDecl(string Name, Access Access, SourceSpan Span) : SyntaxNode(Span)
{
    public VirtualKind VirtualKind { get; init; }
}
public sealed record FieldDecl(string Name, Access Access, string TypeName, SourceSpan Span) : MemberDecl(Name, Access, Span);
public sealed record PropertyDecl(string Name, Access Access, string TypeName, bool IsReadOnly,
    IReadOnlyList<Stmt>? Getter, IReadOnlyList<Stmt>? Setter, SourceSpan Span) : MemberDecl(Name, Access, Span);
public sealed record RoutineDecl(string Name, Access Access, IReadOnlyList<Parameter> Parameters,
    string? ReturnType, IReadOnlyList<Stmt> Body, SourceSpan Span) : MemberDecl(Name, Access, Span)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? TypeParameters { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? TypeConstraints { get; init; }
}

public abstract record Stmt(SourceSpan Span) : SyntaxNode(Span);
public sealed record DimStmt(string Name, string? TypeName, Expr? Initializer, SourceSpan Span) : Stmt(Span)
{
    internal string? InferredType { get; set; }
}
// Replaced by its value wherever it is used when a program is linked, and then removed.
public sealed record ConstStmt(string Name, string? TypeName, Expr Value, SourceSpan Span) : Stmt(Span);
public sealed record AssignStmt(Expr Target, Expr Value, SourceSpan Span) : Stmt(Span);
public sealed record PrintStmt(Expr Value, SourceSpan Span) : Stmt(Span);
public sealed record ExprStmt(Expr Expression, SourceSpan Span) : Stmt(Span)
{
    // Rebound on type checking when the call is Watch, whose handler is a routine name and not a value.
    internal AsyncStmt? BoundWatch { get; set; }
}
public sealed record ReturnStmt(Expr? Value, SourceSpan Span) : Stmt(Span);
public sealed record IfStmt(Expr Condition, IReadOnlyList<Stmt> Then, IReadOnlyList<Stmt> Else, SourceSpan Span) : Stmt(Span);
public sealed record WhileStmt(Expr Condition, IReadOnlyList<Stmt> Body, SourceSpan Span) : Stmt(Span);
public sealed record ForStmt(string Variable, string? TypeName, Expr Start, Expr End, Expr? Step,
    IReadOnlyList<Stmt> Body, SourceSpan Span) : Stmt(Span);
public sealed record ForEachStmt(string Variable, string? TypeName, Expr Collection,
    IReadOnlyList<Stmt> Body, SourceSpan Span) : Stmt(Span)
{
    internal string? InferredType { get; set; }
}
// Loop is "For", which also names For Each, or "While". The innermost loop of that kind is meant.
public sealed record ExitStmt(string Loop, SourceSpan Span) : Stmt(Span);
public sealed record ContinueStmt(string Loop, SourceSpan Span) : Stmt(Span);

public sealed record CatchClause(string? Variable, IReadOnlyList<Stmt> Body, SourceSpan Span) : SyntaxNode(Span);
public sealed record FinallyClause(IReadOnlyList<Stmt> Body, SourceSpan Span) : SyntaxNode(Span);
public sealed record TryStmt(IReadOnlyList<Stmt> Body, CatchClause? Catch, FinallyClause? Finally,
    SourceSpan Span) : Stmt(Span);
public sealed record TransactionStmt(IReadOnlyList<Stmt> Body, SourceSpan Span) : Stmt(Span);
public sealed record ThrowStmt(Expr? Value, SourceSpan Span) : Stmt(Span);
public sealed record AsyncStmt(Expr Sender, string ResultType, Expr Handler, SourceSpan Span) : Stmt(Span)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsWait { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Expr? Timeout { get; init; }

    // Rebound on type checking. Keep a bare sender name in persisted metadata so
    // previously compiled parameterless Async statements keep their instructions.
    internal CallExpr? BoundSender { get; set; }
}

public abstract record Expr(SourceSpan Span) : SyntaxNode(Span)
{
    // Recomputed by static checking for source and loaded bytecode metadata.
    // Native execution uses this information only after ordinary verification.
    internal string? CheckedType { get; set; }
}
public sealed record LiteralExpr(object? Value, SourceSpan Span) : Expr(Span);
public sealed record NameExpr(string Name, SourceSpan Span) : Expr(Span);
public sealed record MemberExpr(Expr Receiver, string Name, SourceSpan Span) : Expr(Span)
{
    internal bool IsNullableArrayLength { get; set; }
}
public sealed record CallExpr(Expr Callee, IReadOnlyList<Expr> Arguments, SourceSpan Span) : Expr(Span)
{
    public Expr Callee { get; set; } = Callee;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? TypeArguments { get; set; }

    // Rebound during type checking, including when compiled metadata is loaded.
    // This is deliberately excluded from the persisted source representation.
    internal ReceiverRoutineBinding? ReceiverRoutine { get; set; }
    internal string? BoundBuiltinName { get; set; }
    internal string? BoundDatabaseMethodName { get; set; }
}
internal sealed record ReceiverRoutineBinding(string Name, bool IsBuiltin);
public sealed record NewExpr(string TypeName, IReadOnlyList<Expr> Arguments, SourceSpan Span) : Expr(Span)
{
    public string TypeName { get; set; } = TypeName;
}
public sealed record UnaryExpr(string Operator, Expr Operand, SourceSpan Span) : Expr(Span);
public sealed record BinaryExpr(Expr Left, string Operator, Expr Right, SourceSpan Span) : Expr(Span);

public sealed record RecordDecl(string Name, IReadOnlyList<FieldDecl> Fields, SourceSpan Span) : SyntaxNode(Span);
public sealed record EnumDecl(string Name, IReadOnlyList<EnumMemberDecl> Members, SourceSpan Span) : SyntaxNode(Span);
public sealed record EnumMemberDecl(string Name, long Value, SourceSpan Span) : SyntaxNode(Span);
public sealed record NewArrayExpr(string ElementType, Expr Length, SourceSpan Span) : Expr(Span);
public sealed record IndexExpr(Expr Receiver, Expr Index, SourceSpan Span) : Expr(Span);

public sealed record InterfaceDecl(string Name, IReadOnlyList<MemberDecl> Members, SourceSpan Span) : SyntaxNode(Span)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? TypeParameters { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? TypeConstraints { get; init; }
    public IReadOnlyList<string> BaseInterfaces { get; init; } = [];

    // AddressOf, closures and array callbacks all use the same delegate shape.
    internal RoutineDecl? DelegateSignature() =>
        this is { TypeParameters: null, BaseInterfaces.Count: 0,
            Members: [RoutineDecl { TypeParameters: null, ReturnType: not null } invoke] } &&
            invoke.Name.Equals("Invoke", StringComparison.OrdinalIgnoreCase) ? invoke : null;
}
public sealed record BaseExpr(SourceSpan Span) : Expr(Span);
public sealed record CastExpr(Expr Value, string TypeName, bool IsTry, SourceSpan Span) : Expr(Span);
// Retained in module templates only. The linker replaces these with typed adapter instances.
public sealed record FunctionRefExpr(string Target, string TypeName, SourceSpan Span) : Expr(Span);
public sealed record ClosureExpr(IReadOnlyList<string> Parameters, IReadOnlyList<Parameter> Captures,
    string TypeName, IReadOnlyList<Stmt> Body, SourceSpan Span) : Expr(Span)
{
    internal const string AdapterPrefix = "$closure$";
    internal static string CaptureField(string name) => "$capture$" + name;
}

public sealed record ImportDecl(string Target, bool IsPath, SourceSpan Span) : SyntaxNode(Span);
internal sealed record BuiltinNameExpr(string Name, SourceSpan Span) : Expr(Span);
