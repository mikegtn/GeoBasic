using System.Globalization;
using System.Runtime.CompilerServices;

namespace GeoBasic.Core;

public static partial class Interpreter
{
    public static void Execute(ProgramSyntax program, TextWriter output) => Execute(program, output, null);

    public static void Execute(ProgramSyntax program, TextWriter output, TextReader? input) =>
        new Execution(ApiType.Include(program), output, input ?? TextReader.Null).Run();

    internal static Execution Execute(ProgramSyntax program, TextWriter output, TextReader? input,
        BytecodeProgram? code, BasicCommand? command = null)
    {
        var execution = new Execution(ApiType.Include(program), output, input ?? TextReader.Null, command);
        if (code is not null)
            execution.AddBytecode(code);
        execution.Run();
        return execution;
    }

    private sealed class Scope(Scope? parent = null, ClassDecl? declaringClass = null)
    {
        // Most activations and nested blocks declare only a few names. Keep these
        // bindings inline and preserve insertion order when a larger scope spills.
        private const int InlineCapacity = 4;
        [InlineArray(InlineCapacity)]
        private struct InlineBindings
        {
            private KeyValuePair<string, Cell> element;
        }

        private InlineBindings inlineBindings;
        private int inlineCount;
        private Dictionary<string, Cell>? variables;
        private Scope? Parent { get; } = parent;
        public ClassDecl? DeclaringClass { get; } = declaringClass ?? parent?.DeclaringClass;

        private void Add(string name, Cell cell)
        {
            if (variables is not null)
            {
                variables.Add(name, cell);
                return;
            }
            for (int i = 0; i < inlineCount; i++)
                if (string.Equals(inlineBindings[i].Key, name, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException($"An item with the same key has already been added. Key: {name}");

            if (inlineCount < InlineCapacity)
            {
                inlineBindings[inlineCount++] = new(name, cell);
                return;
            }

            variables = new(InlineCapacity * 2, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < inlineCount; i++)
            {
                var binding = inlineBindings[i];
                variables.Add(binding.Key, binding.Value);
            }
            inlineBindings = default;
            inlineCount = 0;
            variables.Add(name, cell);
        }

        public void Declare(string name, string typeName, object? value) =>
            Add(name, new Cell(typeName, value));

        public Cell DeclareVmValue(string name, string typeName, VmValue value)
        {
            var cell = new Cell(typeName, value);
            Add(name, cell);
            return cell;
        }

        public Cell? TryFind(string name)
        {
            for (Scope? scope = this; scope is not null; scope = scope.Parent)
            {
                if (scope.variables is { } dictionary)
                {
                    if (dictionary.TryGetValue(name, out var cell))
                        return cell;
                }
                else
                {
                    for (int i = 0; i < scope.inlineCount; i++)
                    {
                        var binding = scope.inlineBindings[i];
                        if (string.Equals(binding.Key, name, StringComparison.OrdinalIgnoreCase))
                            return binding.Value;
                    }
                }
            }
            return null;
        }

        private IEnumerable<KeyValuePair<string, Cell>> LocalVariables()
        {
            if (variables is not null)
            {
                foreach (var variable in variables)
                    yield return variable;
            }
            else
            {
                for (int i = 0; i < inlineCount; i++)
                    yield return inlineBindings[i];
            }
        }

        public IEnumerable<KeyValuePair<string, Cell>> VisibleVariables()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (Scope? scope = this; scope is not null; scope = scope.Parent)
            {
                foreach (var variable in scope.LocalVariables())
                {
                    if (seen.Add(variable.Key))
                        yield return variable;
                }
            }
        }

        public Cell Find(string name) => TryFind(name) ??
            throw new InvalidOperationException($"Unresolved variable '{name}'.");
    }

    internal sealed record BoundMember(ClassDecl Owner, MemberDecl Declaration, int StorageSlot = -1, int DispatchSlot = -1)
    {
        public string? RoutineKey { get; } = Declaration is RoutineDecl routine ? BytecodeKeys.Routine(Owner, routine) : null;
    }

    internal readonly record struct ObjectStorageSlot(BoundMember Member, string TypeName, VmValue? InitialValue,
        int PrimitiveIndex, int ReferenceIndex);

    // A class's verified member declarations, dispatch tables and field layout are
    // shared by its instances. Each instance owns only its addressable value cells.
    internal sealed class ObjectLayout
    {
        private readonly IReadOnlyList<ClassDecl> hierarchy;
        private readonly Dictionary<string, BoundMember> members = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Dictionary<string, BoundMember>> baseMembers = new(StringComparer.OrdinalIgnoreCase);
        private readonly BoundMember[] dispatch;
        private readonly Dictionary<ClassDecl, RoutineDecl?> constructors = new(ReferenceEqualityComparer.Instance);
        public readonly ObjectStorageSlot[] Storage;
        public readonly int PrimitiveCount;
        public readonly int ReferenceCount;
        private ReferenceDefaults? referenceDefaults;

        // Immutable defaults can be shared by every instance. A record default is
        // mutable storage and must be created separately for each new object.
        private sealed record ReferenceDefaults(object?[] Values, ObjectStorageSlot[] Records);
        public readonly RoutineDecl? DeclaredConstructor;
        public string TypeName => hierarchy[^1].Name;

        public ObjectLayout(IReadOnlyList<ClassDecl> hierarchy)
        {
            this.hierarchy = hierarchy;
            var storage = new List<ObjectStorageSlot>();
            var dispatchMembers = new List<BoundMember>();
            foreach (var type in hierarchy)
            {
                constructors.Add(type, type.Members.OfType<RoutineDecl>()
                    .SingleOrDefault(method => method.Name.Equals("New", StringComparison.OrdinalIgnoreCase)));
                foreach (var member in type.Members)
                {
                    string? storageType = member switch
                    {
                        FieldDecl field => field.TypeName,
                        PropertyDecl { Getter: null, Setter: null, VirtualKind: not VirtualKind.Abstract } property => property.TypeName,
                        _ => null
                    };
                    var bound = new BoundMember(type, member, storageType is null ? -1 : storage.Count, dispatchMembers.Count);
                    dispatchMembers.Add(bound);
                    members[member.Name] = bound;
                    if (storageType is not null)
                    {
                        VmValue? initial = storageType.ToUpperInvariant() switch
                        {
                            "INTEGER" => VmValue.FromInteger(0),
                            "BOOLEAN" => VmValue.FromBoolean(false),
                            "DOUBLE" => VmValue.FromDouble(0),
                            "STRING" => VmValue.FromObject(string.Empty),
                            _ => null
                        };
                        int primitiveIndex = initial is { Kind: VmValueKind.Integer or VmValueKind.Boolean or VmValueKind.Double }
                            ? PrimitiveCount++ : -1;
                        int referenceIndex = primitiveIndex < 0 ? ReferenceCount++ : -1;
                        storage.Add(new ObjectStorageSlot(bound, storageType, initial, primitiveIndex, referenceIndex));
                    }
                }
                if (!ReferenceEquals(type, hierarchy[^1]))
                    baseMembers.Add(type.Name, new Dictionary<string, BoundMember>(members, StringComparer.OrdinalIgnoreCase));
            }
            Storage = storage.ToArray();
            dispatch = dispatchMembers.ToArray();
            DeclaredConstructor = constructors[hierarchy[^1]];
        }

        internal object?[] CreateReferenceStorage(Func<string, object?> defaultValue)
        {
            if (ReferenceCount == 0)
                return [];
            var defaults = Volatile.Read(ref referenceDefaults);
            if (defaults is null)
            {
                var values = new object?[ReferenceCount];
                var records = new List<ObjectStorageSlot>();
                foreach (var slot in Storage)
                {
                    if (slot.ReferenceIndex < 0)
                        continue;
                    var value = slot.InitialValue is { } initial ? initial.ToObject() : defaultValue(slot.TypeName);
                    if (value is BasicRecord)
                        records.Add(slot);
                    else
                        values[slot.ReferenceIndex] = value;
                }
                defaults = new ReferenceDefaults(values, records.ToArray());
                Volatile.Write(ref referenceDefaults, defaults);
            }

