using System.Collections.Generic;
using System.IO;
using Zox.Core.Logging;
using Zox.Core.Storage;

namespace Zox.Core.Offsets;

/// <summary>
/// The one object the UI talks to — port of the OffsetManager class in v3.1,
/// split into the four parts PHASES.md asks for (Parser / Cache / Resolver /
/// Source) and kept behind this facade so Phase 7 has a single entry point.
///
/// Offline behaviour is the important part: a failed fetch never clears a
/// good table. We keep serving the last-good cache and say so, instead of
/// turning every flag into NO OFFSET.
/// </summary>
public sealed class OffsetManager : IDisposable
{
    private readonly OffsetCache _cache;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly EventSink? _log;
    private readonly OffsetSource _source;

    /// <summary>
    /// Only one refresh may run at a time. Two at once would race on
    /// <see cref="Resolver"/>, and the second caller would sit behind the first
    /// with no way to tell why nothing happened — the same "stuck" symptom from
    /// the other direction (Update Offsets and Refresh now are two buttons).
    /// </summary>
    private readonly SemaphoreSlim _fetchGate = new(1, 1);

    public OffsetResolver Resolver { get; } = new();
    public OffsetMetadata Metadata { get; private set; } = OffsetMetadata.Empty;

    public int Count => Resolver.Count;

    /// <summary>True when offsets came from disk rather than this session's fetch.</summary>
    public bool LoadedFromCache { get; private set; }

    /// <summary>
    /// The Roblox build the loaded table was dumped for, when the winning
    /// source said so. Empty until a fetch or import provides one; the UI uses
    /// it to show whether the table actually matches the running client.
    /// </summary>
    public string TableClientVersion
    {
        get => _tableClientVersion;
        private set
        {
            _tableClientVersion = value;
            _cache.TableClientVersion = value;
        }
    }

    private string _tableClientVersion = "";

    public OffsetManager(string? cachePath = null,
                         HttpClient? http = null,
                         EventSink? log = null,
                         Func<TimeSpan, CancellationToken, Task>? delay = null,
                         IEnumerable<string>? localSourcePaths = null)
    {
        _cache = new OffsetCache(cachePath ?? AppPaths.Instance.OffsetCacheFile);
        _log = log;
        if (http is not null)
        {
            _http = http;
            _ownsHttp = false;
        }
        else
        {
            _http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            _ownsHttp = true;
        }
        _source = new OffsetSource(_http, delay);
        _localSources = localSourcePaths?.ToArray() ?? Array.Empty<string>();
        LoadCache();
        LoadLocalSources();
    }

    private readonly string[] _localSources;

    private void LoadCache()
    {
        var (offsets, meta) = _cache.Load();
        if (offsets.Count == 0)
        {
            _tableClientVersion = "";
            return;
        }

        Resolver.Replace(offsets);
        Metadata = meta;
        LoadedFromCache = true;

        // The cache object read its own version stamp during Load(); pick it
        // up so a restart knows what the table is for.
        _tableClientVersion = _cache.TableClientVersion;
    }

    /// <summary>
    /// Load offsets from local source files (bundled JSON) without network.
    /// Merges into existing resolver, allowing offline use. Returns true if
    /// any offsets were loaded successfully.
    /// </summary>
    public bool LoadLocalSources()
    {
        int totalLoaded = 0;

        foreach (string path in _localSources)
        {
            if (!File.Exists(path))
                continue;

            string json;
            try
            {
                json = File.ReadAllText(path);
            }
            catch
            {
                continue;
            }

            var offsets = LocalOffsetSource.ParseLocalOffsets(json);

            if (offsets.Count > 0)
            {
                Resolver.Merge(offsets);
                totalLoaded += offsets.Count;
                _log?.Info($"local: loaded {offsets.Count} offsets from {Path.GetFileName(path)}");
            }
        }

        if (totalLoaded > 0)
        {
            Metadata = OffsetMetadata.Fresh("local-sources", Count);
            _tableClientVersion = "";
            LoadedFromCache = true;
            return true;
        }

        return false;
    }

