namespace Zox.Core.Storage;

/// <summary>What a clean pass actually deleted.</summary>
/// <param name="Files">Files removed.</param>
/// <param name="Bytes">Bytes reclaimed.</param>
/// <param name="Failed">Paths that could not be removed — usually a file the
/// running client still has open.</param>
/// <param name="Skipped">Files deliberately left alone: too new, the log Zox is
/// writing to right now, or outside a folder this is allowed to touch.</param>
public sealed record CleanReport(
    int Files, long Bytes, IReadOnlyList<string> Failed, IReadOnlyList<string>? Skipped = null)
{
    public static readonly CleanReport Empty = new(0, 0, Array.Empty<string>());

    /// <summary>One line for the status bar.</summary>
    public string Summary
    {
        get
        {
            if (Files == 0 && Failed.Count == 0)
                return Skipped is { Count: > 0 }
                    ? $"Nothing to clean. Left {Skipped.Count} alone."
                    : "Nothing to clean.";

            string text = $"Removed {Files} file(s), freeing {Bytes / 1024.0 / 1024.0:N1} MB.";

            if (Failed.Count > 0)
                text += $" {Failed.Count} could not be removed.";
            if (Skipped is { Count: > 0 })
                text += $" Left {Skipped.Count} alone.";

            return text;
        }
    }

    /// <summary>Two passes' results as one. The cleaner walks several folders
    /// and the caller should get a single answer, not three.</summary>
    internal CleanReport Merge(CleanReport other) => new(
        Files + other.Files,
        Bytes + other.Bytes,
        Failed.Concat(other.Failed).ToList(),
        (Skipped ?? Array.Empty<string>()).Concat(other.Skipped ?? Array.Empty<string>()).ToList());
}

/// <summary>
/// Deletes Roblox's cache and prunes old log files.
///
/// Two different jobs that the Voidstrap "Cleaner" section presents as one
/// group, so they are one type with two entry points:
///
/// 1. <see cref="CleanDirectory"/> wipes a cache directory outright, because
///    that is what the big red button means. The cache is a re-downloadable
///    derivative, so wiping it is safe — the cost is a slower first launch, and
///    the UI says so rather than pretending it is free.
/// 2. <see cref="PruneOldFiles"/> deletes only files OLDER than the shared
///    retention setting, which is the "after N days" behaviour for logs.
///
/// THREE RULES CAME FROM READING VOIDSTRAP'S OWN CLEANER, and each one exists
/// because the obvious simpler version deletes something it should not:
///
///   AGE IS THE OLDER OF created AND lastWrite, not lastWrite alone. A file
///   copied in yesterday and written to today is not a day old just because
///   it was written today. Voidstrap takes the earlier of the two for the
///   same reason, and it is the difference between a cleaner and a hazard.
///   NEVER DELETE THE LOG BEING WRITTEN RIGHT NOW. Today's file is inside the
///   logs folder being pruned and is newer than the cutoff, so it usually
///   survives by luck — but "usually" is not a property to rely on when the
///   consequence is that every page's logging stops.
///   REFUSE TO TOUCH A ROOT THAT IS NOT OURS. See <see cref="IsSafeRoot"/>.
/// </summary>
public sealed class CacheCleaner
{
    private readonly AppPaths _paths;

    public CacheCleaner(AppPaths? paths = null)
    {
        _paths = paths ?? AppPaths.Instance;
    }

    /// <summary>
    /// Whether this cleaner is allowed to delete inside <paramref name="root"/>.
    ///
    /// A guard against the caller passing the wrong folder, not against a
    /// hostile caller: <c>C:\Windows</c> and its subfolders are refused
    /// outright, and so is anything with no folder name at all. Without this,
    /// one mistyped path turns a "clean my cache" button into a very fast way
    /// to break Windows.
    /// </summary>
    public static bool IsSafeRoot(string? root)
    {
        if (string.IsNullOrWhiteSpace(root))
            return false;

        string full;
        try
        {
            full = Path.GetFullPath(root);
        }
        catch (Exception)
        {
            return false;
        }

        string windows = Path.GetFullPath(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows));

        char[] separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

        string trimmed = full.TrimEnd(separators);
        string trimmedWindows = windows.TrimEnd(separators);

