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

    public OffsetResolver Resolver { get; } = new();
    public OffsetMetadata Metadata { get; private set; } = OffsetMetadata.Empty;

    public int Count => Resolver.Count;

    /// <summary>True when offsets came from disk rather than this session's fetch.</summary>
    public bool LoadedFromCache { get; private set; }

    public OffsetManager(string? cachePath = null,
                         HttpClient? http = null,
                         EventSink? log = null,
                         Func<TimeSpan, CancellationToken, Task>? delay = null)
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
        LoadCache();
    }

    private void LoadCache()
    {
        var (offsets, meta) = _cache.Load();
        if (offsets.Count == 0)
            return;
        Resolver.Replace(offsets);
        Metadata = meta;
        LoadedFromCache = true;
    }

    // ------------------------------------------------------------ fetch

    /// <summary>
    /// Fetch offsets from every source and merge them, unless we already have a
    /// table and the caller didn't force a refresh.
    ///
    /// Returns (ok, message) for the UI status line.
    /// </summary>
    public async Task<(bool Ok, string Message)> FetchAsync(
        bool force = false,
        IReadOnlyList<string>? urls = null,
        CancellationToken ct = default)
    {
        if (Count > 0 && !force)
        {
            string msg = $"cached · {Metadata.UpdatedDate}";
            return (true, msg);
        }

        OffsetFetchResult result;
        try
        {
            result = await _source.FetchAsync(urls, ct).ConfigureAwait(false);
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
            SaveCache();
            LoadedFromCache = false;
            // Count is table ENTRIES (each flag is stored under both its full
            // name and its stripped alias), so ~2x the real flag count.
            string msg = $"{result.SourceCount} source(s) merged · {Count} entries";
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

    /// <summary>Persist the current table to the last-good cache.</summary>
    public bool SaveCache() =>
        _cache.Save(Resolver.Snapshot(), Metadata);

    // ------------------------------------------------------------ import

    /// <summary>Import offsets from a file, replacing the current table.</summary>
    public bool ImportFile(string path, out int imported)
    {
        var map = OffsetParser.ParseFile(path);
        imported = map.Count;
        if (map.Count == 0)
            return false;
        ApplyImported(map, Path.GetFileName(path));
        return true;
    }

    /// <summary>Import offsets from pasted text (auto-detects HPP vs JSON).</summary>
    public bool ImportText(string text, out int imported)
    {
        var map = OffsetParser.ParseText(text);
        imported = map.Count;
        if (map.Count == 0)
            return false;
        ApplyImported(map, "clipboard");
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
        ApplyImported(merged, source);
        return true;
    }

    private void ApplyImported(IReadOnlyDictionary<string, ulong> map, string source)
    {
        Resolver.Replace(map);
        Metadata = OffsetMetadata.Fresh(source, Count);
        SaveCache();
        LoadedFromCache = false;
        _log?.Info($"offsets: imported {Count} from {source}");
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
    }
}