    // ------------------------------------------------------------ fetch

    /// <summary>
    /// Fetch offsets from every source and merge them, unless we already have a
    /// table and the caller didn't force a refresh.
    ///
    /// <paramref name="clientVersion"/> is the Roblox build actually installed
    /// ("version-…"); when given, tables dumped for that build win the merge
    /// and foreign builds only fill gaps. Null keeps the old pure-freshness
    /// ordering for callers that cannot know the build.
    ///
    /// Returns (ok, message) for the UI status line.
    /// </summary>
    public async Task<(bool Ok, string Message)> FetchAsync(
        bool force = false,
        IReadOnlyList<string>? urls = null,
        string? clientVersion = null,
        CancellationToken ct = default)
    {
        if (Count > 0 && !force)
        {
            string msg = $"cached · {Metadata.UpdatedDate}";
            return (true, msg);
        }

        // Already fetching: answer instead of queueing behind it.
        if (!await _fetchGate.WaitAsync(0, ct).ConfigureAwait(false))
        {
            _log?.Info("offsets: refresh already running, ignoring the second request");
            return (Count > 0, "a refresh is already running · keeping the current table");
        }

        try
        {
            return await FetchGuardedAsync(urls, clientVersion, ct).ConfigureAwait(false);
        }
        finally
        {
            _fetchGate.Release();
        }
    }

