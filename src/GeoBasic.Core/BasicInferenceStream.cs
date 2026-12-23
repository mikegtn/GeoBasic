using System.Text;

namespace GeoBasic.Core;

internal sealed record InferenceEvent(string? Kind, string Data);
internal sealed record InferenceStreamUpdate(string? Delta = null, JsonValue? Result = null);

/// <summary>A live text stream that owns its response and publishes a result only on completion.</summary>
internal sealed class BasicInferenceStream : IDisposable
{
    private const int Open = 0;
    private const int Finishing = 1;
    private const int Complete = 2;
    private const int Closed = 3;
    private const int Expiring = 4;
    private const int TimedOut = 5;
    private readonly IDisposable response;
    private readonly CancellationTokenSource deadline = new();
    private readonly CancellationToken deadlineToken;
    private readonly Timer expiryTimer;
    private readonly EventReader reader;
    private readonly Func<InferenceEvent?, SourceSpan, InferenceStreamUpdate> parse;
    private readonly Action<JsonValue>? onComplete;
    private readonly Action? onClosed;
    private readonly Action? interruptRead;
    private readonly TaskCompletionSource released = new();
    private JsonValue? result;
    private int state;
    private int reading;
    private int expirationThread;

    internal BasicInferenceStream(IDisposable response, Stream body, TimeSpan remaining,
        long sizeLimit, Func<InferenceEvent?, SourceSpan, InferenceStreamUpdate> parse,
        Action<JsonValue>? onComplete, Action? onClosed, Action? interruptRead = null)
    {
        this.response = response;
        deadlineToken = deadline.Token;
        reader = new EventReader(body, sizeLimit);
        this.parse = parse;
        this.onComplete = onComplete;
        this.onClosed = onClosed;
        this.interruptRead = interruptRead;
        // Assign the disabled timer before scheduling it, so even a very short
        // remaining deadline has a fully initialized stream to release.
        expiryTimer = new Timer(_ => Expire(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        expiryTimer.Change(remaining, Timeout.InfiniteTimeSpan);
    }

    internal bool IsComplete => Volatile.Read(ref state) == Complete;
    internal bool IsClosed => Volatile.Read(ref state) is Complete or Closed or TimedOut;
    internal Task Released => released.Task;

    internal JsonValue Result(SourceSpan span) => IsComplete ? result! :
        throw new BasicException(span, "Inference stream result is available only after successful completion.");

    /// <summary>Reads the next nonempty visible-text delta. Nothing signals successful completion.</summary>
    internal string? Read(SourceSpan span, CancellationToken cancellation)
    {
        if (IsComplete) return null;
        if (Volatile.Read(ref state) != Open) throw TerminalError(span);
        if (Interlocked.CompareExchange(ref reading, 1, 0) != 0)
            throw new BasicException(span, "An inference stream can have only one active reader.");
        try
        {
            if (Volatile.Read(ref state) != Open) throw TerminalError(span);
            using var readCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation, deadlineToken);
            // The local subprocess pipe can have a synchronous OS read pending;
            // terminate that transport to wake it promptly on cancellation.
            using var interruption = interruptRead is null ? default : readCancellation.Token.Register(interruptRead);
            while (true)
            {
                readCancellation.Token.ThrowIfCancellationRequested();
                var update = parse(reader.Read(span, readCancellation.Token), span);
                readCancellation.Token.ThrowIfCancellationRequested();
                if (update.Result is not null)
                    Finish(update.Result, span);
                else if (Volatile.Read(ref state) != Open)
                    throw TerminalError(span);
                if (!string.IsNullOrEmpty(update.Delta)) return update.Delta;
                if (IsComplete) return null;
            }
        }
        catch (OperationCanceledException)
        {
            Close();
            cancellation.ThrowIfCancellationRequested();
            throw TerminalError(span);
        }
        catch (BasicException)
        {
            Close();
            if (IsTimingOut) throw TerminalError(span);
            throw;
        }
        catch (Exception error) when (error is IOException or HttpRequestException or InvalidOperationException or ArgumentException or
            NotSupportedException or System.Text.Json.JsonException or OverflowException)
        {
            bool closed = IsClosed;
            Close();
            cancellation.ThrowIfCancellationRequested();
            throw closed || IsTimingOut ? TerminalError(span) :
                new BasicException(span, "Inference stream received an invalid or interrupted provider response.");
        }
        finally { Volatile.Write(ref reading, 0); }
    }

    private void Finish(JsonValue completed, SourceSpan span)
    {
        if (Interlocked.CompareExchange(ref state, Finishing, Open) != Open)
            throw TerminalError(span);
        try
        {
            onComplete?.Invoke(completed);
            result = completed;
            Volatile.Write(ref state, Complete);
        }
        catch
        {
            Volatile.Write(ref state, Closed);
            throw;
        }
        finally { Release(); }
    }

    internal void Close()
    {
        int original = Interlocked.CompareExchange(ref state, Closed, Open);
        if (original == Open)
            Release();
        else if (original == Expiring)
            WaitForExpiration();
    }

    private void Expire()
    {
        // Only the owner of the terminal state may cancel the read, dispose the
        // transport or release a pending conversation turn. A finishing stream
        // already owns that cleanup and has reached the provider's terminal event.
        if (Interlocked.CompareExchange(ref state, Expiring, Open) != Open) return;
        Volatile.Write(ref expirationThread, Environment.CurrentManagedThreadId);
        try { Release(); }
        catch (Exception) { /* All cleanup is attempted; timer callbacks cannot propagate to a BASIC caller. */ }
        finally
        {
            Volatile.Write(ref state, TimedOut);
            released.TrySetResult();
        }
    }

    private void Release()
    {
        try
        {
            expiryTimer.Dispose();
            try { deadline.Cancel(); }
            finally
            {
                try { response.Dispose(); }
                finally
                {
                    deadline.Dispose();
                    onClosed?.Invoke();
                }
            }
        }
        finally
        {
            // The expiry owner additionally publishes the TimedOut state after cleanup.
            if (Volatile.Read(ref state) != Expiring) released.TrySetResult();
        }
    }

    public void Dispose() => Close();

    private bool IsTimingOut => Volatile.Read(ref state) is Expiring or TimedOut;

    private void WaitForExpiration()
    {
        // A read awakened by expiration should observe released conversation
        // state. Do not wait inside the expiry callback itself.
        if (Environment.CurrentManagedThreadId != Volatile.Read(ref expirationThread))
            released.Task.GetAwaiter().GetResult();
    }

    private BasicException TerminalError(SourceSpan span)
    {
        if (!IsTimingOut) return new BasicException(span, "Inference stream is closed.");
        WaitForExpiration();
        return new BasicException(span, "Inference stream timed out.");
    }

    /// <summary>Incremental, byte-bounded UTF-8 server-sent event reader.</summary>
    private sealed class EventReader(Stream body, long sizeLimit)
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly byte[] buffer = new byte[8192];
        private int position;
        private int available;
        private long bytesRead;
        private bool afterCarriageReturn;
        private bool firstLine = true;

        public InferenceEvent? Read(SourceSpan span, CancellationToken cancellation)
        {
            string? kind = null;
            var data = new StringBuilder();
            bool hasData = false;
            while (true)
            {
                string? line = ReadLine(span, cancellation);
                if (line is null)
                {
                    if (hasData) throw new BasicException(span, "Inference stream ended during an event.");
                    return null;
                }
                if (line.Length == 0)
                {
                    if (hasData) return new InferenceEvent(kind, data.ToString());
                    kind = null;
                    continue;
                }
                if (line[0] == ':') continue;
                int colon = line.IndexOf(':');
                string field = colon < 0 ? line : line[..colon];
                string value = colon < 0 ? "" : line[(colon + 1)..];
                if (value.StartsWith(' ')) value = value[1..];
                if (field == "event") kind = value;
                else if (field == "data")
                {
                    if (hasData) data.Append('\n');
                    data.Append(value);
                    hasData = true;
                }
            }
        }

        private string? ReadLine(SourceSpan span, CancellationToken cancellation)
        {
            using var line = new MemoryStream();
            while (true)
            {
                int next = ReadByte(span, cancellation);
                if (next < 0)
                {
                    if (line.Length != 0) throw new BasicException(span, "Inference stream ended during a line.");
                    return null;
                }
                if (afterCarriageReturn)
                {
                    afterCarriageReturn = false;
                    if (next == '\n') continue;
                }
                if (next is '\r' or '\n')
                {
                    afterCarriageReturn = next == '\r';
                    string text = Utf8.GetString(line.GetBuffer(), 0, (int)line.Length);
                    if (firstLine)
                    {
                        firstLine = false;
                        if (text.StartsWith('\ufeff')) text = text[1..];
                    }
                    return text;
                }
                line.WriteByte((byte)next);
            }
        }

        private int ReadByte(SourceSpan span, CancellationToken cancellation)
        {
            if (position == available)
            {
                cancellation.ThrowIfCancellationRequested();
                available = body.ReadAsync(buffer.AsMemory(), cancellation).AsTask().GetAwaiter().GetResult();
                position = 0;
                bytesRead += available;
                if (bytesRead > sizeLimit) throw new BasicException(span, "Inference stream response exceeds its 16 MiB size limit.");
                if (available == 0) return -1;
            }
            return buffer[position++];
        }
    }
}
