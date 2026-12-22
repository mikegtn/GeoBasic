#:property PublishAot=false
#:property PublishTrimmed=false

using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

// Compare the actual module-discovery kernel in two GeoBasic.Core assemblies.
// Fixture creation and assembly loading happen outside the timed batches.
if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: dotnet run -c Release --file tests/benchmark_module_lookup.cs -- <previous Core.dll> <current Core.dll>");
    return 2;
}

const int unrelatedFiles = 4096;
const int repetitions = 64;
const int runs = 5;
var directory = Directory.CreateTempSubdirectory("geobasic-module-lookup-benchmark-");
try
{
    // The sole matching file is intentionally mixed-case, as real module
    // lookup is case-insensitive and must search for ambiguous duplicates.
    for (int i = 0; i < unrelatedFiles; i++)
        using (File.Create(Path.Combine(directory.FullName, $"Unrelated{i:D4}.txt"))) { }
    string expected = Path.Combine(directory.FullName, "Wanted.BLC");
    using (File.Create(expected)) { }

    var runtimes = args.Select((path, index) => new LookupRuntime(index == 0 ? "previous" : "current", path)).ToArray();
    object?[] parameters = [directory.FullName, "wanted.blc", null];
    foreach (var runtime in runtimes)
        for (int i = 0; i < 10; i++)
            runtime.Lookup(parameters, expected);

    for (int trial = 0; trial < runs; trial++)
        for (int offset = 0; offset < runtimes.Length; offset++)
        {
            var runtime = runtimes[(trial + offset) % runtimes.Length];
            GC.Collect();
            long before = GC.GetAllocatedBytesForCurrentThread();
            var timer = Stopwatch.StartNew();
            for (int i = 0; i < repetitions; i++)
                runtime.Lookup(parameters, expected);
            timer.Stop();
            runtime.Samples.Add(new(timer.Elapsed.TotalMilliseconds / repetitions,
                (GC.GetAllocatedBytesForCurrentThread() - before) / (double)repetitions));
        }

    Console.WriteLine(JsonSerializer.Serialize(new
    {
        unrelatedFiles, repetitions, runs,
        results = runtimes.Select(runtime => new
        {
            runtime.Name, runtime.Path, runtime.Samples,
            medianMs = runtime.Samples.Select(sample => sample.Milliseconds).Order().ElementAt(runs / 2),
            medianBytes = runtime.Samples.Select(sample => sample.Bytes).Order().ElementAt(runs / 2)
        })
    }, new JsonSerializerOptions { WriteIndented = true }));
    return 0;
}
finally
{
    directory.Delete(recursive: true);
}

internal sealed record Measurement(double Milliseconds, double Bytes);

internal sealed class LookupRuntime
{
    private readonly MethodInfo findMatches;
    public string Name { get; }
    public string Path { get; }
    public List<Measurement> Samples { get; } = [];

    public LookupRuntime(string name, string path)
    {
        Name = name;
        Path = System.IO.Path.GetFullPath(path);
        // Both versions keep the same assembly identity. Separate load
        // contexts prevent one measurement from accidentally using the other.
        var context = new AssemblyLoadContext(name, isCollectible: true);
        var core = context.LoadFromAssemblyPath(Path);
        findMatches = core.GetType("GeoBasic.Core.ModuleStore", throwOnError: true)!
            .GetMethod("FindMatches", BindingFlags.Static | BindingFlags.NonPublic)!;
    }

    public void Lookup(object?[] arguments, string expected)
    {
        var matches = (string[])findMatches.Invoke(null, arguments)!;
        if (matches.Length != 1 || matches[0] != expected)
            throw new InvalidOperationException($"{Name} returned an incorrect module match.");
    }
}
