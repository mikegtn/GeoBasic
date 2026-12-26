using System.Runtime.CompilerServices;

namespace GeoBasic.Core;

/// <summary>Execution metadata derived from verified bytecode, never persisted in a .blc file.</summary>
internal sealed class BytecodeExecutionPlan
{
    private static readonly ConditionalWeakTable<BytecodeBody, BytecodeExecutionPlan> plans = new();

    internal static BytecodeExecutionPlan For(BytecodeBody body) =>
        plans.GetValue(body, static body => new BytecodeExecutionPlan(body));

    internal Instruction[] Instructions { get; }
    internal int[] NameSlots { get; }
    internal int[] StatementLocations { get; }
    internal bool[] EmptyScopes { get; }
    internal VmBinaryOperator[] BinaryOperators { get; }
    internal CollectionMethod[] CollectionMethodsByAddress { get; }
    internal int[] MemberSlots { get; }
    internal int MemberSlotCount { get; }
    internal int SlotCount { get; }
    internal NativeLoopRegion?[]? NativeLoops { get; }
    /// <summary>Open scopes and loops before each instruction, kept only for a body that leaves a loop early.</summary>
    internal BlockDepth[]? Depths { get; }
    internal readonly record struct BlockDepth(int Scopes, int Loops, int Collections);

    private BytecodeExecutionPlan(BytecodeBody body)
    {
        Instructions = body.Instructions.ToArray();
        NameSlots = new int[Instructions.Length];
        StatementLocations = new int[Instructions.Length];
        EmptyScopes = new bool[Instructions.Length];
        BinaryOperators = new VmBinaryOperator[Instructions.Length];
        CollectionMethodsByAddress = new CollectionMethod[Instructions.Length];
        MemberSlots = new int[Instructions.Length];
        Array.Fill(NameSlots, -1);
        Array.Fill(StatementLocations, -1);
        Array.Fill(MemberSlots, -1);

        var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var locations = new Dictionary<(string? Source, int Line), int>();
        var scopes = new Stack<(int Address, int Declarations)>();
        int declarations = 0;
        for (int i = 0; i < Instructions.Length; i++)
        {
            var instruction = Instructions[i];
            if (instruction.Code is OpCode.LoadName or OpCode.LoadReceiver or OpCode.AddressName or OpCode.Declare)
            {
                if (!names.TryGetValue(instruction.Text!, out int slot))
                    names.Add(instruction.Text!, slot = names.Count);
                NameSlots[i] = slot;
            }
            if (instruction.Code is (OpCode.ReadMember or OpCode.AddressMember or OpCode.PrepareMethod) &&
                !GenericSpecializer.IsSpecialization(instruction.Text!))
                MemberSlots[i] = MemberSlotCount++;

            // Match the canonical VM's definition of an executable statement location.
            // Numeric location IDs avoid comparing source paths on every instruction.
            if (i < Instructions.Length - 2 && instruction.Code is not
                (OpCode.Jump or OpCode.EnterScope or OpCode.ExitScope or OpCode.ForNext or
                 OpCode.ForEnd or OpCode.ForEachNext or OpCode.ForEachEnd))
            {
                var location = (instruction.Span.SourceName, instruction.Span.Line);
                if (!locations.TryGetValue(location, out int id))
                    locations.Add(location, id = locations.Count);
                StatementLocations[i] = id;
            }

            // Conservatively elide only explicit scopes with no declarations anywhere
            // in their lexical interval. Implicit For/For Each and exception scopes stay intact.
            switch (instruction.Code)
            {
                case OpCode.EnterScope:
                    scopes.Push((i, declarations));
                    break;
                case OpCode.Declare:
                    declarations++;
                    break;
                case OpCode.ExitScope:
                    var scope = scopes.Pop();
                    if (scope.Declarations == declarations)
                        EmptyScopes[scope.Address] = EmptyScopes[i] = true;
                    break;
                case OpCode.Binary:
                    BinaryOperators[i] = VmValue.DecodeBinary(instruction.Text!);
                    break;
                case OpCode.PrepareMethod:
                    CollectionMethodsByAddress[i] = CollectionMethods.Decode(instruction.Text!);
                    break;
            }
        }
        SlotCount = names.Count;
        if (Instructions.Any(instruction => instruction.Code == OpCode.LeaveLoop))
            Depths = MeasureDepths();
        var nativeLoops = NativeLoopCatalog.Get(body);
        if (nativeLoops.Count > 0)
        {
            NativeLoops = new NativeLoopRegion?[Instructions.Length];
            foreach (var loop in nativeLoops)
                NativeLoops[loop.Start] = loop;
        }
    }

    // Blocks are properly nested in the instruction order, whatever branches execute them.
    private BlockDepth[] MeasureDepths()
    {
        var depths = new BlockDepth[Instructions.Length + 1];
        for (int i = 0; i < Instructions.Length; i++)
        {
            var depth = depths[i];
            depths[i + 1] = Instructions[i].Code switch
            {
                OpCode.EnterScope when !EmptyScopes[i] => depth with { Scopes = depth.Scopes + 1 },
                OpCode.ExitScope when !EmptyScopes[i] => depth with { Scopes = depth.Scopes - 1 },
                OpCode.ForStart => depth with { Scopes = depth.Scopes + 1, Loops = depth.Loops + 1 },
                OpCode.ForEnd => depth with { Scopes = depth.Scopes - 1, Loops = depth.Loops - 1 },
                OpCode.ForEachStart => depth with { Scopes = depth.Scopes + 1, Collections = depth.Collections + 1 },
                OpCode.ForEachEnd => depth with { Scopes = depth.Scopes - 1, Collections = depth.Collections - 1 },
                _ => depth
            };
        }
        return depths;
    }
}