    /// <summary>The body of <see cref="FetchAsync"/> once the single-flight gate
    /// is held, so the guard cannot be forgotten on an early return.</summary>
    private async Task<(bool Ok, string Message)> FetchGuardedAsync(
        IReadOnlyList<string>? urls, string? clientVersion, CancellationToken ct)
    {
        OffsetFetchResult result;
        try
        {
            result = await _source.FetchAsync(urls, clientVersion, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }

        if (result.Offsets.Count > 0)
        {
            Resolver.Replace(result.Offsets);
            Metadata = OffsetMetadata.Fresh(
                string.Join(" + ", result.OkSources), Count);
            TableClientVersion = result.RobloxVersion ?? "";
            SaveCache();
            LoadedFromCache = false;
            // Count is table ENTRIES (each flag is stored under both its full
            // name and its stripped alias), so ~2x the real flag count.
            string msg = $"{result.Summary} · {Count} entries";
            if (result.Selection.Length > 0)
                msg += $" · {result.Selection}";
            if (result.Conflicts > 0)
                msg += $" · {result.Conflicts} key(s) differed";
            _log?.Info($"offsets: {msg}");
            return (true, msg);
        }

        if (Count > 0)
        {
            _log?.Warn("offsets: all sources failed, keeping last-good cache");
            return (true, "last-good cache");
        }

        _log?.Error($"offsets: {result.Summary}");
        return (false, result.Summary);
    }

    /// <summary>
    /// True when the table is for a different build than the installed client —
    /// i.e. a Roblox update has moved every RVA the table names.
    ///
    /// A table WITHOUT a version claim is not stale by this rule. That is what a
    /// manual import writes when its dump names no build (see
    /// <see cref="ApplyImported"/>: the claim follows the data), and quietly
    /// replacing a table a person imported is worse than letting them press
    /// Update Offsets. An empty table is always stale — there is nothing to lose.
    /// </summary>
    public static bool NeedsRefreshFor(string? tableClientVersion,
        string? runningClientVersion, int count)
    {
        if (count == 0)
            return true;

        string running = OffsetSource.NormalizeVersion(runningClientVersion) ?? "";
        string table = OffsetSource.NormalizeVersion(tableClientVersion) ?? "";

        if (running.Length == 0 || table.Length == 0)
            return false;

        return !string.Equals(table, running, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Persist the current table to the last-good cache. The version
    /// stamp rides along because the setter above keeps the cache's copy in
    /// step — Save reads it off the cache, not off this manager.</summary>
    public bool SaveCache() =>
        _cache.Save(Resolver.Snapshot(), Metadata);

    // ------------------------------------------------------------ import

    /// <summary>Import offsets from a file, replacing the current table.</summary>
    public bool ImportFile(string path, out int imported)
    {
        string? text = ReadIfPossible(path);
        if (text is null)
        {
            imported = 0;
            return false;
        }
        return ImportText(text, out imported, Path.GetFileName(path));
    }

    /// <summary>Import offsets from pasted text (auto-detects HPP vs JSON).</summary>
    public bool ImportText(string text, out int imported) =>
        ImportText(text, out imported, "clipboard");

    /// <summary>Import with an explicit source label for the metadata and log.</summary>
    public bool ImportText(string text, out int imported, string source)
    {
        var map = OffsetParser.ParseText(text);
        imported = map.Count;
        if (map.Count == 0)
            return false;

        // An import REPLACES the table, so its version claim — if any — goes
        // with it. A pasted dump naming another client is still importable
        // (deliberately), but the version label must follow the data.
        ApplyImported(map, source,
            OffsetSource.NormalizeVersion(OffsetParser.FindVersion(text)) ?? "");
        return true;
    }

    /// <summary>Merge imported offsets into the table without dropping the rest.</summary>
    public bool MergeFile(string path, out int imported) =>
        MergeMap(OffsetParser.ParseFile(path), Path.GetFileName(path), out imported);

    public bool MergeText(string text, out int imported) =>
        MergeMap(OffsetParser.ParseText(text), "clipboard", out imported);

    private bool MergeMap(Dictionary<string, ulong> map, string source,
                          out int imported)
    {
        imported = map.Count;
        if (map.Count == 0)
            return false;

        var merged = Resolver.Snapshot();
        foreach (var (k, v) in map)
            merged[k] = v;                       // imported wins on collision
        ApplyImported(merged, source, "");       // merged tables keep no version claim
        return true;
    }

    private void ApplyImported(IReadOnlyDictionary<string, ulong> map,
        string source, string clientVersion)
    {
        Resolver.Replace(map);
        Metadata = OffsetMetadata.Fresh(source, Count);
        TableClientVersion = clientVersion;
        SaveCache();
        LoadedFromCache = false;
        _log?.Info($"offsets: imported {Count} from {source}" +
                   (clientVersion.Length > 0 ? $" (for {clientVersion})" : ""));
    }

    /// <summary>
    /// Replace the table with one dumped from the running client for
    /// <paramref name="clientVersion"/>, save it as the last-good cache, and
    /// stamp the build so it counts as fresh for that client.
    /// </summary>
    public bool ApplyLocalDump(IReadOnlyDictionary<string, ulong> offsets,
        string clientVersion)
    {
        if (offsets.Count < 100)
            return false;

        Resolver.Replace(offsets);
        Metadata = OffsetMetadata.Fresh("local flag dump", Count);
        TableClientVersion = OffsetSource.NormalizeVersion(clientVersion) ?? "";
        SaveCache();
        LoadedFromCache = false;
        _log?.Info($"offsets: applied local flag dump · {Count} entries" +
                   (TableClientVersion.Length > 0 ? $" for {TableClientVersion}" : ""));
        return true;
    }

    private static string? ReadIfPossible(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ------------------------------------------------------------ resolve

    /// <summary>Exact lookup only. Prefer <see cref="ResolveFuzzy"/> in the UI.</summary>
    public ulong? Resolve(string flagName) => Resolver.Resolve(flagName);

    /// <summary>Full rescue ladder. Returns null when the flag can't be placed.</summary>
    public ulong? ResolveFuzzy(string flagName) => Resolver.ResolveFuzzy(flagName);

    /// <summary>True when the flag has a usable offset under fuzzy resolution.</summary>
    public bool HasOffset(string flagName) => ResolveFuzzy(flagName) is not null;

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
        // _fetchGate is deliberately not disposed: a fetch could still be
        // unwinding on another thread, and a SemaphoreSlim with no wait handle
        // holds nothing that needs releasing.
    }
}