        return !trimmed.Equals(trimmedWindows, StringComparison.OrdinalIgnoreCase)
            && !trimmed.StartsWith(
                trimmedWindows + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrEmpty(Path.GetFileName(trimmed));
    }

    /// <summary>
    /// Empty a directory's contents, keeping the directory itself.
    ///
    /// The directory is kept rather than removed and recreated: Roblox expects
    /// %LOCALAPPDATA%\Roblox\... to exist, and deleting the folder out from
    /// under it is a class of bug this does not need to have.
    /// </summary>
    public CleanReport CleanDirectory(string directory)
    {
        if (!IsSafeRoot(directory) || !Directory.Exists(directory))
            return CleanReport.Empty;

        int files = 0;
        long bytes = 0;
        var failed = new List<string>();

        foreach (string file in SafeEnumerateFiles(directory))
        {
            if (IsProtected(file))
                continue;

            long size = SizeOf(file);

            try
            {
                File.Delete(file);
                files++;
                bytes += size;
            }
            catch (Exception)
            {
                // Locked by the running client, or read-only. Record it and
                // keep going: one stubborn file must not abort the clean.
                // Zox.Core has no logger of its own (the UI's App.Log is in
                // Zox.App), so the report is the record — the caller surfaces
                // it on screen.
                failed.Add(file);
            }
        }

        return new CleanReport(files, bytes, failed);
    }

    /// <summary>
    /// Delete files older than <paramref name="maxAge"/>, recursively. A null
    /// age means "Never", which deletes nothing.
    ///
    /// A file whose age cannot be read is treated as new and kept. Guessing
    /// "old" for an unreadable timestamp is how a cleaner eats something it
    /// should not have.
    /// </summary>
    public CleanReport PruneOldFiles(string directory, TimeSpan? maxAge) =>
        PruneOldFiles(directory, maxAge, keep: null);

    /// <summary>
    /// As <see cref="PruneOldFiles(string, TimeSpan?)"/>, but never deletes
    /// anything in <paramref name="keep"/>.
    /// </summary>
    /// <param name="keep">Absolute paths to spare. Compared full-path and
    /// case-insensitively, because Windows does not care about either.</param>
    public CleanReport PruneOldFiles(
        string directory, TimeSpan? maxAge, IReadOnlySet<string>? keep)
    {
        if (maxAge is not { } age || !IsSafeRoot(directory)
            || !Directory.Exists(directory))
        {
            return CleanReport.Empty;
        }

        DateTime cutoff = DateTime.UtcNow - age;
        int files = 0;
        long bytes = 0;
        var failed = new List<string>();
        var skipped = new List<string>();

        foreach (string file in SafeEnumerateFiles(directory))
        {
            if (keep?.Contains(Path.GetFullPath(file)) == true)
            {
                skipped.Add(file);
                continue;
            }

            // The older of the two timestamps, not lastWrite alone.
            DateTime written = EffectiveAge(file);
            if (written == default || written >= cutoff)
            {
                skipped.Add(file);
                continue;
            }

            long size = SizeOf(file);
            try
            {
                File.Delete(file);
                files++;
                bytes += size;
            }
            catch (Exception)
            {
                failed.Add(file);
            }
        }

        return new CleanReport(files, bytes, failed, skipped);
    }

    /// <summary>
    /// The age of a file: the EARLIER of when it was created and when it was
    /// last written.
    ///
    /// Voidstrap's cleaner does exactly this, and the reasoning is worth
    /// keeping: a file that has sat on disk for a month and was appended to
    /// this morning has still been occupying that month of disk. Using
    /// lastWrite alone would keep it forever, once anything touched it.
    ///
    /// Returns <see cref="DateTime.MinValue"/> when the age cannot be read,
    /// which the callers treat as "unreadable -> keep".
    /// </summary>
    internal static DateTime EffectiveAge(string file)
    {
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists)
                return default;

            DateTime created = info.CreationTimeUtc;
            DateTime written = info.LastWriteTimeUtc;