            var storage = defaults.Values.AsSpan().ToArray();
            foreach (var slot in defaults.Records)
                storage[slot.ReferenceIndex] = defaultValue(slot.TypeName);
            return storage;
        }

        public BoundMember GetMemberAt(int slot) => dispatch[slot];
        public RoutineDecl? GetConstructor(ClassDecl type) => constructors[type];

        public BoundMember FindMember(string name, string? startType)
        {
            // Generic methods can be appended while a REPL instance is alive.
            // Their declaration identities can change the virtual target, so resolve
            // those names against the current hierarchy. Field layouts never change.
            bool specialization = GenericSpecializer.IsSpecialization(name);
            var table = startType is null ? members : baseMembers.GetValueOrDefault(startType);
            if (!specialization && table is not null && table.TryGetValue(name, out var existing))
                return existing;

            bool withinBase = startType is null;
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
                {
                    if (table is not null && table.TryGetValue(name, out var bound) && ReferenceEquals(bound.Declaration, member))
                        return bound;
                    return new BoundMember(type, member);
                }
            }
            throw new InvalidOperationException($"Unresolved base member '{name}'.");
        }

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

    internal sealed class ObjectInstance
    {
        public ObjectLayout Layout { get; }
#if !GEOBASIC_BROWSER
        internal BasicApi? Api { get; set; }
#endif
        private readonly long[] primitiveStorage;
        private readonly object?[] referenceStorage;
        // Fields need no wrapper unless a caller captures their address. The
        // cell then refers to the same embedded storage as direct access.
        private Cell?[]? addresses;
        public string TypeName => Layout.TypeName;

        public ObjectInstance(ObjectLayout layout, Func<string, object?> defaultValue)
        {
            Layout = layout;
            primitiveStorage = layout.PrimitiveCount == 0 ? [] : new long[layout.PrimitiveCount];
            referenceStorage = layout.CreateReferenceStorage(defaultValue);
        }

        // Database projection has converted every storage slot before creating
        // this implicit-root instance. Initialize the owned storage directly.
        internal ObjectInstance(ObjectLayout layout, object?[] convertedValues, int[] columnAtSlot)
        {
            Layout = layout;
            primitiveStorage = layout.PrimitiveCount == 0 ? [] : new long[layout.PrimitiveCount];
            referenceStorage = layout.ReferenceCount == 0 ? [] : new object?[layout.ReferenceCount];
            for (int i = 0; i < layout.Storage.Length; i++)
                AssignFieldVm(i, VmValue.FromObject(convertedValues[columnAtSlot[i]]));
        }

        public BoundMember FindMember(string name, string? startType) => Layout.FindMember(name, startType);
        public Cell FindStorage(BoundMember member) => AtSlot(member.StorageSlot);

        public Cell AtSlot(int slot)
        {
            var cells = Volatile.Read(ref addresses);
            if (cells is null)
            {
                var created = new Cell?[Layout.Storage.Length];
                cells = Interlocked.CompareExchange(ref addresses, created, null) ?? created;
            }
            var cell = Volatile.Read(ref cells[slot]);
            if (cell is not null)
                return cell;
            ref readonly var field = ref Layout.Storage[slot];
            var address = field.PrimitiveIndex >= 0
                ? new Cell(field.TypeName, field.InitialValue!.Value.Kind, primitiveStorage, field.PrimitiveIndex)
                : Cell.ForField(field.TypeName, referenceStorage, field.ReferenceIndex);
            return Interlocked.CompareExchange(ref cells[slot], address, null) ?? address;
        }

        internal VmValue ReadFieldVm(int slot, bool copy = true)
        {
            ref readonly var field = ref Layout.Storage[slot];
            int primitiveIndex = field.PrimitiveIndex;
            if (primitiveIndex >= 0)
                return VmValue.FromPrimitiveBits(field.InitialValue!.Value.Kind, Volatile.Read(ref primitiveStorage[primitiveIndex]));
            var snapshot = VmValue.FromObject(Volatile.Read(ref referenceStorage[field.ReferenceIndex]));
            return copy ? snapshot.Copy() : snapshot;
        }

        internal void AssignFieldVm(int slot, VmValue value)
        {
            ref readonly var field = ref Layout.Storage[slot];
            int primitiveIndex = field.PrimitiveIndex;
            if (primitiveIndex < 0)
            {
                Cell.AssignReference(ref referenceStorage[field.ReferenceIndex], field.TypeName, value);
                return;
            }
            var kind = field.InitialValue!.Value.Kind;
            if (kind == VmValueKind.Double && value.Kind == VmValueKind.Integer)
                value = VmValue.FromDouble(value.IntegerValue);
            if (kind != value.Kind)
                throw new InvalidOperationException($"Invalid value for {field.TypeName} storage.");
            Volatile.Write(ref primitiveStorage[primitiveIndex], value.PrimitiveBits);
        }

        // Verified scalar object routines know the concrete layout and the
        // primitive type of every embedded slot; they can use the bits directly.
        internal long ReadPrimitiveFieldBits(int slot) => Volatile.Read(ref primitiveStorage[Layout.Storage[slot].PrimitiveIndex]);
        internal void WritePrimitiveFieldBits(int slot, long bits) => Volatile.Write(ref primitiveStorage[Layout.Storage[slot].PrimitiveIndex], bits);

        internal void CaptureTransactionState(TransactionSnapshot snapshot)
        {
            if (primitiveStorage.Length > 0)
                snapshot.CaptureArray(primitiveStorage);
            if (referenceStorage.Length > 0)
                foreach (var value in snapshot.CaptureArray(referenceStorage))
                    snapshot.Visit(value);
        }

        public IReadOnlyList<KeyValuePair<string, Cell>> DebugStorage()
        {
            var names = Layout.Storage.GroupBy(slot => slot.Member.Declaration.Name, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var values = new List<KeyValuePair<string, Cell>>(Layout.Storage.Length);
            foreach (var slot in Layout.Storage)
            {
                var member = slot.Member;
                string name = member.Declaration.Name;
                if (names.Contains(name))
                    name = $"{member.Owner.Name}.{name}";
                values.Add(new KeyValuePair<string, Cell>(name, AtSlot(member.StorageSlot)));
            }
#if !GEOBASIC_BROWSER
            if (Api is not null)
            {
                // Inspect only public, non-secret configuration. Native headers
                // and the write-only credential are deliberately absent.
                foreach (string name in new[] { "Endpoint", "AuthType", "AuthUser", "AuthHeader" })
                    values.Add(new KeyValuePair<string, Cell>(name, new Cell("String", Api.ReadMember(name, default))));
            }
#endif
            return values;
        }

        public bool IsAssignableTo(string targetType, IReadOnlyDictionary<string, InterfaceDecl> interfaces) =>
            Layout.IsAssignableTo(targetType, interfaces);
    }

    private sealed class ReturnSignal(object? value) : Exception
    {
        public object? Value { get; } = value;
    }

