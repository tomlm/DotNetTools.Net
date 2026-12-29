namespace System.IO;

// The platform layer: compares snapshots of the folder, because the browser's in-memory file system reports no changes.
public partial class FileSystemWatcher
{
    const int IntervalMs = 500;

    readonly record struct Entry(bool IsDirectory, long Length, DateTime Written);

    sealed class Poll(Dictionary<string, Entry> entries)
    {
        public Dictionary<string, Entry> Entries = entries;
        public Timer? Timer;
    }

    Poll? _poll;

    void StartRaisingEvents()
    {
        _enabled = true;
        if (IsSuspended() || _poll != null) return;
        // The first snapshot is taken here, so that a change made right after this call is seen.
        var poll = _poll = new Poll(Snapshot());
        poll.Timer = new Timer(_ => Check(poll), null, IntervalMs, Timeout.Infinite);
    }

    void StopRaisingEvents()
    {
        _enabled = false;
        if (IsSuspended()) return;
        _poll?.Timer?.Dispose();
        _poll = null;
    }

    void FinalizeDispose() => StopRaisingEvents();

    // There is no buffer to resize.
    static void RestartForInternalBufferSize() { }

    void Check(Poll poll)
    {
        if (_poll != poll) return;
        if (!Directory.Exists(_directory))
        {
            StopRaisingEvents();
            OnError(new ErrorEventArgs(CreateWatchedDirectoryDeletedOrMovedException(_directory)));
            return;
        }

        var before = poll.Entries;
        var now = Snapshot();
        // A file that moved while the snapshot was taken can be missing under both names. Look again.
        if (before.Keys.Any(name => !now.ContainsKey(name))) now = Snapshot();
        poll.Entries = now;
        try
        {
            var created = now.Where(e => !before.TryGetValue(e.Key, out var old) || old.IsDirectory != e.Value.IsDirectory).ToList();
            foreach (var (name, entry) in before.Where(e => !now.TryGetValue(e.Key, out var current) || current.IsDirectory != e.Value.IsDirectory))
            {
                // Nothing says that a file moved, but one that went and one that came with the same size and time are the same file.
                var same = created.Where(c => c.Value == entry).Take(2).ToList();
                if (same.Count == 1)
                {
                    created.Remove(same[0]);
                    if (WantsNames(entry)) NotifyRenameEventArgs(WatcherChangeTypes.Renamed, same[0].Key, name);
                }
                else if (WantsNames(entry)) NotifyFileSystemEventArgs(WatcherChangeTypes.Deleted, name);
            }
            foreach (var (name, entry) in created)
                if (WantsNames(entry)) NotifyFileSystemEventArgs(WatcherChangeTypes.Created, name);

            const NotifyFilters Contents = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.LastAccess | NotifyFilters.Attributes;
            if ((_notifyFilters & Contents) != 0)
                foreach (var (name, entry) in now)
                    if (!entry.IsDirectory && before.TryGetValue(name, out var old) && !old.IsDirectory && old != entry)
                        NotifyFileSystemEventArgs(WatcherChangeTypes.Changed, name);
        }
        finally
        {
            // Only now, so that checks never overlap. Throws if a handler disposed the watcher.
            if (_poll == poll) try { poll.Timer?.Change(IntervalMs, Timeout.Infinite); } catch (ObjectDisposedException) { }
        }
    }

    bool WantsNames(Entry entry) => (_notifyFilters & (entry.IsDirectory ? NotifyFilters.DirectoryName : NotifyFilters.FileName)) != 0;

    /// <summary>Everything in the folder, by its path relative to it.</summary>
    Dictionary<string, Entry> Snapshot()
    {
        var result = new Dictionary<string, Entry>();
        string root = System.IO.Path.GetFullPath(_directory);
        var options = new EnumerationOptions { RecurseSubdirectories = _includeSubdirectories, IgnoreInaccessible = true, AttributesToSkip = 0 };
        try
        {
            foreach (var info in new DirectoryInfo(root).EnumerateFileSystemInfos("*", options))
            {
                try { result[System.IO.Path.GetRelativePath(root, info.FullName)] = info is FileInfo file ? new Entry(false, file.Length, file.LastWriteTimeUtc) : new Entry(true, 0, default); }
                catch (IOException) { } // gone since it was listed
            }
        }
        catch (IOException) { }
        return result;
    }
}
