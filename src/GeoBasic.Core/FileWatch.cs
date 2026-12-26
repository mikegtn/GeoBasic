using System.Diagnostics;

namespace GeoBasic.Core;

/// <summary>Compares a file, or the entries of a directory or a directory tree, with how they last looked and queues each path that changed.</summary>
internal sealed class FileWatch
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan LongestDelay = TimeSpan.FromSeconds(2);

    private readonly record struct Entry(bool IsDirectory, long Length, DateTime Modified);

    private readonly bool isDirectory;
    private readonly bool includeSubdirectories;
    private readonly TimeSpan? timeout;
    private readonly CancellationTokenSource stop;
    private readonly Dictionary<string, TimeSpan> unsettled = new(StringComparer.Ordinal);
    private readonly Queue<string> changes = new();
    private Dictionary<string, Entry> reported;

    /// <summary>The full path being watched.</summary>
    internal string Path { get; }

    /// <summary>Completes when the timeout has passed, or the watch has been stopped or has failed.</summary>
    internal Task<object?> Completion { get; }

    internal FileWatch(string path, bool includeSubdirectories, TimeSpan? timeout, CancellationToken cancellation)
    {
        Path = FullPath(path);
        isDirectory = Directory.Exists(Path);
        // A file may not exist yet, but a mistyped directory would otherwise be watched for ever.
        if (!isDirectory && !Directory.Exists(System.IO.Path.GetDirectoryName(Path)))
            throw new DirectoryNotFoundException($"Could not find a file or directory to watch at '{Path}'.");
        this.includeSubdirectories = includeSubdirectories;
        this.timeout = timeout;
        // Look now, so that changes made as soon as Watch returns are noticed.
        reported = Look([], cancellation) ?? throw new IOException($"'{Path}' cannot be read.");
        stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        Completion = Task.Run(RunAsync);
    }

    internal static string FullPath(string path) =>
        System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));

    internal bool HasChanges
    {
        get { lock (changes) return changes.Count > 0; }
    }

    internal bool TryTakeChange(out string? path)
    {
        lock (changes) return changes.TryDequeue(out path);
    }

    internal void Stop()
    {
        try
        {
            stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It ended by itself first.
        }
    }

    private async Task<object?> RunAsync()
    {
        using (stop)
        {
            var clock = Stopwatch.StartNew();
            var previous = new Dictionary<string, Entry>(reported, StringComparer.Ordinal);
            var delay = Interval;
            for (bool last = false; !last;)
            {
                var remaining = timeout - clock.Elapsed;
                last = remaining <= delay;
                await Task.Delay(last ? TimeSpan.FromTicks(Math.Max(0, remaining!.Value.Ticks)) : delay, stop.Token).ConfigureAwait(false);

                var started = clock.Elapsed;
                // Keep the last view when the location cannot be reached for a moment.
                var current = Look(previous, stop.Token) ?? previous;
                Compare(previous, current, started, last);
                previous = current;
                // Leave a large or slow directory alone for most of the time.
                delay = TimeSpan.FromTicks(Math.Max(Interval.Ticks, (clock.Elapsed - started).Ticks * 10));
            }
            return null;
        }
    }

    // A change is reported when two looks agree, so a file is normally reported once it has been written.
    // One that never stops changing is still reported from time to time.
    private void Compare(Dictionary<string, Entry> previous, Dictionary<string, Entry> current, TimeSpan now, bool last)
    {
        foreach (var path in reported.Keys.Union(current.Keys).Order(StringComparer.Ordinal).ToArray())
        {
            Entry? before = Find(reported, path), after = Find(current, path);
            if (before == after)
            {
                unsettled.Remove(path);
                continue;
            }
            unsettled.TryAdd(path, now);
            if (!last && after != Find(previous, path) && now - unsettled[path] < LongestDelay)
                continue;

            unsettled.Remove(path);
            if (after is { } entry)
                reported[path] = entry;
            else
                reported.Remove(path);
            lock (changes)
                if (!changes.Contains(path))
                    changes.Enqueue(path);
        }

        static Entry? Find(Dictionary<string, Entry> entries, string path) =>
            entries.TryGetValue(path, out var entry) ? entry : null;
    }

    private Dictionary<string, Entry>? Look(Dictionary<string, Entry> previous, CancellationToken cancellation)
    {
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var subdirectories = new Queue<string>();
        try
        {
            if (isDirectory)
                AddContents(Path);
            else
                Add(Directory.Exists(Path) ? new DirectoryInfo(Path) : new FileInfo(Path));
        }
        catch (DirectoryNotFoundException)
        {
            return new(StringComparer.Ordinal);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        while (subdirectories.TryDequeue(out var directory))
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                AddContents(directory);
            }
            catch (DirectoryNotFoundException)
            {
                // It has just been deleted or moved.
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Its contents look as they did before, so one that cannot be read does not hold back the others.
                string inside = directory + System.IO.Path.DirectorySeparatorChar;
                foreach (var (path, entry) in previous)
                    if (path.StartsWith(inside, StringComparison.Ordinal))
                        entries.TryAdd(path, entry);
            }
        }
        return entries;

        void AddContents(string directory)
        {
            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos("*",
                new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
            {
                Add(entry);
                // Following a link could lead back to a directory that contains it.
                if (includeSubdirectories && entry is DirectoryInfo && !FileSystemLibrary.IsLink(entry.FullName, entry.Attributes))
                    subdirectories.Enqueue(entry.FullName);
            }
        }

        void Add(FileSystemInfo entry)
        {
            try
            {
                // Adding a file to a directory changes its date, but only its own entries are being watched.
                if (entry.Exists)
                    entries[entry.FullName] = entry is FileInfo file
                        ? new Entry(false, file.Length, file.LastWriteTimeUtc) : new Entry(true, 0, default);
            }
            catch (FileNotFoundException)
            {
                // It went away while it was being read, so treat it as gone.
            }
        }
    }
}
