using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace GeoBasic.Core;

/// <summary>Versioned, portable binary container for executable code and its language metadata.</summary>
internal static class BytecodeFile
{
    private static readonly byte[] Magic = "BLBC"u8.ToArray();
    private const int FormatVersion = 1;
    private const int DigestLength = 32;
    internal const int MaxFileLength = 256 * 1024 * 1024;
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    // The worker only reads images. Keep the reflection-based desktop writer
    // out of the reader's static initialisation and trimming dependency graph.
    private static class MetadataWriter
    {
        internal static readonly JsonSerializerOptions Options = CreateMetadataOptions(new DefaultJsonTypeInfoResolver());
    }

    private static readonly JsonTypeInfo<ProgramSyntax> ProgramInfo = ReadInfo<ProgramSyntax>(fastSpans: true);
    private static readonly JsonTypeInfo<SourceSpan> SpanInfo = ReadInfo<SourceSpan>(fastSpans: false);

    private static JsonTypeInfo<T> ReadInfo<T>(bool fastSpans)
    {
        var options = CreateMetadataOptions(BytecodeMetadataContext.Default, fastSpans);
        options.MakeReadOnly();
        return (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T));
    }

    internal static byte[] Encode(BytecodeArtifact artifact)
    {
        ValidateKind(artifact.Kind, artifact.Syntax);
        byte[] metadata;
        try
        {
            metadata = JsonSerializer.SerializeToUtf8Bytes(artifact.Syntax, MetadataWriter.Options);
        }
        catch (Exception error) when (error is JsonException or NotSupportedException)
        {
            throw new BasicException(artifact.Syntax.Span, $"Cannot encode bytecode metadata: {error.Message}");
        }
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Utf8, leaveOpen: true))
        {
            writer.Write(Magic);
            writer.Write(FormatVersion);
            writer.Write((byte)artifact.Kind);
            writer.Write(metadata.Length);
            writer.Write(metadata);
            writer.Write(artifact.Code.Bodies.Count);

            foreach (var body in artifact.Code.Bodies)
            {
                WriteString(writer, body.Key);
                writer.Write(body.Instructions.Count);
                foreach (var instruction in body.Instructions)
                {
                    writer.Write((byte)instruction.Code);
                    writer.Write(instruction.Span.Line);
                    writer.Write(instruction.Span.Column);
                    WriteString(writer, instruction.Span.SourceName);
                    WriteString(writer, instruction.Text);
                    WriteString(writer, instruction.TypeName);
                    writer.Write(instruction.Operand);
                    writer.Write(instruction.Integer);
                    writer.Write(instruction.Double);
                    writer.Write(instruction.Flag);
                }
            }
        }

        if (stream.Length > MaxFileLength - DigestLength)
            throw new BasicException(artifact.Syntax.Span, "Compiled bytecode exceeds the supported file size.");

        // Finish encoding and checksum calculation before opening the destination.
        byte[] digest = SHA256.HashData(stream.GetBuffer().AsSpan(0, checked((int)stream.Length)));
        stream.Write(digest);
        return stream.ToArray();
    }

    public static void Write(string path, BytecodeArtifact artifact)
    {
        var bytes = Encode(artifact);
        string destination = Path.GetFullPath(path);
        string temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".geobasic-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    public static BytecodeArtifact Read(string path) => Read(ReadBytes(path), Path.GetFullPath(path));

    internal static byte[] ReadBytes(string path)
    {
        string fullPath = Path.GetFullPath(path);
        var span = new SourceSpan(1, 1) { SourceName = fullPath };
        try
        {
            // Read one file handle so atomic module replacements cannot mix file metadata and
            // contents, and permit a store update to rename the file while this reader finishes.
            byte[] bytes;
            using (var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete))
            {
                long length = stream.Length;
                if (length < Magic.Length + sizeof(int) + DigestLength || length > MaxFileLength)
                    throw new InvalidDataException("Unsupported bytecode file size.");

                bytes = new byte[(int)length];
                stream.ReadExactly(bytes);
                if (stream.ReadByte() != -1)
                    throw new InvalidDataException("Bytecode file changed while reading.");
            }
            return bytes;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException)
        {
            throw new BasicException(span, $"Invalid GeoBasic bytecode: {error.Message}");
        }
    }

    internal static BytecodeArtifact Read(byte[] bytes, string sourceName)
    {
        var span = new SourceSpan(1, 1) { SourceName = sourceName };
        try
        {
            if (bytes.Length < Magic.Length + sizeof(int) + DigestLength || bytes.Length > MaxFileLength)
                throw new InvalidDataException("Unsupported bytecode file size.");
            int payloadLength = bytes.Length - DigestLength;
            var digest = SHA256.HashData(bytes.AsSpan(0, payloadLength));
            if (!digest.AsSpan().SequenceEqual(bytes.AsSpan(payloadLength)))
                throw new InvalidDataException("Bytecode checksum does not match.");

            var reader = new PayloadReader(bytes.AsSpan(0, payloadLength));
            if (!reader.ReadBytes(Magic.Length).SequenceEqual(Magic))
                throw new InvalidDataException("Unrecognised GeoBasic bytecode header.");
            if (reader.ReadInt32() != FormatVersion)
                throw new InvalidDataException("Unsupported GeoBasic bytecode format version.");

            var kind = (BytecodeArtifactKind)reader.ReadByte();
            int metadataLength = reader.ReadCount();
            var metadata = reader.ReadBytes(metadataLength);
            var syntax = SourceSpanConverter.ReadMetadata(metadata)
                ?? throw new InvalidDataException("Missing source metadata.");
            ValidateKind(kind, syntax);

            int bodyCount = reader.ReadCount();
            var bodies = new List<BytecodeBody>();
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < bodyCount; index++)
            {
                var key = reader.ReadString() ?? throw new InvalidDataException("Missing bytecode body key.");
                if (!keys.Add(key))
                    throw new InvalidDataException($"Duplicate bytecode body '{key}'.");
                int instructionCount = reader.ReadCount();
                var instructions = new List<Instruction>();
                for (int instructionIndex = 0; instructionIndex < instructionCount; instructionIndex++)
                    instructions.Add(ReadInstruction(ref reader, instructionCount));
                ValidateTransactionRegions(instructions);
                bodies.Add(new BytecodeBody(key, instructions));
            }

            if (reader.Remaining != 0)
                throw new InvalidDataException("Unexpected trailing bytecode data.");
            return new BytecodeArtifact(kind, syntax, new BytecodeProgram(bodies));
        }
        catch (BasicException)
        {
            throw;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            JsonException or ArgumentException or InvalidOperationException or NotSupportedException or OverflowException or FormatException or KeyNotFoundException)
        {
            throw new BasicException(span, $"Invalid GeoBasic bytecode: {error.Message}");
        }
    }

    private static void ValidateKind(BytecodeArtifactKind kind, ProgramSyntax syntax)
    {
        switch (kind)
        {
            case BytecodeArtifactKind.Program when syntax.ModuleName is null && syntax.Imports.Count == 0:
            case BytecodeArtifactKind.Module when !string.IsNullOrWhiteSpace(syntax.ModuleName) && syntax.Statements.Count == 0:
                return;
            default:
                throw new InvalidDataException("Bytecode kind does not match its source metadata.");
        }
    }

    private static Instruction ReadInstruction(ref PayloadReader reader, int count)
    {
        var code = (OpCode)reader.ReadByte();
        if (!Enum.IsDefined(code))
            throw new InvalidDataException("Unknown bytecode instruction.");
        int line = reader.ReadInt32();
        int column = reader.ReadInt32();
        if (line < 1 || column < 1)
            throw new InvalidDataException("Invalid source location in bytecode.");

        var span = new SourceSpan(line, column) { SourceName = reader.ReadSourceName() };
        var text = reader.ReadString();
        if (code == OpCode.PushDecimal && !DecimalSupport.Canonical(text, out _))
            throw new InvalidDataException("Invalid Decimal operand.");
        var type = reader.ReadString();
        int operand = reader.ReadInt32();
        long integer = reader.ReadInt64();
        double number = reader.ReadDouble();
        bool flag = reader.ReadByte() != 0;

        if (code is OpCode.Jump or OpCode.JumpIfTrue or OpCode.JumpIfFalse or OpCode.ForTest or OpCode.ForNext or
            OpCode.ForEachTest or OpCode.ForEachNext or
            OpCode.TryEnter or OpCode.CatchStart or OpCode.FinallyStart or OpCode.TransactionEnter or OpCode.LeaveLoop)
        {
            if (operand < 0 || operand >= count)
                throw new InvalidDataException("Bytecode jump target is outside its body.");
        }
        if (code is OpCode.CallRoutine or OpCode.CallMethod or OpCode.NewObject or OpCode.PackArguments or
            OpCode.AsyncStartRoutine or OpCode.AsyncStartMethod or OpCode.WaitStartRoutine or OpCode.WaitStartMethod)
        {
            if (operand < 0)
                throw new InvalidDataException("Negative bytecode argument count.");
        }
        if (code is OpCode.AsyncStart or OpCode.AsyncStartRoutine &&
            (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(type)))
            throw new InvalidDataException("Async bytecode instruction requires a sender and result type.");
        if (code == OpCode.AsyncStartMethod && string.IsNullOrWhiteSpace(type))
            throw new InvalidDataException("Async method bytecode instruction requires a result type.");
        if (code == OpCode.WaitStartRoutine && (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(type)))
            throw new InvalidDataException("Wait bytecode instruction requires a sender and result type.");
        if (code == OpCode.WaitStartMethod && string.IsNullOrWhiteSpace(type))
            throw new InvalidDataException("Wait method bytecode instruction requires a result type.");

        return new Instruction(code, span, text, type, operand, integer, number, flag);
    }

    private static void ValidateTransactionRegions(IReadOnlyList<Instruction> instructions)
    {
        if (!instructions.Any(instruction => instruction.Code is OpCode.TransactionEnter or OpCode.EndTransaction))
            return;

        var regions = new Stack<int>();
        var owners = new int[instructions.Count];
        for (int i = 0; i < instructions.Count; i++)
        {
            owners[i] = regions.TryPeek(out int end) ? end : -1;
            var instruction = instructions[i];
            if (instruction.Code == OpCode.TransactionEnter)
            {
                int target = instruction.Operand;
                if (target <= i || target >= instructions.Count ||
                    (owners[i] >= 0 && target >= owners[i]) || instructions[target].Code != OpCode.EndTransaction)
                    throw new InvalidDataException("Invalid bytecode transaction region.");
                regions.Push(target);
            }
            else if (instruction.Code == OpCode.EndTransaction && (!regions.TryPop(out int target) || target != i))
                throw new InvalidDataException("Invalid bytecode transaction marker.");
        }
        if (regions.Count != 0)
            throw new InvalidDataException("Unterminated bytecode transaction region.");

        // A branch within the protected range may land on its end marker. All
        // other transfers across its boundary must execute the transaction entry.
        for (int i = 0; i < instructions.Count; i++)
        {
            var instruction = instructions[i];
            if (instruction.Code is OpCode.Jump or OpCode.JumpIfTrue or OpCode.JumpIfFalse or OpCode.ForTest or OpCode.ForNext or
                OpCode.ForEachTest or OpCode.ForEachNext or OpCode.TryEnter or OpCode.CatchStart or OpCode.FinallyStart)
            {
                if (owners[i] != owners[instruction.Operand])
                    throw new InvalidDataException("Bytecode branch crosses a transaction boundary.");
            }
        }
    }

    private static void WriteString(BinaryWriter writer, string? text)
    {
        if (text is null)
        {
            writer.Write(-1);
            return;
        }

        var bytes = Utf8.GetBytes(text);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    // Decode directly from the checksummed payload. Source names repeat across long
    // runs of instructions, so reuse the last strictly decoded name when bytes match.
    private ref struct PayloadReader(ReadOnlySpan<byte> payload)
    {
        private ReadOnlySpan<byte> remaining = payload;
        private ReadOnlySpan<byte> lastSourceBytes;
        private string? lastSourceName;
        private ShortString[]? shortStrings;

        private readonly record struct ShortString(ulong First, ulong Last, int Length, string Text);

        public readonly int Remaining => remaining.Length;

        public ReadOnlySpan<byte> ReadBytes(int length)
        {
            if ((uint)length > (uint)remaining.Length)
                throw new EndOfStreamException("Unexpected end of bytecode.");
            var result = remaining[..length];
            remaining = remaining[length..];
            return result;
        }

        public byte ReadByte() => ReadBytes(1)[0];
        public int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(ReadBytes(sizeof(int)));
        public long ReadInt64() => BinaryPrimitives.ReadInt64LittleEndian(ReadBytes(sizeof(long)));
        public double ReadDouble() => BitConverter.Int64BitsToDouble(ReadInt64());

        public int ReadCount()
        {
            int length = ReadInt32();
            if (length < 0 || length > Remaining)
                throw new InvalidDataException("Invalid bytecode length.");
            return length;
        }

        private int ReadStringLength()
        {
            int length = ReadInt32();
            if (length < -1 || length > Remaining)
                throw new InvalidDataException("Invalid bytecode string length.");
            return length;
        }

        public string? ReadString()
        {
            int length = ReadStringLength();
            if (length <= 0)
                return length == -1 ? null : string.Empty;
            var bytes = ReadBytes(length);
            if (length > 16)
                return Utf8.GetString(bytes);

            // The overlapping ends cover all bytes. Keep the complete key so
            // a collision never changes strict UTF-8 decoding.
            ulong first = length >= 8 ? BinaryPrimitives.ReadUInt64LittleEndian(bytes) :
                length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) |
                    ((ulong)BinaryPrimitives.ReadUInt32LittleEndian(bytes[^4..]) << 32) :
                length >= 2 ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) | ((uint)bytes[^1] << 16) : bytes[0];
            ulong last = length > 8 ? BinaryPrimitives.ReadUInt64LittleEndian(bytes[^8..]) : 0;
            var entries = shortStrings ??= new ShortString[256];
            ref var entry = ref entries[HashCode.Combine(first, last, length) & (entries.Length - 1)];
            if (entry.Length == length && entry.First == first && entry.Last == last)
                return entry.Text;

            var text = Utf8.GetString(bytes);
            entry = new ShortString(first, last, length, text);
            return text;
        }

        public string? ReadSourceName()
        {
            int length = ReadStringLength();
            if (length == -1)
                return null;
            var bytes = ReadBytes(length);
            if (lastSourceName is null || !bytes.SequenceEqual(lastSourceBytes))
            {
                lastSourceName = Utf8.GetString(bytes);
                lastSourceBytes = bytes;
            }
            return lastSourceName;
        }
    }

    private static JsonSerializerOptions CreateMetadataOptions(IJsonTypeInfoResolver resolver, bool fastSpans = false)
    {
        resolver = resolver.WithAddedModifier(info =>
        {
            if (info.Type == typeof(Stmt))
                SetDerivedTypes(info, typeof(DimStmt), typeof(AssignStmt), typeof(PrintStmt), typeof(ExprStmt),
                    typeof(ReturnStmt), typeof(IfStmt), typeof(WhileStmt), typeof(ForStmt), typeof(ForEachStmt),
                    typeof(TryStmt), typeof(ThrowStmt), typeof(AsyncStmt), typeof(TransactionStmt),
                    typeof(ConstStmt), typeof(ExitStmt), typeof(ContinueStmt));
            else if (info.Type == typeof(Expr))
                SetDerivedTypes(info, typeof(LiteralExpr), typeof(NameExpr), typeof(MemberExpr), typeof(CallExpr),
                    typeof(NewExpr), typeof(UnaryExpr), typeof(BinaryExpr), typeof(NewArrayExpr), typeof(IndexExpr),
                    typeof(BaseExpr), typeof(CastExpr), typeof(BuiltinNameExpr), typeof(FunctionRefExpr), typeof(ClosureExpr));
            else if (info.Type == typeof(MemberDecl))
                SetDerivedTypes(info, typeof(FieldDecl), typeof(PropertyDecl), typeof(RoutineDecl));
        });

        var options = new JsonSerializerOptions
        {
            TypeInfoResolver = resolver,
            MaxDepth = 256,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true
        };
        options.Converters.Add(new LiteralValueConverter());
        if (fastSpans)
            options.Converters.Add(new SourceSpanConverter());
        return options;
    }

    private static void SetDerivedTypes(JsonTypeInfo info, params Type[] types)
    {
        info.PolymorphismOptions = new JsonPolymorphismOptions { TypeDiscriminatorPropertyName = "$kind" };
        foreach (var type in types)
            info.PolymorphismOptions.DerivedTypes.Add(new JsonDerivedType(type, type.Name));
    }

    private sealed class SourceSpanConverter : JsonConverter<SourceSpan>
    {
        // Metadata decoding is synchronous. Scope the cache to this read on the
        // current thread and release it even when malformed metadata is rejected.
        [ThreadStatic] private static byte[]? lastSourceBytes;
        [ThreadStatic] private static string? lastSourceName;

        internal static ProgramSyntax? ReadMetadata(ReadOnlySpan<byte> metadata)
        {
            try
            {
                return JsonSerializer.Deserialize(metadata, ProgramInfo);
            }
            finally
            {
                lastSourceBytes = null;
                lastSourceName = null;
            }
        }

        private static string? ReadSourceName(ref Utf8JsonReader reader)
        {
            if (reader.TokenType == JsonTokenType.Null)
                return null;
            // The serialized spelling includes any JSON escapes. Cache by exact
            // spelling and limit temporary copies of unusually large names.
            if (reader.HasValueSequence || reader.ValueSpan.Length > 4096)
                return reader.GetString();
            if (lastSourceBytes is null || !reader.ValueSpan.SequenceEqual(lastSourceBytes))
            {
                lastSourceName = reader.GetString();
                lastSourceBytes = reader.ValueSpan.ToArray();
            }
            return lastSourceName;
        }

        public override SourceSpan Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            // Source spans are ubiquitous in the syntax tree. Both compilers
            // write this property order, so decode it directly when possible.
            var probe = reader;
            if (probe.TokenType == JsonTokenType.StartObject &&
                probe.Read() && probe.TokenType == JsonTokenType.PropertyName && probe.ValueTextEquals("Line"u8) &&
                probe.Read() && probe.TokenType == JsonTokenType.Number && probe.TryGetInt32(out int line) &&
                probe.Read() && probe.TokenType == JsonTokenType.PropertyName && probe.ValueTextEquals("Column"u8) &&
                probe.Read() && probe.TokenType == JsonTokenType.Number && probe.TryGetInt32(out int column) &&
                probe.Read() && probe.TokenType == JsonTokenType.PropertyName && probe.ValueTextEquals("SourceName"u8) &&
                probe.Read() && probe.TokenType is JsonTokenType.String or JsonTokenType.Null)
            {
                string? sourceName = ReadSourceName(ref probe);
                if (probe.Read() && probe.TokenType == JsonTokenType.EndObject)
                {
                    reader = probe;
                    return new SourceSpan(line, column) { SourceName = sourceName };
                }
            }

            // Accept the same noncanonical property ordering and apply the same
            // required-member and type validation as earlier runtime versions.
            return JsonSerializer.Deserialize(ref reader, SpanInfo);
        }

        public override void Write(Utf8JsonWriter writer, SourceSpan value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value, SpanInfo);
    }

    // Literal values require an explicit tag: a Double whose value is 1 must remain
    // a Double after a round trip, rather than becoming an Integer or JsonElement.
    private sealed class LiteralValueConverter : JsonConverter<object>
    {
        public override object? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
                return null;

            if (TryReadCanonicalLiteral(ref reader, out var literal))
                return literal;

            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            var value = root.GetProperty("value");
            return root.GetProperty("type").GetString() switch
            {
                "Integer" => value.GetInt64(),
                "Double" => value.GetDouble(),
                "Decimal" when value.ValueKind == JsonValueKind.String &&
                    DecimalSupport.Canonical(value.GetString(), out var exact) => exact,
                "Boolean" => value.GetBoolean(),
                "String" => value.GetString(),
                _ => throw new JsonException("Unknown BASIC literal type.")
            };
        }

        private static bool TryReadCanonicalLiteral(ref Utf8JsonReader reader, out object? literal)
        {
            literal = null;
            var probe = reader;
            if (probe.TokenType != JsonTokenType.StartObject ||
                !probe.Read() || probe.TokenType != JsonTokenType.PropertyName ||
                probe.ValueIsEscaped || !probe.ValueTextEquals("type"u8) ||
                !probe.Read() || probe.TokenType != JsonTokenType.String || probe.ValueIsEscaped)
                return false;

            var tag = probe;
            if (!probe.Read() || probe.TokenType != JsonTokenType.PropertyName ||
                probe.ValueIsEscaped || !probe.ValueTextEquals("value"u8) ||
                !probe.Read() || probe.TokenType is not (JsonTokenType.Number or JsonTokenType.String or
                    JsonTokenType.True or JsonTokenType.False or JsonTokenType.Null))
                return false;

            var value = probe;
            // Require the complete two-field shape before decoding the value.
            // The document reader handles additional fields and duplicate keys.
            if (!probe.Read() || probe.TokenType != JsonTokenType.EndObject)
                return false;

            if (value.TokenType is (JsonTokenType.String or JsonTokenType.Null) && tag.ValueTextEquals("String"u8))
            {
                try
                {
                    literal = value.GetString();
                }
                catch (InvalidOperationException)
                {
                    // An invalid string can tokenise successfully. Use the
                    // existing reader to report its decoding error.
                    return false;
                }
            }
            else if (value.TokenType is (JsonTokenType.True or JsonTokenType.False) && tag.ValueTextEquals("Boolean"u8))
                literal = value.TokenType == JsonTokenType.True;
            else if (value.TokenType == JsonTokenType.Number && tag.ValueTextEquals("Integer"u8) &&
                value.TryGetInt64(out long integer))
                literal = integer;
            else if (value.TokenType == JsonTokenType.Number && tag.ValueTextEquals("Double"u8) &&
                value.TryGetDouble(out double number))
                literal = number;
            else
                return false;

            reader = probe;
            return true;
        }

        public override void Write(Utf8JsonWriter writer, object value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            switch (value)
            {
                case long integer:
                    writer.WriteString("type", "Integer");
                    writer.WriteNumber("value", integer);
                    break;
                case decimal exact:
                    writer.WriteString("type", "Decimal");
                    writer.WriteString("value", DecimalSupport.Format(exact));
                    break;
                case double number:
                    writer.WriteString("type", "Double");
                    writer.WriteNumber("value", number);
                    break;
                case bool boolean:
                    writer.WriteString("type", "Boolean");
                    writer.WriteBoolean("value", boolean);
                    break;
                case string text:
                    writer.WriteString("type", "String");
                    writer.WriteString("value", text);
                    break;
                default:
                    throw new JsonException("Unsupported BASIC literal type.");
            }
            writer.WriteEndObject();
        }
    }
}

