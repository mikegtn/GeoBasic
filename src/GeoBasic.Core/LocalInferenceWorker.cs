using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;

namespace GeoBasic.Core;

/// <summary>A bounded lease on the process-local Foundry SDK session.</summary>
internal sealed class LocalInferenceWorker : IDisposable
{
    private static readonly SemaphoreSlim Gate = new(1);
    private static readonly UTF8Encoding Utf8 = new(false);
    private static readonly Lazy<string> BridgeCommand = new(CreateBridgeCommand);
    private static Session? current;
    private readonly Session session;
    private const int Active = 0, Complete = 1, Interrupted = 2;
    private int state;
    private int disposed;

    static LocalInferenceWorker()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Interlocked.Exchange(ref current, null)?.Dispose();
    }

    private LocalInferenceWorker(Session session) => this.session = session;

    internal Stream Output => session.Process.StandardOutput.BaseStream;

    internal static LocalInferenceWorker Start(string payload, CancellationToken cancellation, SourceSpan span)
    {
        // Wait only briefly for a just-cancelled operation to release its pipe
        // and model. An open stream cannot block its own reader indefinitely.
        if (!Gate.Wait(TimeSpan.FromSeconds(2), cancellation))
            throw new BasicException(span, "Local inference is busy. Complete or close the active local operation first.");
        LocalInferenceWorker? worker = null;
        bool transferred = false;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            string? executable = Environment.GetEnvironmentVariable("GEOBASIC_INFERENCE_PYTHON");
            if (string.IsNullOrWhiteSpace(executable)) executable = OperatingSystem.IsWindows() ? "python" : "python3";
            var settings = new SessionSettings(executable, CacheDirectory(span), Environment.GetEnvironmentVariable("PYTHONPATH"));
            if (current is not null && (current.Settings != settings || current.Process.HasExited))
                Interlocked.Exchange(ref current, null)?.Dispose();
            current ??= new Session(settings);
            worker = new LocalInferenceWorker(current);
            using var interruption = cancellation.Register(worker.Interrupt);
            current.Process.StandardInput.WriteLineAsync(payload.AsMemory(), cancellation).GetAwaiter().GetResult();
            current.Process.StandardInput.FlushAsync(cancellation).GetAwaiter().GetResult();
            cancellation.ThrowIfCancellationRequested();
            transferred = true;
            return worker;
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException or ArgumentException)
        {
            cancellation.ThrowIfCancellationRequested();
            throw new BasicException(span, "Could not launch local inference. Install Python with the Foundry Local SDK and set GEOBASIC_INFERENCE_PYTHON to its executable.");
        }
        finally
        {
            if (!transferred)
            {
                if (worker is not null) worker.Dispose();
                else Gate.Release();
            }
        }
    }

    private static string CreateBridgeCommand()
    {
        using var input = typeof(LocalInferenceWorker).Assembly.GetManifestResourceStream("GeoBasic.Core.LocalInferenceBridge.py")
            ?? throw new InvalidOperationException("The local inference bridge is missing.");
        using var encoded = new MemoryStream();
        using (var gzip = new GZipStream(encoded, CompressionLevel.Optimal, leaveOpen: true)) input.CopyTo(gzip);
        string data = Convert.ToBase64String(encoded.ToArray());
        return $"import gzip,base64; exec(compile(gzip.decompress(base64.b64decode('{data}')),'<GeoBasic local inference>','exec'))";
    }

    private static string CacheDirectory(SourceSpan span)
    {
        const string variable = "GEOBASIC_INFERENCE_CACHE";
        string? path = Environment.GetEnvironmentVariable(variable);
        if (!string.IsNullOrWhiteSpace(path))
        {
            if (!Path.IsPathFullyQualified(path)) throw new BasicException(span, $"{variable} must be an absolute path.");
            return Path.GetFullPath(path);
        }
        string applicationData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        if (!Path.IsPathFullyQualified(applicationData))
            throw new BasicException(span, $"Cannot determine the user's local inference cache. Set {variable} to an absolute path.");
        return Path.Combine(applicationData, OperatingSystem.IsWindows() ? "GeoBasic" : "geobasic", "inference-models");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        try
        {
            if (Volatile.Read(ref state) != Complete || session.Process.HasExited)
            {
                Interlocked.CompareExchange(ref current, null, session);
                session.Interrupt();
                session.Dispose();
            }
        }
        finally { Gate.Release(); }
    }

    internal void MarkComplete() => Interlocked.CompareExchange(ref state, Complete, Active);

    internal void Interrupt()
    {
        if (Interlocked.CompareExchange(ref state, Interrupted, Active) == Active)
            session.Interrupt();
    }

    internal static void ResetIdleSession()
    {
        if (!Gate.Wait(TimeSpan.FromSeconds(10)))
            throw new InvalidOperationException("The local inference worker did not release its operation lease.");
        try { Interlocked.Exchange(ref current, null)?.Dispose(); }
        finally { Gate.Release(); }
    }

    private sealed record SessionSettings(string Executable, string Cache, string? PythonPath);

    private sealed class Session : IDisposable
    {
        private readonly Task diagnostics;
        private int disposed;

        internal Session(SessionSettings settings)
        {
            Settings = settings;
            var info = new ProcessStartInfo(settings.Executable)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = Utf8, StandardOutputEncoding = Utf8, StandardErrorEncoding = Utf8
            };
            info.ArgumentList.Add("-u");
            info.ArgumentList.Add("-c");
            info.ArgumentList.Add(BridgeCommand.Value);
            info.Environment["PYTHONIOENCODING"] = "utf-8";
            info.Environment["GEOBASIC_INFERENCE_CACHE"] = settings.Cache;
            Process = System.Diagnostics.Process.Start(info) ?? throw new InvalidOperationException("Could not start the local inference worker.");
            // Drain native logging separately. Diagnostics can contain prompts or model paths.
            diagnostics = Process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        }

        internal SessionSettings Settings { get; }
        internal Process Process { get; }

        internal void Interrupt()
        {
            try { if (!Process.HasExited) Process.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException) { }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            try
            {
                try { Process.StandardInput.Close(); }
                catch (IOException) { }
                if (!Process.WaitForExit(1000))
                {
                    Interrupt();
                    Process.WaitForExit(5000);
                }
                try { diagnostics.Wait(TimeSpan.FromSeconds(2)); }
                catch (AggregateException) { }
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException) { }
            finally { Process.Dispose(); }
        }
    }
}