            return created <= written ? created : written;
        }
        catch (Exception)
        {
            return default;
        }
    }

    /// <summary>
    /// Whether a file is the log the running Zox is writing to.
    ///
    /// Without this the cleaner can delete the file every page logs to, which
    /// does not throw — <c>File.AppendAllText</c> recreates it — so it looks
    /// fine and quietly loses everything logged so far.
    /// </summary>
    private bool IsProtected(string file)
    {
        string full = Path.GetFullPath(file);
        return full.Equals(_paths.ActiveLogFile, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Prune whichever folders the three toggles allow, using the one shared
    /// retention age.
    ///
    /// The three toggles are separate folders on purpose: a person can keep
    /// old Roblox logs for debugging while letting Zox's own cache go, which
    /// is exactly the choice three independent switches are asking for.
    ///
    /// ALL THREE ARE NOW WIRED. "Logs" was previously saved to settings.json
    /// and read back into the switch, but nothing ever used it — Roblox's log
    /// folder was the one real disk leak here and the cleaner walked straight
    /// past it.
    /// </summary>
    public CleanReport PruneZoxData(ZoxSettings settings)
    {
        var age = CleanerRetention.ToAge(settings.CleanerMaxAge);

        if (age is null)
            return CleanReport.Empty;

        // Today's log is inside LogsDir and is newer than any sane cutoff, so
        // this is belt and braces — which is the correct category for
        // "delete the thing every error report depends on".
        //
        // The OFFSET TABLE and the official-flag list are the other two, and
        // they matter more than the log does. They live in cache/ and they are
        // not throwaway derivatives: OffsetManager's whole contract is that a
        // failed fetch never clears a good table, and injecting needs a table
        // to resolve anything at all. Pruning them on the age timer would
        // recreate "every flag reports NO OFFSET" out of a cleaner that was
        // only trying to free a few megabytes.
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.GetFullPath(_paths.ActiveLogFile),
            Path.GetFullPath(_paths.OffsetCacheFile),
            Path.GetFullPath(_paths.OfficialFlagsFile),
        };

        var combined = CleanReport.Empty;

        if (settings.CleanerCache)
            combined = combined.Merge(PruneOldFiles(_paths.CacheDir, age, keep));

        if (settings.CleanerLogs)
            combined = combined.Merge(PruneOldFiles(_paths.RobloxLogsDir, age, keep));

        if (settings.CleanerZoxLogs)
            combined = combined.Merge(PruneOldFiles(_paths.LogsDir, age, keep));

        return combined;
    }

    /// <summary>
    /// Wipe a Roblox installation's cache folder, if one can be located.
    ///
    /// The folder is looked for beside the executable, walking up out of the
    /// version GUID: Roblox ships <c>...\Versions\&lt;guid&gt;\RobloxPlayerBeta.exe</c>
    /// with the cache as a sibling of the version folders. Guessing at that
    /// shape is why this walks the real path and returns "not found" rather
    /// than deleting something it inferred.
    /// </summary>
    public CleanReport CleanRobloxCache(string? robloxExePath)
    {
        string? cache = FindRobloxCache(robloxExePath);
        return cache is null
            ? CleanReport.Empty
            : CleanDirectory(cache);
    }

    /// <summary>
    /// Locate a Roblox cache folder by walking up from the executable. Returns
    /// null rather than a guess: a wrong answer here means deleting a directory
    /// that has nothing to do with a cache.
    /// </summary>
    public static string? FindRobloxCache(string? robloxExePath)
    {
        if (string.IsNullOrWhiteSpace(robloxExePath))
            return null;

        var dir = new DirectoryInfo(Path.GetDirectoryName(robloxExePath) ?? "");
        for (int depth = 0; depth < 4 && dir is not null; depth++, dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "Cache");
            if (Directory.Exists(candidate))
                return candidate;

            // The launcher-family layouts keep it under Library.
            string library = Path.Combine(dir.FullName, "Library", "Cache");
            if (Directory.Exists(library))
                return library;
        }

        return null;
    }

    /// <summary>
    /// Enumerate files recursively without letting one unreadable subfolder
    /// abort the walk. Directory enumeration throws on access-denied, and a
    /// cleaner that dies halfway is worse than one that skips a branch.
    /// </summary>
    private static IEnumerable<string> SafeEnumerateFiles(string root)
    {
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            string current = stack.Pop();
            string[] files;
            string[] dirs;

            try
            {
                files = Directory.GetFiles(current);
                dirs = Directory.GetDirectories(current);
            }
            catch (Exception)
            {
                continue;
            }

            foreach (string f in files)
                yield return f;

            foreach (string d in dirs)
                stack.Push(d);
        }
    }

    private static long SizeOf(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception)
        {
            return 0;
        }
    }
}
