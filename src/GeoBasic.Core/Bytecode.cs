namespace GeoBasic.Core;

internal enum OpCode : byte
{
    PushNothing, PushInteger, PushDouble, PushBoolean, PushString,
    LoadName, LoadReceiver, LoadBase, LoadDefault,
    ReadMember, RequireArray, ReadIndex,
    AddressName, AddressMember, AddressIndex, Store,
    CallRoutine, PrepareMethod, CallMethod, NewObject, NewArray, Cast,
    Unary, Binary,
    Jump, JumpIfTrue, JumpIfFalse, EnterScope, ExitScope,
    Declare, Print, Pop, Return,
    ForStart, ForTest, ForNext, ForEnd, PackArguments,
    TryEnter, CatchStart, FinallyStart, EndTry, Throw, Rethrow,
    ForEachStart, ForEachTest, ForEachNext, ForEachEnd,
    AsyncStart, AsyncStartRoutine, AsyncStartMethod,
    WaitStartRoutine, WaitStartMethod,
    TransactionEnter, EndTransaction,
    LeaveLoop,
    PushDecimal
}

internal sealed record Instruction(
    OpCode Code,
    SourceSpan Span,
    string? Text = null,
    string? TypeName = null,
    int Operand = 0,
    long Integer = 0,
    double Double = 0,
    bool Flag = false);

internal sealed record BytecodeBody(string Key, IReadOnlyList<Instruction> Instructions);

internal sealed class BytecodeProgram(IEnumerable<BytecodeBody> bodies)
{
    private readonly Dictionary<string, BytecodeBody> byKey =
        bodies.ToDictionary(body => body.Key, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<BytecodeBody> Bodies => byKey.Values;
    public BytecodeBody? Find(string key) => byKey.GetValueOrDefault(key);
}

internal static class BytecodeKeys
{
    public const string Main = "main";
    public static string Routine(ClassDecl? owner, RoutineDecl routine) =>
        owner is null ? $"routine:{routine.Name}" : $"method:{owner.Name}.{routine.Name}";
    public static string Getter(ClassDecl owner, PropertyDecl property) =>
        $"getter:{owner.Name}.{property.Name}";
    public static string Setter(ClassDecl owner, PropertyDecl property) =>
        $"setter:{owner.Name}.{property.Name}";
    public static string BaseArguments(ClassDecl owner) => $"base:{owner.Name}";

    public static bool BelongsToModule(string key, string moduleName)
    {
        int separator = key.IndexOf(':');
        if (separator < 0)
            return false;
        string prefix = key[..separator];
        string name = key[(separator + 1)..];
        if (!name.StartsWith(moduleName + ".", StringComparison.OrdinalIgnoreCase))
            return false;
        return prefix is "routine" or "base" || name[(moduleName.Length + 1)..].Contains('.');
    }
}

internal enum BytecodeArtifactKind : byte { Program = 1, Module = 2 }

internal sealed record BytecodeArtifact(
    BytecodeArtifactKind Kind,
    ProgramSyntax Syntax,
    BytecodeProgram Code);
