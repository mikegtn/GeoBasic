using System.Text.Json;

namespace GeoBasic.Core;

/// <summary>Persistent HTTP tile cache shared between GeoBasic sessions.</summary>
internal sealed class MapTileCache
{
    internal sealed record Entry(byte[] Bytes, DateTimeOffset Expires, string? ETag,
        DateTimeOffset? LastModified, TimeSpan? MaxAge, bool NoCache);

    private const long DiskLimit = 128 * 1024 * 1024;
    private const long MemoryLimit = 32 * 1024 * 1024;
    private const long MaxEntryFileBytes = 3 * 1024 * 1024;
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Entry> Memory = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private static long memorySize;
    private static int writes;
    private readonly string directory;

    internal MapTileCache(string? directory)
    {
        string applicationData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(applicationData))
            applicationData = Path.GetTempPath();
        this.directory = directory ?? Path.Combine(applicationData, "GeoBasic", "MapTiles", "v1");
    }

    internal Entry? Get(string key)
    {
        lock (Gate)
        {
            string path = FilePath(key);
            if (Memory.TryGetValue(path, out var value)) return value;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length <= 0 || info.Length > MaxEntryFileBytes) return null;
                using var file = File.OpenRead(path);
                var entry = JsonSerializer.Deserialize<Entry>(file);
                if (entry?.Bytes is null || entry.Bytes.Length is <= 0 or > 2 * 1024 * 1024) return null;
                Remember(path, entry);
                return entry;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            { return null; }
        }
    }

    internal void Put(string key, Entry entry)
    {
        lock (Gate)
        {
            string path = FilePath(key);
            Remember(path, entry);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(directory);
                using (var file = File.Create(temporary)) JsonSerializer.Serialize(file, entry);
                File.Move(temporary, path, overwrite: true);
                // The cache stays bounded while avoiding a directory scan for each tile.
                if (++writes % 16 == 0) TrimDisk();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            { TryDelete(temporary); }
        }
    }

    internal void Remove(string key)
    {
        lock (Gate)
        {
            string path = FilePath(key);
            Forget(path);
            TryDelete(path);
        }
    }

    private string FilePath(string key) => Path.Combine(directory, key + ".tile");

    private static void Remember(string path, Entry entry)
    {
        Forget(path);
        while (Memory.Count > 0 && memorySize + entry.Bytes.Length > MemoryLimit)
            Forget(Memory.First().Key);
        Memory.Add(path, entry);
        memorySize += entry.Bytes.Length;
    }

    private static void Forget(string path)
    {
        if (Memory.Remove(path, out var previous)) memorySize -= previous.Bytes.Length;
    }

    private void TrimDisk()
    {
        var files = new DirectoryInfo(directory).GetFiles("*.tile")
            .Where(file => file.Name.Length == 69 && file.Name.AsSpan(0, 64).ToString().All(Uri.IsHexDigit))
            .OrderBy(file => file.LastWriteTimeUtc).ToArray();
        long size = files.Sum(file => file.Length);
        int count = files.Length;
        foreach (var file in files)
        {
            if (size <= DiskLimit && count <= 4096) break;
            long length = file.Length;
            TryDelete(file.FullName);
            size -= length;
            count--;
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException) { }
    }
}
