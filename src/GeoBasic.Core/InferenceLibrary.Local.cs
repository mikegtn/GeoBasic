using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace GeoBasic.Core;

internal static partial class InferenceLibrary
{
    private static readonly TimeSpan LocalDiscoveryTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan LocalGenerationTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan LocalDownloadTimeout = TimeSpan.FromMinutes(30);

    private static object InvokeLocal(string operation, IReadOnlyList<object?> arguments,
        SourceSpan span, CancellationToken cancellation)
    {
        var request = new JsonObject { ["operation"] = operation.ToLowerInvariant() };
        bool generates = operation is "QUERY" or "CHAT" or "STREAM";
        if (operation == "PREPARE" && arguments.Count != 0)
            request["provider"] = LocalIdentifier((string)arguments[0]!, "execution provider", span);
        if (generates || operation == "DOWNLOAD")
        {
            request["model"] = LocalIdentifier((string)arguments[0]!, "model alias or variant identifier", span);
            int index = generates ? 2 : 1;
            string device = index < arguments.Count && arguments[index] is string specified
                ? LocalDevice(specified, span) : "AUTO";
            if (index < arguments.Count && arguments[index] is string) index++;
            request["device"] = device;
            if (generates)
            {
                request["messages"] = operation == "QUERY"
                    ? new JsonArray(Message("user", (string)arguments[1]!))
                    : ReadMessages(arguments[1] as JsonValue ?? throw new BasicException(span, "Local inference requires chat messages."), span);
                long maxTokens = index < arguments.Count ? (long)arguments[index]! : 512;
                if (maxTokens is <= 0 or > 1_000_000)
                    throw new BasicException(span, "Inference maxTokens must be between 1 and 1,000,000.");
                request["maxTokens"] = maxTokens;
            }
        }
        TimeSpan timeout = generates ? LocalGenerationTimeout : operation is "DOWNLOAD" or "PREPARE"
            ? LocalDownloadTimeout : LocalDiscoveryTimeout;
        var stream = OpenLocalOperation(request, timeout, span, cancellation);
        if (operation == "STREAM") return stream;
        using (stream)
        {
            while (stream.Read(span, cancellation) is not null) { }
            JsonValue result = stream.Result(span);
            return operation == "QUERY" ? result.Get("text", span).Element.GetString()! : result;
        }
    }

    private static string LocalIdentifier(string value, string kind, SourceSpan span)
    {
        value = value.Trim();
        if (value.Length is 0 or > 512 || value.Any(char.IsControl))
            throw new BasicException(span, $"Local inference requires a valid {kind}.");
        return value;
    }

    private static string LocalDevice(string device, SourceSpan span) => device.Trim().ToUpperInvariant() switch
    {
        "AUTO" => "AUTO", "CPU" => "CPU", "GPU" => "GPU", "NPU" => "NPU",
        _ => throw new BasicException(span, "Local inference device must be Auto, CPU, GPU or NPU.")
    };

