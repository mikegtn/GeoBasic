using GeoBasic.Core;

internal static class LocalInferenceTests
{
    internal static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-local-inference-");
        string[] variables = ["PYTHONPATH", "GEOBASIC_INFERENCE_PYTHON", "GEOBASIC_INFERENCE_CACHE"];
        var original = variables.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "foundry_local_sdk.py"), Fixture);
            foreach (string package in new[] { "foundry_local_sdk", "foundry_local_sdk_winml" })
            {
                string metadata = Directory.CreateDirectory(Path.Combine(directory.FullName, package + "-1.2.4.dist-info")).FullName;
                File.WriteAllText(Path.Combine(metadata, "METADATA"), $"Metadata-Version: 2.1\nName: {package.Replace('_', '-')}\nVersion: 1.2.4\n");
            }
            Environment.SetEnvironmentVariable("PYTHONPATH", directory.FullName);
            Environment.SetEnvironmentVariable("GEOBASIC_INFERENCE_PYTHON", OperatingSystem.IsWindows() ? "python" : "python3");
            foreach (bool compiled in new[] { false, true })
            {
                string cache = Directory.CreateDirectory(Path.Combine(directory.FullName, compiled ? "compiled-cache" : "source-cache")).FullName;
                Environment.SetEnvironmentVariable("GEOBASIC_INFERENCE_CACHE", cache);
                using var output = new StringWriter();
                try { Execute(directory.FullName, Source, compiled, output); }
                catch (Exception failure) { throw new InvalidOperationException($"Local inference failed after:\n{output}", failure); }
                string[] expected = ["FakeNPU", "NPU", "GPU", "not downloaded", "NPU", "NPU", "CPU", "CPU", "CPU response",
                    "GPU", "no fallback", "True", "True", "busy", "CPU", " response", "True", "CPU", "True", "CPU response",
                    "invalid device", "blocked", "blocked stream", "True", "cancelled", "False", "CPU response", "invalid client"];
                string[] actual = output.ToString().ReplaceLineEndings("\n").TrimEnd().Split('\n');
                Require(actual.SequenceEqual(expected), $"Unexpected local inference output ({compiled}):\n{output}");
                Require(File.Exists(Path.Combine(cache, "fixture-npu.downloaded")), "Local download was not explicitly performed.");
            }
        }
        finally
        {
            LocalInferenceWorker.ResetIdleSession();
            foreach (string variable in variables) Environment.SetEnvironmentVariable(variable, original[variable]);
            directory.Delete(recursive: true);
        }
        try { BasicEngine.Check("Print Inference.LocalHardware()"); }
        catch (BasicException) { return; }
        throw new InvalidOperationException("Local inference should require Import.");
    }

    private static void Execute(string directory, string source, bool compiled, TextWriter output)
    {
        if (!compiled) { BasicEngine.Run(source, output); return; }
        string path = Path.Combine(directory, "LocalInference.bas");
        string artifact = Path.ChangeExtension(path, ".blc");
        File.WriteAllText(path, source);
        BasicEngine.CompileFile(path, artifact);
        BasicEngine.RunFile(artifact, output);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private const string Source = """
        Import Inference
        Sub Completed(text As String)
            Print "unexpected completion"
        End Sub
        Dim messages = ParseJson("[{""role"":""user"",""content"":""Hello""}]")
        Print Inference.LocalHardware().JsonGet("providers").JsonAt(0).JsonGet("name").JsonString()
        Print Inference.LocalModels().JsonAt(0).JsonGet("variants").JsonAt(0).JsonGet("device").JsonString()
        Print Inference.LocalChat("fixture", messages, 20).JsonGet("local").JsonGet("device").JsonString()
        Try
            Print Inference.LocalChat("fixture", messages, "NPU")
        Catch problem
            Print "not downloaded"
        End Try
        Print Inference.LocalDownload("fixture", "NPU").JsonGet("device").JsonString()
        Print Inference.LocalChat("fixture", messages).JsonGet("local").JsonGet("device").JsonString()
        Print Inference.LocalChat("fixture", messages, "CPU", 20).JsonGet("local").JsonGet("device").JsonString()
        Print Inference.LocalChat("fixture-cpu", messages).JsonGet("local").JsonGet("device").JsonString()
        Print Inference.LocalQuery("fixture", "Hello", "CPU")
        Print Inference.LocalChat("fallback", messages).JsonGet("local").JsonGet("device").JsonString()
        Try
            Print Inference.LocalChat("fallback", messages, "NPU")
        Catch problem
            Print "no fallback"
        End Try
        Print Inference.LocalPrepare("fakenpu").JsonGet("success").JsonBool()
        Print Inference.LocalHardware().JsonGet("providers").JsonAt(0).JsonGet("registered").JsonBool()
        Dim streamed = Inference.LocalStream("fixture", messages, "CPU", 20)
        Try
            Print Inference.LocalHardware()
        Catch problem
            Print "busy"
        End Try
        Print streamed.Read()
        Print streamed.Read()
        Print streamed.Read() = Nothing
        Print streamed.Result.JsonGet("local").JsonGet("device").JsonString()
        Print Inference.LocalHardware().JsonGet("providers").JsonAt(0).JsonGet("registered").JsonBool()
        Dim early = Inference.LocalStream("fixture", messages)
        early.Close()
        Print Inference.LocalQuery("fixture", "Hello", "CPU")
        Try
            Print Inference.LocalQuery("fixture", "Hello", "TPU")
        Catch problem
            Print "invalid device"
        End Try
        Try
            Transaction
                Print Inference.LocalHardware()
            End Transaction
        Catch problem
            Print "blocked"
        End Try
        Try
            Transaction
                Dim prohibited = Inference.LocalStream("fixture", messages)
            End Transaction
        Catch problem
            Print "blocked stream"
        End Try
        Print Inference.LocalPrepare("FakeNPU").JsonGet("success").JsonBool()
        Try
            Wait(Inference.LocalQuery("fixture", "slow", "CPU") As String, Completed, Seconds(0.25))
        Catch problem
            Print "cancelled"
        End Try
        Print Inference.LocalHardware().JsonGet("providers").JsonAt(0).JsonGet("registered").JsonBool()
        Print Inference.LocalQuery("fixture", "Hello", "CPU")
        Try
            Print Inference.LocalQuery("invalid", "Hello", "CPU")
        Catch problem
            Print "invalid client"
        End Try
        """;

    // This replaces only the optional external SDK. The actual embedded bridge,
    // process isolation, selection, stream parser and GeoBasic runtime are exercised.
    private const string Fixture = """
        import os
        import time
        from types import SimpleNamespace as S
        from pathlib import Path

        class Configuration:
            def __init__(self, **options):
                self.directory = Path(options['model_cache_dir'])

        class Value:
            def __init__(self, data): self.data = data
            def model_dump(self, **options): return self.data

        class Client:
            def __init__(self, model):
                self.model = model
                self.model_id = 'wrong-id' if model.alias == 'invalid' else model.id
                self.settings = S()
            def complete_chat(self, messages):
                if messages[-1]['content'] == 'slow': time.sleep(15)
                return Value({'model': self.model.id, 'choices': [{'index': 0, 'finish_reason': 'stop',
                    'message': {'role': 'assistant', 'content': self.model.device + ' response'}}],
                    'usage': {'prompt_tokens': 5, 'completion_tokens': 2, 'total_tokens': 7}})
            def complete_streaming_chat(self, messages):
                yield Value({'model': self.model.id, 'choices': [{'index': 0, 'delta': {'content': self.model.device}}]})
                yield Value({'choices': [{'index': 0, 'delta': {'content': ' response'}, 'finish_reason': 'stop'}],
                    'usage': {'prompt_tokens': 5, 'completion_tokens': 2, 'total_tokens': 7}})

        class Variant:
            def __init__(self, alias, device, directory, cached=True, fails=False):
                self.alias, self.device, self.cached, self.fails = alias, device, cached, fails
                self.id = alias + '-' + device.lower()
                self.marker = directory / (self.id + '.downloaded')
                self.info = S(runtime=S(device_type=device, execution_provider='Fake' + device),
                    file_size_mb=1, context_length=4096, task='chat-completion', license='MIT')
                self.loaded = False
                self.variants = [self]
            @property
            def is_cached(self): return self.cached or self.marker.exists()
            @property
            def is_loaded(self): return self.loaded
            def download(self): self.marker.touch()
            def load(self):
                if self.fails: raise RuntimeError('device unavailable')
                if not self.is_cached: raise RuntimeError('unexpected implicit download')
                self.loaded = True
            def unload(self): self.loaded = False
            def get_chat_client(self):
                assert self.loaded
                return Client(self)

        class Catalog:
            def __init__(self, directory):
                self.models = [S(alias=alias, variants=variants) for alias, variants in {
                    'fixture': [Variant('fixture', 'NPU', directory, cached=False), Variant('fixture', 'GPU', directory), Variant('fixture', 'CPU', directory)],
                    'fallback': [Variant('fallback', 'NPU', directory, fails=True), Variant('fallback', 'GPU', directory)],
                    'invalid': [Variant('invalid', 'CPU', directory)]}.items()]
            def list_models(self): return self.models
            def get_model(self, name): return next((m for m in self.models if m.alias == name), None)
            def get_model_variant(self, name): return next((v for m in self.models for v in m.variants if v.id == name), None)

        class FoundryLocalManager:
            instance = None
            @classmethod
            def initialize(cls, configuration):
                cls.instance = cls(configuration.directory)
            def __init__(self, directory):
                self.catalog = Catalog(directory)
                self.prepared = False
            def discover_eps(self): return [S(name='FakeNPU', is_registered=self.prepared)]
            def download_and_register_eps(self, names):
                assert names == ['FakeNPU']
                self.prepared = True
                return S(success=True, status='Completed', registered_eps=['FakeNPU'], failed_eps=[])
        """;
}