// Keep the existing metadata writer and its exact property ordering. The reader
// has a closed set of syntax node types and can use generated JSON contracts.
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(ProgramSyntax))]
[JsonSerializable(typeof(DimStmt))]
[JsonSerializable(typeof(AssignStmt))]
[JsonSerializable(typeof(PrintStmt))]
[JsonSerializable(typeof(ExprStmt))]
[JsonSerializable(typeof(ReturnStmt))]
[JsonSerializable(typeof(IfStmt))]
[JsonSerializable(typeof(WhileStmt))]
[JsonSerializable(typeof(ForStmt))]
[JsonSerializable(typeof(ForEachStmt))]
[JsonSerializable(typeof(TryStmt))]
[JsonSerializable(typeof(ThrowStmt))]
[JsonSerializable(typeof(AsyncStmt))]
[JsonSerializable(typeof(TransactionStmt))]
[JsonSerializable(typeof(ConstStmt))]
[JsonSerializable(typeof(ExitStmt))]
[JsonSerializable(typeof(ContinueStmt))]
[JsonSerializable(typeof(LiteralExpr))]
[JsonSerializable(typeof(NameExpr))]
[JsonSerializable(typeof(MemberExpr))]
[JsonSerializable(typeof(CallExpr))]
[JsonSerializable(typeof(NewExpr))]
[JsonSerializable(typeof(UnaryExpr))]
[JsonSerializable(typeof(BinaryExpr))]
[JsonSerializable(typeof(NewArrayExpr))]
[JsonSerializable(typeof(IndexExpr))]
[JsonSerializable(typeof(BaseExpr))]
[JsonSerializable(typeof(CastExpr))]
[JsonSerializable(typeof(FunctionRefExpr))]
[JsonSerializable(typeof(ClosureExpr))]
[JsonSerializable(typeof(BuiltinNameExpr))]
[JsonSerializable(typeof(FieldDecl))]
[JsonSerializable(typeof(PropertyDecl))]
[JsonSerializable(typeof(RoutineDecl))]
internal sealed partial class BytecodeMetadataContext : JsonSerializerContext;