    private static BasicInferenceStream OpenLocalOperation(JsonObject request, TimeSpan timeout,
        SourceSpan span, CancellationToken cancellation)
    {
        string payload = request.ToJsonString();
        if (Encoding.UTF8.GetByteCount(payload) > MaxMessageBytes)
            throw new BasicException(span, "Local inference exceeds its 16 MiB request limit.");
        long start = Stopwatch.GetTimestamp();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(timeout);
        LocalInferenceWorker? worker = null;
        try
        {
            worker = LocalInferenceWorker.Start(payload, deadline.Token, span);
            TimeSpan remaining = timeout - Stopwatch.GetElapsedTime(start);
            if (remaining <= TimeSpan.Zero) throw new BasicException(span, "Local inference timed out while opening.");
            var operationWorker = worker;
            var stream = new BasicInferenceStream(worker, worker.Output, remaining, MaxMessageBytes,
                new LocalInferenceProtocol(Text(request["operation"])!, Text(request["device"]), operationWorker.MarkComplete).Process,
                _ => operationWorker.MarkComplete(), null, operationWorker.Interrupt);
            worker = null;
            return stream;
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        { throw new BasicException(span, "Local inference timed out while opening."); }
        finally { worker?.Dispose(); }
    }

    private sealed class LocalInferenceProtocol(string operation, string? requestedDevice, Action markReusable)
    {
        private JsonObject? local;
        private StreamingProtocol? streaming;

        internal InferenceStreamUpdate Process(InferenceEvent? item, SourceSpan span)
        {
            if (item is null) throw new BasicException(span,
                "Local inference worker ended before returning a result. Check the Python SDK and model execution provider.");
            if (item.Kind == "error")
            {
                var error = ParseObject(item.Data, "Local inference returned an invalid error.", span);
                var message = Text(error["message"]);
                if (error["recoverable"] is System.Text.Json.Nodes.JsonValue flag && flag.TryGetValue(out bool recoverable) && recoverable)
                    markReusable();
                throw new BasicException(span, message is { Length: > 0 and <= 1024 } ? message : "Local inference failed.");
            }
            if (item.Kind == "metadata")
            {
                if (local is not null || operation is not ("query" or "chat" or "stream")) throw InvalidLocalResponse(span);
                local = ParseObject(item.Data, "Local inference returned invalid hardware metadata.", span);
                string model = ValidateDescriptor(local, span);
                streaming = new StreamingProtocol(Dialect.Compatible, model);
                return new InferenceStreamUpdate();
            }
            if (item.Kind == "result" && local is null && operation is "hardware" or "prepare" or "models" or "download")
            {
                var result = JsonValue.Parse(Encoding.UTF8.GetBytes(item.Data));
                if (result.Kind != (operation == "models" ? "Array" : "Object")) throw InvalidLocalResponse(span);
                if (operation == "download") ValidateDescriptor(ParseObject(item.Data, "Invalid local model download result.", span), span);
                return new InferenceStreamUpdate(Result: result);
            }
            if (item.Kind == "chat" && local is not null && operation is "query" or "chat")
            {
                var response = ParseObject(item.Data, "Local inference returned an invalid chat response.", span);
                var turn = ReadOpenAiTurn(Text(local["modelId"])!, response, span);
                if (turn.Calls.Length != 0) throw new BasicException(span, "Local inference returned unsolicited tool calls.");
                var reply = new Reply(turn.Text, turn.Model, turn.FinishReason, turn.Usage, [], response).ToJson();
                return new InferenceStreamUpdate(Result: AttachHardware(reply, span));
            }
            if (streaming is not null && operation == "stream" && item.Kind is "chunk" or "done")
            {
                var update = streaming.Process(new InferenceEvent(null, item.Kind == "done" ? "[DONE]" : item.Data), span);
                return update.Result is null ? update : update with { Result = AttachHardware(update.Result, span) };
            }
            throw InvalidLocalResponse(span);
        }

        private string ValidateDescriptor(JsonObject descriptor, SourceSpan span)
        {
            string? model = Text(descriptor["modelId"]);
            string? device = Text(descriptor["device"]);
            if (string.IsNullOrWhiteSpace(model) || device is not ("CPU" or "GPU" or "NPU") ||
                string.IsNullOrWhiteSpace(Text(descriptor["executionProvider"]))) throw InvalidLocalResponse(span);
            if (requestedDevice is not (null or "AUTO") && device != requestedDevice)
                throw new BasicException(span, "Local inference returned a model on a different device than requested.");
            return model;
        }

        private JsonValue AttachHardware(JsonValue reply, SourceSpan span)
        {
            var value = ParseObject(reply.ToJson(), "Invalid local inference result.", span);
            value["local"] = local!.DeepClone();
            return JsonValue.Parse(Encoding.UTF8.GetBytes(value.ToJsonString()));
        }

        private static BasicException InvalidLocalResponse(SourceSpan span) =>
            new(span, "Local inference worker returned an invalid response.");
    }
}