    internal sealed partial class Execution(ProgramSyntax program, TextWriter output, TextReader input,
        BasicCommand? command = null, ProgramEnvironment? environment = null)
    {
        private const int MaxRoutineDepth = 256;
        private int routineDepth;
        private readonly Scope topLevelScope = new();
        private readonly Dictionary<string, ClassDecl> classes =
            program.Classes.ToDictionary(declaration => declaration.Name, StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<ClassDecl, ObjectLayout> objectLayouts = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<string, RoutineDecl> routines =
            program.Routines.ToDictionary(declaration => declaration.Name, StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RecordDecl> records =
            program.Records.ToDictionary(declaration => declaration.Name, StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, EnumDecl> enums =
            program.Enums.ToDictionary(declaration => declaration.Name, StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, InterfaceDecl> interfaces =
            program.Interfaces.ToDictionary(declaration => declaration.Name, StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, BytecodeBody> compiledBodies = new(StringComparer.OrdinalIgnoreCase);
        private readonly TextWriter sharedOutput = TextWriter.Synchronized(output);
        private readonly TextReader sharedInput = TextReader.Synchronized(input);
        private readonly BasicCommand sharedCommand = command ?? new BasicCommand();
        private readonly ProgramEnvironment sharedEnvironment = environment ?? new ProgramEnvironment();
        private ExecutionLifetime nativeLifetime = new();

        internal int ExitCode => sharedCommand.ExitCode;

        internal bool HasActiveWorkers => nativeLifetime.HasActiveWorkers;

        internal void CloseNativeResources() => nativeLifetime.Dispose();

        private ProgramSyntax SnapshotDeclarations(bool includeMainStatements) => new(
            classes.Values.ToArray(), routines.Values.ToArray(), includeMainStatements ? program.Statements : [], program.Span)
        {
            Records = records.Values.ToArray(),
            Enums = enums.Values.ToArray(),
            Interfaces = interfaces.Values.ToArray()
        };

        public void Run()
        {
            PushDebugFrame("<main>", program.Span, topLevelScope);
            try
            {
                if (compiledBodies.TryGetValue(BytecodeKeys.Main, out var body))
                {
                    PrepareMainNativeLoops(body);
                    ExecuteBytecode(body, topLevelScope);
                }
                else
                    ExecuteBlock(program.Statements, topLevelScope);
                try
                {
                    CompleteAsync();
                }
                catch (BasicException error) when (debugger is not null && !State(error).Notified)
                {
                    NotifyException(error, debugFrames!.Peek().Location, topLevelScope);
                    throw;
                }
            }
            catch
            {
                CancelAsync();
                throw;
            }
            finally
            {
                PopDebugFrame();
                CloseNativeResources();
            }
        }

        internal void AddBytecode(BytecodeProgram code)
        {
            InvalidateBytecodeCallTargets();
            ClearObjectRoutineTargets();
            foreach (var body in code.Bodies)
                compiledBodies.Add(body.Key, body);
        }

        internal void AddDeclarations(ProgramSyntax submission)
        {
            InvalidateBytecodeCallTargets();
            ClearObjectRoutineTargets();
            asyncStatementLocations = null;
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

        internal void AddSpecializedMethods(IReadOnlyList<ClassDecl> declarations)
        {
            InvalidateBytecodeCallTargets();
            asyncStatementLocations = null;
            ClearObjectRoutineTargets();
            foreach (var declaration in declarations)
            {
                if (!classes.TryGetValue(declaration.Name, out var existing))
                    continue;
                var names = existing.Members.Select(member => member.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var additions = declaration.Members.Where(member => GenericSpecializer.IsSpecialization(member.Name) && names.Add(member.Name)).ToArray();
                if (additions.Length > 0)
                    existing.Members = existing.Members.Concat(additions).ToArray();
            }
        }

        internal void ExecuteTopLevel(Stmt statement) => ExecuteStatement(statement, topLevelScope);

        // The Exit or Continue statement that ended a block early, passed up to the loop it names.
        private enum LoopSignal { None, ExitFor, ContinueFor, ExitWhile, ContinueWhile }

        private LoopSignal ExecuteBlock(IReadOnlyList<Stmt> statements, Scope scope)
        {
            foreach (var statement in statements)
            {
                var signal = debugger is null
                    ? ExecuteStatement(statement, scope)
                    : ExecuteDebugStatement(statement, scope);
                if (signal != LoopSignal.None)
                    return signal;
            }
            return LoopSignal.None;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private LoopSignal ExecuteDebugStatement(Stmt statement, Scope scope)
        {
            try
            {
                return ExecuteStatement(statement, scope);
            }
            catch (BasicException error) when (!State(error).Notified)
            {
                NotifyException(error, statement.Span, scope);
                throw;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private LoopSignal ExecuteStatement(Stmt statement, Scope scope)
        {
            // Recording the selector and matched clause is part of the enclosing Select statement.
            bool generated = statement is DimStmt { Name: var variableName } && variableName.StartsWith('$') ||
                statement is AssignStmt { Target: NameExpr { Name: var targetName } } && targetName.StartsWith('$');
            if (!generated)
            {
                DebugPoint(statement.Span, scope);
                AsyncStatementBoundary();
            }
            switch (statement)
            {
                case DimStmt declaration:
                    var initialValue = declaration.Initializer is null
                        ? DefaultValue(declaration.TypeName!)
                        : Evaluate(declaration.Initializer, scope);
                    var typeName = declaration.TypeName ?? declaration.InferredType ?? ValueTypeName(initialValue);
                    scope.Declare(declaration.Name, typeName, initialValue);
                    break;
                case AssignStmt assignment:
                    Assign(assignment.Target, assignment.Value, scope);
                    break;
                case PrintStmt print:
                    PrintValue(Evaluate(print.Value, scope));
                    break;
                case ExprStmt { BoundWatch: null } expression:
                    Evaluate(expression.Expression, scope);
                    break;
                case AsyncStmt or ExprStmt { BoundWatch: not null }:
                    var asynchronous = statement as AsyncStmt ?? ((ExprStmt)statement).BoundWatch!;
                    var sender = PrepareCall(asynchronous.BoundSender!, scope);
                    var handler = asynchronous.Handler switch
                    {
                        NameExpr name => (object)name.Name,
                        MemberExpr member => PrepareMethod(ReadRawValue(member.Receiver, scope), member.Name,
                            member.Receiver is BaseExpr, scope, member.Span, member.Receiver.Span),
                        _ => throw new InvalidOperationException("Unresolved Async handler.")
                    };
                    if (asynchronous.IsWait)
                        WaitForSender(sender, asynchronous.ResultType, handler,
                            asynchronous.Timeout is null ? DefaultWaitSeconds : Evaluate(asynchronous.Timeout, scope)!,
                            asynchronous.Span);
                    else
                        ScheduleAsync(sender, asynchronous.ResultType, handler, asynchronous.Span);
                    break;
                case ReturnStmt result:
                    throw new ReturnSignal(result.Value is null ? null : Evaluate(result.Value, scope));
                case IfStmt conditional:
                    var branch = (bool)Evaluate(conditional.Condition, scope)! ? conditional.Then : conditional.Else;
                    return ExecuteBlock(branch, new Scope(scope));
                case WhileStmt loop:
                    while ((bool)Evaluate(loop.Condition, scope)!)
                    {
                        var signal = ExecuteBlock(loop.Body, new Scope(scope));
                        if (signal == LoopSignal.ExitWhile)
                            break;
                        if (signal is LoopSignal.ExitFor or LoopSignal.ContinueFor)
                            return signal;
                        DebugPoint(loop.Span, scope);
                        AsyncStatementBoundary();
                    }
                    break;
                case ForStmt loop:
                    return ExecuteFor(loop, scope);
                case ForEachStmt loop:
                    return ExecuteForEach(loop, scope);
                case ExitStmt exit:
                    return exit.Loop == "For" ? LoopSignal.ExitFor : LoopSignal.ExitWhile;
                case ContinueStmt next:
                    return next.Loop == "For" ? LoopSignal.ContinueFor : LoopSignal.ContinueWhile;
                case TryStmt handling:
                    return ExecuteTry(handling, scope);
                case TransactionStmt transaction:
                    return RunTransaction(scope, transaction.Span,
                        () => ExecuteBlock(transaction.Body, new Scope(scope)));
                case ThrowStmt thrown:
                    if (thrown.Value is null)
                        throw CreateRethrow(caughtExceptions.Peek());
                    throw CreateThrownException(Evaluate(thrown.Value, scope), thrown.Span);
            }
            return LoopSignal.None;
        }

        private LoopSignal ExecuteFor(ForStmt loop, Scope scope)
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
                var signal = ExecuteBlock(loop.Body, new Scope(loopScope));
                if (signal == LoopSignal.ExitFor)
                    break;
                if (signal is LoopSignal.ExitWhile or LoopSignal.ContinueWhile)
                    return signal;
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
                DebugPoint(loop.Span, loopScope);
                AsyncStatementBoundary();
            }
            return LoopSignal.None;
        }

        private sealed class ForEachFrame(Cell variable, object?[] values)
        {
            private int index;
            public bool HasValue => index < values.Length;

            public void Advance()
            {
                index++;
                if (HasValue)
                    variable.Assign(values[index]);
            }
        }

        private static ForEachFrame BeginForEach(object? value, Scope scope, string name, string type, SourceSpan span)
        {
            // Capture the sequence before executing the first iteration. Copies of
            // records preserve value semantics; object references retain identity.
            object?[] elements = value switch
            {
                BasicArray array => array.Values.Select(RuntimeValues.CopyValue).ToArray(),
                BasicList list => list.Values.Select(RuntimeValues.CopyValue).ToArray(),
                BasicDictionary dictionary => dictionary.Entries.Select(entry => (object?)new BasicKeyValuePair(
                    dictionary.KeyType, dictionary.ValueType, entry.Key, entry.Value.Value)).ToArray(),
                null => throw new BasicException(span, "Cannot iterate Nothing."),
                _ => throw new InvalidOperationException("Unresolved For Each collection.")
            };

            scope.Declare(name, type, elements.Length > 0 ? elements[0] : null);
            return new ForEachFrame(scope.Find(name), elements);
        }

        private LoopSignal ExecuteForEach(ForEachStmt loop, Scope scope)
        {
            var collection = Evaluate(loop.Collection, scope);
            var loopScope = new Scope(scope);
            var frame = BeginForEach(collection, loopScope, loop.Variable,
                loop.InferredType ?? loop.TypeName!, loop.Span);
            while (frame.HasValue)
            {
                var signal = ExecuteBlock(loop.Body, new Scope(loopScope));
                if (signal == LoopSignal.ExitFor)
                    break;
                if (signal is LoopSignal.ExitWhile or LoopSignal.ContinueWhile)
                    return signal;
                frame.Advance();
                DebugPoint(loop.Span, loopScope);
                AsyncStatementBoundary();
            }
            return LoopSignal.None;
        }

        private void Assign(Expr target, Expr value, Scope scope)
        {
            switch (target)
            {
                case NameExpr name:
                    scope.Find(name.Name).Assign(Evaluate(value, scope));
                    return;
                case IndexExpr index:
                    Store(GetIndexAddress(index, scope), Evaluate(value, scope));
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
            var address = MemberAddress(ReadRawValue(member.Receiver, scope), member.Name,
                member.Receiver is BaseExpr, scope, member.Span, member.Receiver.Span);
            Store(address, Evaluate(value, scope));
        }

        private sealed record SetterAddress(ObjectInstance Instance, BoundMember Member, SourceSpan Span);
        private sealed record DictionaryAddress(BasicDictionary Dictionary, object Key, SourceSpan Span);
#if !GEOBASIC_BROWSER
        private sealed record MapPropertyAddress(object Receiver, string Property, SourceSpan Span);
#endif
        private sealed record UiPropertyAddress(object Receiver, string Property, SourceSpan Span);

        private object MemberAddress(object? receiver, string name, bool baseAccess, Scope scope,
            SourceSpan span, SourceSpan receiverSpan)
        {
            if (receiver is BasicRecord record)
                return record.Fields[name];
#if !GEOBASIC_BROWSER
            if (receiver is BasicMapView or BasicMapLayer)
                return new MapPropertyAddress(receiver, name, span);
#endif
            if (receiver is BasicUiWindow or BasicUiElement)
                return new UiPropertyAddress(receiver, name, span);

            var instance = RequireInstance(receiver, receiverSpan);
            var bound = ResolveMember(instance, name, baseAccess, scope, span);
            return ObjectMemberAddress(instance, bound, span);
        }

        private static object ObjectMemberAddress(ObjectInstance instance, BoundMember bound, SourceSpan span)
        {
            return bound.Declaration is PropertyDecl { Setter: not null }
                ? new SetterAddress(instance, bound, span)
                : instance.FindStorage(bound);
        }

        private void Store(object address, object? value)
        {
            if (address is Cell cell)
            {
                cell.Assign(value);
                return;
            }

            if (address is DictionaryAddress indexed)
            {
                indexed.Dictionary.Set(indexed.Key, value, indexed.Span);
                return;
            }

#if !GEOBASIC_BROWSER
            if (address is MapPropertyAddress map)
            {
                WriteMapMember(map.Receiver, map.Property, value, map.Span);
                return;
            }
#endif

            if (address is UiPropertyAddress ui)
            {
                if (InTransaction)
                    RejectTransactionEffect("assigning UI property " + ui.Property, ui.Span);
                if (ui.Receiver is BasicUiWindow window)
                    window.SetMember(ui.Property, value, ui.Span);
                else
                    ((BasicUiElement)ui.Receiver).SetMember(ui.Property, value, ui.Span);
                return;
            }

            var setter = (SetterAddress)address;
#if !GEOBASIC_BROWSER
            if (setter.Member.Owner.IsNativeApi)
            {
                if (InTransaction)
                    RejectTransactionEffect("assigning API property " + setter.Member.Declaration.Name, setter.Span);
                setter.Instance.Api!.WriteMember(setter.Member.Declaration.Name, value, setter.Span);
                return;
            }
#endif
            var property = (PropertyDecl)setter.Member.Declaration;
            var setterScope = InstanceScope(setter.Instance, setter.Member.Owner);
            setterScope.Declare("Value", property.TypeName, value);
            ExecuteRoutineBody(property.Setter!, setterScope, setter.Span,
                BytecodeKeys.Setter(setter.Member.Owner, property));
        }

        // Assignment through nested record fields must reach the original storage cells.
        // Evaluate copies record values when they are used as expressions.
        private object? ReadRawValue(Expr expression, Scope scope) => expression switch
        {
            NameExpr name => LoadReceiver(name.Name, scope),
            BaseExpr => scope.Find("Me").Value,
            MemberExpr member => ReadMember(member, scope),
            IndexExpr index => GetIndexedCell(index, scope).Value,
            _ => Evaluate(expression, scope)
        };

        private Cell GetIndexedCell(IndexExpr expression, Scope scope)
        {
            var collection = RequireIndexedCollection(Evaluate(expression.Receiver, scope), expression.Receiver.Span);
            return ReadIndexCell(collection, Evaluate(expression.Index, scope), expression.Span);
        }

        private object GetIndexAddress(IndexExpr expression, Scope scope)
        {
            var collection = RequireIndexedCollection(Evaluate(expression.Receiver, scope), expression.Receiver.Span);
            return IndexAddress(collection, Evaluate(expression.Index, scope), expression.Span);
        }

        private static object RequireIndexedCollection(object? value, SourceSpan span) =>
            value is BasicArray or BasicList or BasicDictionary ? value :
            throw new BasicException(span, "Cannot index Nothing.");

        private static Cell ReadIndexCell(object collection, object? index, SourceSpan span) => collection switch
        {
            BasicArray array => array.ElementAt((long)index!, span),
            BasicList list => list.ElementAt((long)index!, span),
            BasicDictionary dictionary => dictionary.ElementAt(index, span),
            _ => throw new InvalidOperationException("Unresolved indexed collection.")
        };

        private static object IndexAddress(object collection, object? index, SourceSpan span) =>
            collection is BasicDictionary dictionary
                ? new DictionaryAddress(dictionary, dictionary.Key(index, span), span)
                : ReadIndexCell(collection, index, span);

        private sealed record EnumReceiver(EnumDecl Declaration);

        private object? LoadReceiver(string name, Scope scope)
        {
            if (scope.TryFind(name) is { } cell)
                return cell.Value;
            if (enums.TryGetValue(name, out var enumeration))
                return new EnumReceiver(enumeration);
            throw new InvalidOperationException($"Unresolved receiver '{name}'.");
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
                    IndexExpr index => GetIndexedCell(index, scope).Value,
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
            catch (OverflowException error)
            {
                throw new BasicException(expression.Span,
                    error is DecimalSupport.DecimalOverflowException ? "Decimal overflow." : "Integer overflow.");
            }
            catch (DivideByZeroException)
            {
                throw new BasicException(expression.Span, "Division by zero.");
            }
        }

        private object? EvaluateCast(CastExpr cast, Scope scope) =>
            CastValue(Evaluate(cast.Value, scope), cast.TypeName, cast.IsTry, cast.Span);

        private object? CastValue(object? value, string typeName, bool isTry, SourceSpan span)
        {
            if (value is null)
                return null;
            if (value is ObjectInstance instance && instance.IsAssignableTo(typeName, interfaces))
                return instance;
            if (isTry)
                return null;

            throw new BasicException(span,
                $"Cannot cast '{ValueTypeName(value)}' to '{CanonicalTypeName(typeName)}'.");
        }

        private static ObjectInstance RequireInstance(object? receiver, SourceSpan span) =>
            receiver as ObjectInstance ?? throw new BasicException(span, "Cannot access a member of Nothing.");

        private static BoundMember ResolveMember(ObjectInstance instance, string name, bool baseAccess,
            Scope scope, SourceSpan span)
        {
            var startType = baseAccess ? scope.DeclaringClass!.BaseTypeName : null;
            var bound = instance.FindMember(name, startType);
            if (bound.Declaration.VirtualKind == VirtualKind.Abstract)
                throw new BasicException(span, $"Cannot access abstract member '{name}'.");

            return bound;
        }

        private object? ReadMember(MemberExpr member, Scope scope) => member.IsNullableArrayLength
            ? CallRoutine("ArrayLen", [Evaluate(member.Receiver, scope)], true, member.Span)
            : ReadMember(ReadRawValue(member.Receiver, scope), member.Name, member.Receiver is BaseExpr,
                scope, member.Span, member.Receiver.Span);

        private object? ReadMember(object? receiver, string name, bool baseAccess, Scope scope,
            SourceSpan span, SourceSpan receiverSpan)
        {
            if (receiver is EnumReceiver enumeration)
            {
                var declaredMember = enumeration.Declaration.Members.First(item =>
                    item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                return EnumValue(enumeration.Declaration, declaredMember);
            }

            if (receiver is BasicArray array)
                return array.Length;
            if (receiver is BasicList list)
                return (long)list.Count;
            if (receiver is BasicDictionary dictionary)
                return (long)dictionary.Count;
            if (receiver is BasicKeyValuePair pair)
                return pair.ReadMember(name);
            if (receiver is BasicRecord record)
                return record.Fields[name].Value;
            if (receiver is BasicErrorValue error)
                return error.ReadMember(name);
            if (receiver is BasicHttpResponse response)
                return response.ReadMember(name, span);
            if (receiver is BasicRegexMatchResult pattern)
                return pattern.ReadMember(name);
#if !GEOBASIC_BROWSER
            if (receiver is BasicMcpServer or BasicMcpTool or BasicMcpPrompt or BasicMcpResource or BasicBinaryData or BasicProgramResult)
                return ReadMcpMember(receiver, name, span);
            if (receiver is BasicInferenceConversation or BasicInferenceStream)
                return ReadInferenceMember(receiver, name, span);
            if (receiver is BasicDatabase or DatabaseValue or DatabaseQuery or DatabaseExpression or DatabaseColumn or DatabaseTable or DatabaseMigration or DatabaseWindow)
                return ReadDatabaseMember(receiver, name, span);
#endif
            if (receiver is BasicUiWindow window)
                return window.ReadMember(name, span);
            if (receiver is BasicUiElement element)
                return element.ReadMember(name, span);
#if !GEOBASIC_BROWSER
            if (receiver is BasicUiEvent uiEvent)
                return uiEvent.ReadMember(name, span);
            if (receiver is BasicUiCanvas canvas)
                return canvas.ReadMember(name, span);
            if (receiver is BasicMapView or BasicMapLayer)
                return ReadMapMember(receiver, name, span);
#endif

            var instance = RequireInstance(receiver, receiverSpan);
            var bound = ResolveMember(instance, name, baseAccess, scope, span);
#if !GEOBASIC_BROWSER
            if (bound.Owner.IsNativeApi)
                return instance.Api!.ReadMember(bound.Declaration.Name, span);
#endif
            if (bound.Declaration is PropertyDecl { Getter: not null } property)
            {
                var value = ExecuteRoutineBody(property.Getter, InstanceScope(instance, bound.Owner), span,
                    BytecodeKeys.Getter(bound.Owner, property));
                return RuntimeValues.ConvertValue(property.TypeName, value);
            }

            return instance.ReadFieldVm(bound.StorageSlot, bound.Declaration is PropertyDecl).ToObject();
        }

        private VmValue ReadBoundMemberVm(ObjectInstance instance, BoundMember bound, SourceSpan span, bool copy)
        {
#if !GEOBASIC_BROWSER
            if (bound.Owner.IsNativeApi)
                return VmValue.FromObject(instance.Api!.ReadMember(bound.Declaration.Name, span));
#endif
            if (bound.StorageSlot >= 0)
                return instance.ReadFieldVm(bound.StorageSlot, copy || bound.Declaration is PropertyDecl);
            var property = (PropertyDecl)bound.Declaration;
            var value = ExecuteRoutineBody(property.Getter!, InstanceScope(instance, bound.Owner), span,
                BytecodeKeys.Getter(bound.Owner, property));
            return VmValue.FromObject(RuntimeValues.ConvertValue(property.TypeName, value));
        }

        private readonly record struct PreparedCall(string? RoutineName, bool ForceBuiltin,
            PreparedMethod? Method, object?[] Arguments, SourceSpan Span)
        {
            public string Name => RoutineName ?? Method!.Name;
        }

        private object? Call(CallExpr call, Scope scope) => InvokePreparedCall(PrepareCall(call, scope));

        private PreparedCall PrepareCall(CallExpr call, Scope scope)
        {
            if (call.BoundBuiltinName is { } bound && call.ReceiverRoutine is null)
                return new PreparedCall(bound, true, null, EvaluateArguments(call.Arguments, scope), call.Span);

            if (call.Callee is BuiltinNameExpr builtin)
                return new PreparedCall(builtin.Name, true, null, EvaluateArguments(call.Arguments, scope), call.Span);

            if (call.Callee is NameExpr name)
                return new PreparedCall(name.Name, false, null, EvaluateArguments(call.Arguments, scope), call.Span);

            var member = (MemberExpr)call.Callee;
            if (call.ReceiverRoutine is { } receiverRoutine)
            {
                var arguments = EvaluateArguments([member.Receiver, .. call.Arguments], scope);
                return new PreparedCall(receiverRoutine.Name, receiverRoutine.IsBuiltin, null, arguments, call.Span);
            }
            var prepared = PrepareMethod(ReadRawValue(member.Receiver, scope), call.BoundDatabaseMethodName ?? member.Name,
                member.Receiver is BaseExpr, scope, member.Span, member.Receiver.Span);
            return new PreparedCall(null, false, prepared, EvaluateArguments(call.Arguments, scope), call.Span);
        }

        private object? InvokePreparedCall(PreparedCall call) => call.Method is { } method
            ? CallMethod(method, call.Arguments, call.Span)
            : CallRoutine(call.RoutineName!, call.Arguments, call.ForceBuiltin, call.Span);

        private object? CallRoutine(string name, object?[] arguments, bool forceBuiltin, SourceSpan span)
        {
            CheckAsyncCancellation();
            if (!forceBuiltin && routines.TryGetValue(name, out var routine))
                return Invoke(routine, null, arguments, span);

            if (InTransaction && StandardLibrary.IsExternalOperation(name))
                RejectTransactionEffect(name, span);

            object? result;
            if (CollectionLibrary.IsCallback(name))
                result = InvokeArrayCallback(name, arguments, span);
            else if (name.Equals("JsonSerialize", StringComparison.OrdinalIgnoreCase))
                result = SerializeTypedJson(arguments[0], span);
            else if (GenericTypeNames.TryParse(name, out var definition, out var types) &&
                definition.Equals("JsonDeserialize", StringComparison.OrdinalIgnoreCase))
                result = DeserializeTypedJson(types[0], arguments[0], span);
#if !GEOBASIC_BROWSER
            else if (name.Equals("StopWatching", StringComparison.OrdinalIgnoreCase))
            {
                StopWatching((string)arguments[0]!, span);
                result = null;
            }
#endif
            else
                result = StandardLibrary.Invoke(name, arguments, span, sharedInput, ActiveCancellation, sharedCommand, sharedEnvironment);
#if !GEOBASIC_BROWSER
            if (result is BasicInferenceStream stream)
            {
                TrackInferenceStream(stream);
                return stream;
            }
            if (result is BasicMapView map) nativeLifetime.Track(map.Canvas);
#endif
            // A synchronous library operation may have been blocked when its worker was cancelled.
            CheckAsyncCancellation();
            return result;
        }

        private object InvokeArrayCallback(string name, object?[] arguments, SourceSpan span)
        {
            if (arguments[0] is not BasicArray array || arguments[1] is not ObjectInstance callback)
                throw new BasicException(span, $"'{name}' requires a non-null array and callback.");

            var member = callback.FindMember("Invoke", null);
            var routine = (RoutineDecl)member.Declaration;
            string operation = name.ToUpperInvariant();
            bool mapping = operation == "ARRAYMAP";
            bool predicate = operation is "ARRAYANY" or "ARRAYALL";
            var output = predicate ? null : new List<object?>();
            var snapshot = array.Values.Select(RuntimeValues.CopyValue).ToArray();
            foreach (var item in snapshot)
            {
                CheckAsyncCancellation();
                var result = Invoke(routine, callback, [item], span, member.Owner);
                if (mapping)
                    output!.Add(result);
                else if (predicate)
                {
                    if ((bool)result! == (operation == "ARRAYANY"))
                        return result;
                }
                else if ((bool)result!)
                    output!.Add(item);
            }
            if (predicate)
                return operation == "ARRAYALL";
            string element = mapping ? CanonicalTypeName(routine.ReturnType!) : array.ElementType;
            return BasicArray.FromValues(element, output!.ToArray(), span);
        }

        private sealed record PreparedMethod(object Receiver, string Name, BoundMember? Member = null);

        private static PreparedMethod PrepareMethod(object? receiver, string name, bool baseAccess,
            Scope scope, SourceSpan span, SourceSpan receiverSpan)
        {
#if GEOBASIC_BROWSER
            if (receiver is BasicList or BasicDictionary or BasicRegexMatchResult or BasicUiWindow or BasicUiElement)
#else
            if (receiver is BasicList or BasicDictionary or BasicHttpResponse or BasicRegexMatchResult or BasicMcpServer or BasicBinaryData or BasicInferenceConversation or BasicInferenceStream or BasicMapView or BasicMapLayer or BasicUiWindow or BasicUiElement or BasicUiCanvas or BasicDatabase or DatabaseValue or DatabaseQuery or DatabaseExpression or DatabaseColumn or DatabaseTable or DatabaseMigration or DatabaseWindow)
#endif
                return new PreparedMethod(receiver, name);
            var instance = RequireInstance(receiver, receiverSpan);
            return new PreparedMethod(instance, name, ResolveMember(instance, name, baseAccess, scope, span));
        }

        private object? CallMethod(PreparedMethod prepared, object?[] arguments, SourceSpan span) => prepared.Receiver switch
        {
            BasicList list => list.Invoke(prepared.Name, arguments, span),
            BasicDictionary dictionary => dictionary.Invoke(prepared.Name, arguments, span),
            BasicHttpResponse response when prepared.Name.Equals("HeaderValues", StringComparison.OrdinalIgnoreCase) =>
                response.HeaderValues((string)arguments[0]!, span),
            BasicHttpResponse response when prepared.Name.Equals("QueryValues", StringComparison.OrdinalIgnoreCase) =>
                response.QueryValues(span),
            BasicRegexMatchResult pattern => pattern.GroupValue(arguments[0]),
#if !GEOBASIC_BROWSER
            BasicMcpServer server => CallMcpMethod(server, prepared.Name, arguments, span),
            BasicBinaryData binary => CallBinaryMethod(binary, prepared.Name, arguments, span),
            BasicInferenceConversation or BasicInferenceStream => CallInferenceMethod(prepared.Receiver, prepared.Name, arguments, span),
            BasicDatabase database => CallDatabaseMethod(database, prepared.Name, arguments, span),
            DatabaseValue value => CallDatabaseValueMethod(value, prepared.Name, span),
            DatabaseQuery query => CallDatabaseQueryMethod(query, prepared.Name, arguments, span),
            DatabaseExpression expression => CallDatabaseExpressionMethod(expression, prepared.Name, arguments, span),
            DatabaseWindow window => CallDatabaseWindowMethod(window, prepared.Name, arguments, span),
            DatabaseColumn or DatabaseTable or DatabaseMigration => CallDatabaseSchemaBuilderMethod(prepared.Receiver, prepared.Name, arguments, span),
#endif
            BasicUiWindow window => CallUiWindowMethod(window, prepared.Name, arguments, span),
            BasicUiElement element => CallUiElementMethod(element, prepared.Name, arguments, span),
#if !GEOBASIC_BROWSER
            BasicUiCanvas canvas => CallUiCanvasMethod(canvas, prepared.Name, arguments, span),
            BasicMapView or BasicMapLayer => CallMapMethod(prepared.Receiver, prepared.Name, arguments, span),
#endif
            ObjectInstance instance => Invoke((RoutineDecl)prepared.Member!.Declaration, instance, arguments, span, prepared.Member.Owner),
            _ => throw new InvalidOperationException("Unresolved method receiver.")
        };

        private VmValue InvokePreparedVmMethod(PreparedMethod prepared, ReadOnlySpan<VmValue> arguments, SourceSpan span) =>
            InvokeBoundObjectMethod((ObjectInstance)prepared.Receiver, prepared.Member!, arguments, span);

        private VmValue InvokeBoundObjectMethod(ObjectInstance instance, BoundMember member, ReadOnlySpan<VmValue> arguments,
            SourceSpan span, BoundObjectRoutine? preparedTarget = null)
        {
#if !GEOBASIC_BROWSER
            if (member.Owner.IsNativeApi)
                return VmValue.FromObject(InvokeApiMember(instance, member.Declaration.Name, BoxArguments(arguments), span));
#endif
            var routine = (RoutineDecl)member.Declaration;
            var target = preparedTarget ?? BindObjectRoutine(instance.Layout, routine, member.Owner, member.RoutineKey!);
            EnterRoutine(span);
            bool debugFrame = false;
            try
            {
                if (CanRunNativeBlock && target?.TryInvokeNative(this, instance, arguments, out var result) == true)
                    return result;

                var scope = InstanceScope(instance, member.Owner);
                DeclareVmParameters(scope, routine, arguments);
                if (debugger is not null)
                {
                    PushDebugFrame(DebugRoutineName(member.RoutineKey!), routine.Body.Count > 0 ? routine.Body[0].Span : span, scope);
                    debugFrame = true;
                }
                var value = target is not null ? ExecuteBytecodeValue(target.Body, scope) :
                    VmValue.FromObject(ExecuteBody(routine.Body, scope));
                if (routine.ReturnType is null)
                    return default;
                if (value.Kind == VmValueKind.Integer && DecimalSupport.IsDecimal(routine.ReturnType))
                    return VmValue.FromObject((decimal)value.IntegerValue);
                if (value.Kind == VmValueKind.Integer && routine.ReturnType.Equals("Double", StringComparison.OrdinalIgnoreCase))
                    return VmValue.FromDouble(value.IntegerValue);
                return value.Copy();
            }
            finally
            {
                if (debugFrame)
                    PopDebugFrame();
                routineDepth--;
            }
        }

        private object CreateInstance(NewExpr creation, Scope scope) =>
            CreateInstance(creation.TypeName, EvaluateArguments(creation.Arguments, scope), creation.Span);

        private object CreateInstance(string typeName, object?[] arguments, SourceSpan span)
        {
            if (typeName.Equals("Exception", StringComparison.OrdinalIgnoreCase))
                return new BasicErrorValue((string)arguments[0]!);
#if GEOBASIC_BROWSER
            if (McpBindings.IsType(typeName) || DatabaseBindings.IsType(typeName))
                throw BrowserHost.Unavailable(span);
#else
            if (typeName.Equals(McpBindings.ServerType, StringComparison.OrdinalIgnoreCase))
                return CreateMcpServer(arguments, span);
            if (typeName.Equals(McpBindings.BinaryType, StringComparison.OrdinalIgnoreCase))
                return BasicBinaryData.Decode((string)arguments[0]!, (string)arguments[1]!, span);
#endif
            if (UiBindings.IsType(typeName))
                return CreateUiInstance(typeName, arguments, span);
#if !GEOBASIC_BROWSER
            if (DatabaseBindings.IsType(typeName))
                return CreateDatabaseInstance(typeName, arguments, span);
#endif
            if (GenericTypeNames.TryParse(typeName, out var definition, out var types))
            {
                if (definition.Equals("List", StringComparison.OrdinalIgnoreCase))
                    return new BasicList(CanonicalTypeName(types[0]));
                if (definition.Equals("Dictionary", StringComparison.OrdinalIgnoreCase))
                    return new BasicDictionary(CanonicalTypeName(types[0]), CanonicalTypeName(types[1]));
            }
            if (records.TryGetValue(typeName, out var record))
                return CreateRecord(record);

            var declaration = classes[typeName];
            if (declaration.IsAbstract)
                throw new BasicException(span, $"Cannot create an instance of abstract class '{declaration.Name}'.");

            var instance = AllocateInstance(declaration);
            InvokeConstructor(declaration, instance, arguments, span);
            return instance;
        }

        private object CreateInstanceVm(string typeName, ReadOnlySpan<VmValue> arguments, SourceSpan span)
        {
            if (!classes.TryGetValue(typeName, out var declaration))
                return CreateInstance(typeName, BoxArguments(arguments), span);
            if (declaration.IsAbstract)
                throw new BasicException(span, $"Cannot create an instance of abstract class '{declaration.Name}'.");
            var instance = AllocateInstance(declaration);
            // Constructors with base chaining retain the original parameter and
            // base-call execution machinery. Leaf constructors can enter directly.
            if (!declaration.IsNativeApi && declaration.BaseTypeName is null && CanRunNativeBlock)
            {
                var constructor = instance.Layout.DeclaredConstructor;
                if (constructor is null)
                {
                    // An implicit root constructor still checks routine nesting.
                    EnterRoutine(span);
                    routineDepth--;
                    return instance;
                }
                if (BindRootConstructor(instance.Layout, declaration, constructor) is { } target)
                {
                    EnterRoutine(span);
                    try
                    {
                        if (target.TryInvokeNative(this, instance, arguments, out _))
                            return instance;
                    }
                    finally
                    {
                        routineDepth--;
                    }
                }
            }
            InvokeConstructor(declaration, instance, BoxArguments(arguments), span);
            return instance;
        }

        private static object?[] BoxArguments(ReadOnlySpan<VmValue> arguments)
        {
            if (arguments.IsEmpty)
                return [];
            var result = new object?[arguments.Length];
            for (int i = 0; i < arguments.Length; i++)
                result[i] = arguments[i].ToObject();
            return result;
        }

        private ObjectInstance AllocateInstance(ClassDecl declaration)
            => new(GetObjectLayout(declaration), DefaultValue);

        private ObjectLayout GetObjectLayout(ClassDecl declaration)
        {
            if (!objectLayouts.TryGetValue(declaration, out var layout))
            {
                layout = new ObjectLayout(GetHierarchy(declaration));
                objectLayouts.Add(declaration, layout);
            }
            return layout;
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
            bool framePushed = false;
            try
            {
                if (declaration.IsNativeApi)
                {
#if GEOBASIC_BROWSER
                    throw BrowserHost.Unavailable(callSite);
#else
                    instance.Api = new BasicApi(arguments.Length == 1 ? (string)arguments[0]! : null, callSite);
                    return;
#endif
                }
                var constructor = instance.Layout.GetConstructor(declaration);
                var scope = InstanceScope(instance, declaration);
                if (debugger is not null)
                {
                    PushDebugFrame($"{declaration.Name}.New", constructor?.Span ?? declaration.Span, scope);
                    framePushed = true;
                }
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
                        DebugPoint(body[0].Span, scope);
                        try
                        {
                            AsyncStatementBoundary();
                            baseArguments = compiledBodies.TryGetValue(BytecodeKeys.BaseArguments(declaration), out var baseCode)
                                ? (object?[])ExecuteBytecode(baseCode, scope, debugStatements: false)!
                                : EvaluateArguments(baseCall.Arguments, scope);
                        }
                        catch (BasicException error) when (debugger is not null && !State(error).Notified)
                        {
                            NotifyException(error, body[0].Span, scope);
                            throw;
                        }
                        baseCallSite = baseCall.Span;
                        bodyStart = 1;
                    }

                    InvokeConstructor(classes[declaration.BaseTypeName], instance, baseArguments, baseCallSite);
                }

                if (constructor is not null &&
                    compiledBodies.TryGetValue(BytecodeKeys.Routine(declaration, constructor), out var code))
                {
                    // Base constructor evaluation and execution have already
                    // completed. Only the verified constructor tail can enter a
                    // native block here, with its original lexical receiver.
                    if (CanRunNativeBlock && BindObjectRoutine(instance.Layout, constructor, declaration, code.Key) is { } target)
                    {
                        var values = new VmValue[constructor.Parameters.Count];
                        for (int i = 0; i < values.Length; i++)
                            values[i] = scope.Find(constructor.Parameters[i].Name).ReadVmValue(copy: false);
                        if (target.TryInvokeNative(this, instance, values, out _))
                            return;
                    }
                    ExecuteBytecode(code, scope);
                }
                else
                    ExecuteBody(bodyStart == 0 ? body : body.Skip(bodyStart).ToArray(), scope);
            }
            finally
            {
                if (framePushed)
                    PopDebugFrame();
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

            if (typeName.EndsWith("[]", StringComparison.Ordinal))
                return CanonicalTypeName(typeName[..^2]) + "[]";
            if (GenericTypeNames.TryParse(typeName, out var definition, out var arguments))
            {
                var root = definition.ToUpperInvariant() switch
                {
                    "LIST" => "List",
                    "DICTIONARY" => "Dictionary",
                    "KEYVALUEPAIR" => "KeyValuePair",
                    _ => definition
                };
                return GenericTypeNames.Format(root, arguments.Select(CanonicalTypeName));
            }

            return typeName.ToUpperInvariant() switch
            {
                "INTEGER" => "Integer",
                "INTEGER?" => "Integer?",
                "DOUBLE" => "Double",
                "DECIMAL" => "Decimal",
                "DECIMAL?" => "Decimal?",
                "BOOLEAN" => "Boolean",
                "STRING" => "String",
                "STRING?" => "String?",
                "DATETIME" => "DateTime",
                "DURATION" => "Duration",
                "CSVTABLE" => "CsvTable",
                "DATASNAPSHOT" => "DataSnapshot",
                "DATACURSOR" => "DataCursor",
                "JSONVALUE" => "JsonValue",
                "EXCEPTION" => "Exception",
                "HTTPRESPONSE" => "HttpResponse",
                "REGEXMATCHRESULT" => PatternLibrary.MatchResultType,
                _ => McpBindings.CanonicalType(typeName) ?? InferenceBindings.CanonicalType(typeName) ?? MapBindings.CanonicalType(typeName) ?? UiBindings.CanonicalType(typeName) ?? DatabaseBindings.CanonicalType(typeName) ?? typeName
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
                "DECIMAL" => 0m,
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

        private static void DeclareVmParameters(Scope scope, RoutineDecl routine, ReadOnlySpan<VmValue> arguments)
        {
            for (int i = 0; i < routine.Parameters.Count; i++)
            {
                var parameter = routine.Parameters[i];
                scope.DeclareVmValue(parameter.Name, parameter.TypeName, arguments[i]);
            }
        }

        private object? Invoke(RoutineDecl routine, ObjectInstance? instance, object?[] arguments,
            SourceSpan callSite, ClassDecl? owner = null)
        {
#if !GEOBASIC_BROWSER
            if (owner?.IsNativeApi == true)
                return InvokeApiMember(instance!, routine.Name, arguments, callSite);
#endif
            var scope = InstanceScope(instance, owner);
            DeclareParameters(scope, routine, arguments);

            var value = ExecuteRoutineBody(routine.Body, scope, callSite, BytecodeKeys.Routine(owner, routine));
            return routine.ReturnType is null ? null : RuntimeValues.ConvertValue(routine.ReturnType, value);
        }

        private void EnterRoutine(SourceSpan callSite)
        {
            if (routineDepth >= MaxRoutineDepth)
                throw new BasicException(callSite, $"Routine nesting limit of {MaxRoutineDepth} exceeded.");
            if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
                throw new BasicException(callSite, "Routine nesting limit exceeded: insufficient execution stack.");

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

        private object? ExecuteRoutineBody(IReadOnlyList<Stmt> body, Scope scope, SourceSpan callSite, string key)
        {
            EnterRoutine(callSite);
            if (debugger is not null)
                PushDebugFrame(DebugRoutineName(key), body.Count > 0 ? body[0].Span : callSite, scope);
            try
            {
                return compiledBodies.TryGetValue(key, out var code)
                    ? ExecuteBytecode(code, scope)
                    : ExecuteBody(body, scope);
            }
            finally
            {
                PopDebugFrame();
                routineDepth--;
            }
        }

        private void PrintValue(object? value)
        {
            string line = Format(value);
            if (transactions.TryPeek(out var transaction))
                transaction.Output.Add(line);
            else
                sharedOutput.WriteLine(line);
        }

        private object EvaluateUnary(UnaryExpr unary, Scope scope) =>
            ApplyUnary(unary.Operator, Evaluate(unary.Operand, scope)!, unary.Span);

        internal static object ApplyUnary(string operation, object operand, SourceSpan span) => operation switch
            {
                "+" => operand,
                "-" when operand is long integer => (object)checked(-integer),
                "-" when operand is TimeSpan duration => NegateDuration(duration, span),
                "-" when operand is decimal exact => -exact,
                "-" => -(double)operand,
                "NOT" => !(bool)operand,
                _ => throw new InvalidOperationException($"Unknown unary operator '{operation}'.")
            };

        private object EvaluateBinary(BinaryExpr binary, Scope scope)
        {
            var left = Evaluate(binary.Left, scope);
            if (binary.Operator == "AND")
                return (bool)left! && (bool)Evaluate(binary.Right, scope)!;
            if (binary.Operator == "OR")
                return (bool)left! || (bool)Evaluate(binary.Right, scope)!;

            return ApplyBinary(binary.Operator, left, Evaluate(binary.Right, scope), binary.Span);
        }

        internal static object ApplyBinary(string operation, object? left, object? right, SourceSpan span) => operation switch
            {
                "=" => RuntimeValues.AreEqual(left, right),
                "<>" => !RuntimeValues.AreEqual(left, right),
                _ when left is decimal || right is decimal => DecimalSupport.Binary(operation, left!, right!),
                "<" or "<=" or ">" or ">=" => Compare(operation, left!, right!),
                "&" => (string)left! + (string)right!,
                "/" => Divide(left!, right!),
                "\\" => checked((long)left! / (long)right!),
                "MOD" => Remainder((long)left!, (long)right!),
                "+" or "-" when left is DateTimeOffset or TimeSpan => CalculateTemporal(operation, left, right!, span),
                "+" or "-" or "*" => Calculate(operation, left!, right!),
                _ => throw new InvalidOperationException($"Unknown binary operator '{operation}'.")
            };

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
        decimal => "Decimal",
        bool => "Boolean",
        string => "String",
        DateTimeOffset => "DateTime",
        TimeSpan => "Duration",
        CsvTable => "CsvTable",
        DataSnapshot => "DataSnapshot",
        DataCursor => "DataCursor",
        JsonValue => "JsonValue",
        BasicErrorValue => "Exception",
        BasicHttpResponse => "HttpResponse",
        BasicRegexMatchResult => PatternLibrary.MatchResultType,
#if !GEOBASIC_BROWSER
        BasicMcpServer => McpBindings.ServerType,
        BasicInferenceConversation => InferenceBindings.ConversationType,
        BasicInferenceStream => InferenceBindings.StreamType,
        BasicDatabase => DatabaseBindings.DatabaseType,
        DatabaseValue => DatabaseBindings.ValueType,
        DatabaseQuery => DatabaseBindings.QueryType,
        DatabaseExpression => DatabaseBindings.ExpressionType,
        DatabaseWindow => DatabaseBindings.WindowType,
        DatabaseColumn => DatabaseBindings.ColumnType,
        DatabaseTable => DatabaseBindings.TableType,
        DatabaseMigration => DatabaseBindings.MigrationType,
        BasicMcpTool => McpBindings.ToolType,
        BasicMcpPrompt => McpBindings.PromptType,
        BasicMcpResource => McpBindings.ResourceType,
        BasicBinaryData => McpBindings.BinaryType,
        BasicProgramResult => McpBindings.ProgramResultType,
#endif
        BasicUiWindow => UiBindings.WindowType,
        BasicUiElement => UiBindings.ElementType,
#if !GEOBASIC_BROWSER
        BasicUiEvent => UiBindings.EventType,
        BasicUiCanvas => UiBindings.CanvasType,
        BasicMapView => MapBindings.ViewType,
        BasicMapLayer => MapBindings.LayerType,
#endif
        ObjectInstance instance => instance.TypeName,
        BasicRecord record => record.TypeName,
        BasicArray array => array.ElementType + "[]",
        BasicList list => list.TypeName,
        BasicDictionary dictionary => dictionary.TypeName,
        BasicKeyValuePair pair => pair.TypeName,
        BasicEnum enumeration => enumeration.TypeName,
        _ => "Nothing"
    };

    private static string Format(object? value) => value switch
    {
        null => "Nothing",
        ObjectInstance instance => instance.TypeName,
        BasicRecord record => record.TypeName,
        BasicArray array => array.ElementType + "[]",
        BasicList list => list.TypeName,
        BasicDictionary dictionary => dictionary.TypeName,
        BasicKeyValuePair pair => pair.TypeName,
        BasicEnum enumeration => $"{enumeration.TypeName}.{enumeration.MemberName}",
        DateTimeOffset dateTime => dateTime.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        TimeSpan duration => duration.ToString("c", CultureInfo.InvariantCulture),
        CsvTable => "CsvTable",
        DataSnapshot => "DataSnapshot",
        DataCursor => "DataCursor",
        JsonValue => "JsonValue",
        BasicErrorValue error => error.Message,
        BasicHttpResponse => "HttpResponse",
        BasicRegexMatchResult => PatternLibrary.MatchResultType,
#if !GEOBASIC_BROWSER
        BasicMcpServer => McpBindings.ServerType,
        BasicInferenceConversation => InferenceBindings.ConversationType,
        BasicInferenceStream => InferenceBindings.StreamType,
        BasicDatabase => DatabaseBindings.DatabaseType,
        DatabaseValue databaseValue => databaseValue.Kind,
        DatabaseQuery => DatabaseBindings.QueryType,
        DatabaseExpression => DatabaseBindings.ExpressionType,
        DatabaseWindow => DatabaseBindings.WindowType,
        DatabaseColumn => DatabaseBindings.ColumnType,
        DatabaseTable => DatabaseBindings.TableType,
        DatabaseMigration => DatabaseBindings.MigrationType,
        BasicMcpTool => McpBindings.ToolType,
        BasicMcpPrompt => McpBindings.PromptType,
        BasicMcpResource => McpBindings.ResourceType,
        BasicBinaryData => McpBindings.BinaryType,
        BasicProgramResult => McpBindings.ProgramResultType,
#endif
        BasicUiWindow => UiBindings.WindowType,
        BasicUiElement => UiBindings.ElementType,
#if !GEOBASIC_BROWSER
        BasicUiEvent => UiBindings.EventType,
        BasicUiCanvas => UiBindings.CanvasType,
        BasicMapView => MapBindings.ViewType,
        BasicMapLayer => MapBindings.LayerType,
#endif
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString()!
    };
}
