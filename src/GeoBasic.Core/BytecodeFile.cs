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
    private static readonly JsonSerializerOptions MetadataOptions = CreateMetadataOptions();

    public static void Write(string path, BytecodeArtifact artifact)
    {
        ValidateKind(artifact.Kind, artifact.Syntax);
        byte[] metadata;
        try
        {
            metadata = JsonSerializer.SerializeToUtf8Bytes(artifact.Syntax, MetadataOptions);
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
        string destination = Path.GetFullPath(path);
        string temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".geobasic-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temporary, stream.ToArray());
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    public static BytecodeArtifact Read(string path)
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
            return Read(bytes, fullPath);
        }
        catch (BasicException)
        {
            throw;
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

            using var stream = new MemoryStream(bytes, 0, payloadLength, writable: false);
            using var reader = new BinaryReader(stream, Utf8, leaveOpen: false);
            if (!reader.ReadBytes(Magic.Length).AsSpan().SequenceEqual(Magic))
                throw new InvalidDataException("Unrecognised GeoBasic bytecode header.");
            if (reader.ReadInt32() != FormatVersion)
                throw new InvalidDataException("Unsupported GeoBasic bytecode format version.");

            var kind = (BytecodeArtifactKind)reader.ReadByte();
            int metadataLength = ReadCount(reader, remainingBytes: true);
            byte[] metadata = ReadBytes(reader, metadataLength);
            var syntax = JsonSerializer.Deserialize<ProgramSyntax>(metadata, MetadataOptions)
                ?? throw new InvalidDataException("Missing source metadata.");
            ValidateKind(kind, syntax);

            int bodyCount = ReadCount(reader, remainingBytes: true);
            var bodies = new List<BytecodeBody>();
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < bodyCount; index++)
            {
                var key = ReadString(reader) ?? throw new InvalidDataException("Missing bytecode body key.");
                if (!keys.Add(key))
                    throw new InvalidDataException($"Duplicate bytecode body '{key}'.");
                int instructionCount = ReadCount(reader, remainingBytes: true);
                var instructions = new List<Instruction>();
                for (int instructionIndex = 0; instructionIndex < instructionCount; instructionIndex++)
                    instructions.Add(ReadInstruction(reader, instructionCount));
                ValidateTransactionRegions(instructions);
                bodies.Add(new BytecodeBody(key, instructions));
            }

            if (stream.Position != stream.Length)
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

    private static Instruction ReadInstruction(BinaryReader reader, int count)
    {
        var code = (OpCode)reader.ReadByte();
        if (!Enum.IsDefined(code))
            throw new InvalidDataException("Unknown bytecode instruction.");
        int line = reader.ReadInt32();
        int column = reader.ReadInt32();
        if (line < 1 || column < 1)
            throw new InvalidDataException("Invalid source location in bytecode.");

        var span = new SourceSpan(line, column) { SourceName = ReadString(reader) };
        var text = ReadString(reader);
        var type = ReadString(reader);
        int operand = reader.ReadInt32();
        long integer = reader.ReadInt64();
        double number = reader.ReadDouble();
        bool flag = reader.ReadBoolean();

        if (code is OpCode.Jump or OpCode.JumpIfTrue or OpCode.JumpIfFalse or OpCode.ForTest or OpCode.ForNext or
            OpCode.ForEachTest or OpCode.ForEachNext or
            OpCode.TryEnter or OpCode.CatchStart or OpCode.FinallyStart or OpCode.TransactionEnter)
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

    private static int ReadCount(BinaryReader reader, bool remainingBytes)
    {
        int length = reader.ReadInt32();
        if (length < 0 || remainingBytes && length > reader.BaseStream.Length - reader.BaseStream.Position)
            throw new InvalidDataException("Invalid bytecode length.");
        return length;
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

    private static string? ReadString(BinaryReader reader)
    {
        int length = reader.ReadInt32();
        if (length == -1)
            return null;
        if (length < 0 || length > reader.BaseStream.Length - reader.BaseStream.Position)
            throw new InvalidDataException("Invalid bytecode string length.");
        return Utf8.GetString(ReadBytes(reader, length));
    }

    private static byte[] ReadBytes(BinaryReader reader, int length)
    {
        byte[] bytes = reader.ReadBytes(length);
        if (bytes.Length != length)
            throw new EndOfStreamException("Unexpected end of bytecode.");
        return bytes;
    }

    private static JsonSerializerOptions CreateMetadataOptions()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type == typeof(Stmt))
                SetDerivedTypes(info, typeof(DimStmt), typeof(AssignStmt), typeof(PrintStmt), typeof(ExprStmt),
                    typeof(ReturnStmt), typeof(IfStmt), typeof(WhileStmt), typeof(ForStmt), typeof(ForEachStmt),
                    typeof(TryStmt), typeof(ThrowStmt), typeof(AsyncStmt), typeof(TransactionStmt));
            else if (info.Type == typeof(Expr))
                SetDerivedTypes(info, typeof(LiteralExpr), typeof(NameExpr), typeof(MemberExpr), typeof(CallExpr),
                    typeof(NewExpr), typeof(UnaryExpr), typeof(BinaryExpr), typeof(NewArrayExpr), typeof(IndexExpr),
                    typeof(BaseExpr), typeof(CastExpr), typeof(BuiltinNameExpr));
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
        return options;
    }

    private static void SetDerivedTypes(JsonTypeInfo info, params Type[] types)
    {
        info.PolymorphismOptions = new JsonPolymorphismOptions { TypeDiscriminatorPropertyName = "$kind" };
        foreach (var type in types)
            info.PolymorphismOptions.DerivedTypes.Add(new JsonDerivedType(type, type.Name));
    }

    // Literal values require an explicit tag: a Double whose value is 1 must remain
    // a Double after a round trip, rather than becoming an Integer or JsonElement.
    private sealed class LiteralValueConverter : JsonConverter<object>
    {
        public override object? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
                return null;

            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            var value = root.GetProperty("value");
            return root.GetProperty("type").GetString() switch
            {
                "Integer" => value.GetInt64(),
                "Double" => value.GetDouble(),
                "Boolean" => value.GetBoolean(),
                "String" => value.GetString(),
                _ => throw new JsonException("Unknown BASIC literal type.")
            };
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
