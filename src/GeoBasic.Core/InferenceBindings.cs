namespace GeoBasic.Core;

/// <summary>Native conversation and live inference stream contracts.</summary>
internal static class InferenceBindings
{
    internal const string ConversationType = "InferenceConversation";
    internal const string StreamType = "InferenceStream";
    internal static readonly string[] TypeNames = [ConversationType, StreamType];

    internal static string? CanonicalType(string name) => TypeNames.FirstOrDefault(type =>
        type.Equals(name, StringComparison.OrdinalIgnoreCase));
    internal static bool IsType(string name) => CanonicalType(name) is not null;

    internal static string? PropertyType(string type, string name) => (type, name.ToUpperInvariant()) switch
    {
        (ConversationType, "PROVIDER" or "MODEL") => "String",
        (ConversationType, "HISTORY") => "JsonValue",
        (ConversationType, "TURNCOUNT") => "Integer",
        (StreamType, "ISCOMPLETE" or "ISCLOSED") => "Boolean",
        (StreamType, "RESULT") => "JsonValue",
        _ => null
    };

    private sealed record Method(string Result, params string[][] Signatures);

    private static Method? FindMethod(string type, string name) => (type, name.ToUpperInvariant()) switch
    {
        (ConversationType, "ASK") => new("JsonValue", ["String"], ["String", "Integer"]),
        (ConversationType, "ASKJSON") => new("JsonValue", ["String", "JsonValue"], ["String", "JsonValue", "Integer"]),
        (ConversationType, "ASKWITHTOOLS") => new("JsonValue", ["String", "MCPServer", "String[]"], ["String", "MCPServer", "String[]", "Integer"]),
        (ConversationType, "STREAM") => new(StreamType, ["String"], ["String", "Integer"]),
        (ConversationType, "RESET") => new("Void", Array.Empty<string>()),
        (StreamType, "READ") => new("String?", Array.Empty<string>()),
        (StreamType, "CLOSE") => new("Void", Array.Empty<string>()),
        _ => null
    };

    internal static bool HasMethod(string type, string name) => FindMethod(type, name) is not null;

    internal static string CheckCall(string type, string name, IReadOnlyList<string> arguments, SourceSpan span)
    {
        if (PropertyType(type, name) is not null)
            throw new BasicException(span, $"Member '{name}' is not a method.");
        var method = FindMethod(type, name) ?? throw new BasicException(span, $"{type} has no method named '{name}'.");
        if (!method.Signatures.Any(signature => signature.SequenceEqual(arguments)))
            throw new BasicException(span, $"'{type}.{name}' expects {string.Join(" or ", method.Signatures.Select(signature => $"({string.Join(", ", signature)})"))}.");
        return method.Result;
    }
}

#if !GEOBASIC_BROWSER
public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        private object ReadInferenceMember(object receiver, string name, SourceSpan span) => receiver switch
        {
            BasicInferenceConversation conversation => conversation.ReadMember(name, span),
            BasicInferenceStream stream => name.ToUpperInvariant() switch
            {
                "ISCOMPLETE" => stream.IsComplete,
                "ISCLOSED" => stream.IsClosed,
                "RESULT" => stream.Result(span),
                _ => throw new InvalidOperationException($"Unresolved inference stream member '{name}'.")
            },
            _ => throw new InvalidOperationException("Unresolved inference receiver.")
        };

        private object? CallInferenceMethod(object receiver, string name, object?[] arguments, SourceSpan span)
        {
            if (InTransaction) RejectTransactionEffect(ValueTypeName(receiver) + "." + name, span);
            CheckAsyncCancellation();
            if (receiver is BasicInferenceConversation conversation)
            {
                var result = conversation.CallMethod(name, arguments, span, ActiveCancellation);
                if (result is BasicInferenceStream created) TrackInferenceStream(created);
                else CheckAsyncCancellation();
                return result;
            }
            var stream = (BasicInferenceStream)receiver;
            switch (name.ToUpperInvariant())
            {
                case "CLOSE":
                    stream.Close();
                    return null;
                case "READ":
                    string? delta = stream.Read(span, ActiveCancellation);
                    CheckAsyncCancellation();
                    return delta;
                default:
                    throw new InvalidOperationException($"Unresolved inference stream method '{name}'.");
            }
        }

        private void TrackInferenceStream(BasicInferenceStream stream)
        {
            try
            {
                CheckAsyncCancellation();
                nativeLifetime.Track(stream);
                var lifetime = nativeLifetime;
                _ = stream.Released.ContinueWith(_ => lifetime.Forget(stream), CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                CheckAsyncCancellation();
            }
            catch
            {
                nativeLifetime.Forget(stream);
                stream.Dispose();
                throw;
            }
        }
    }
}
#endif
