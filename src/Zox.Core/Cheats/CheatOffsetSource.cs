using System.Net.Http;
using System.Text.Json;
using Zox.Core.Logging;
using Zox.Core.Storage;

namespace Zox.Core.Cheats;

/// <summary>
/// The per-version struct-offset dump, cached on disk.
///
/// WHY THE VERSION IS IN THE FILE: these offsets shift every Roblox build. A
/// table loaded from yesterday's cache against today's client is not "a bit
/// stale" — it is a set of addresses that now belong to something else, and
/// the first write to one is a crash. So the cache records the build it was
/// dumped for, and a different running build refuses to use it.
/// </summary>
public sealed class CheatOffsetStore
{
    private readonly string _path;
    private readonly EventSink? _log;

    public CheatOffsetStore(string? path = null, EventSink? log = null)
    {
        _path = path ?? AppPaths.Instance.CheatOffsetCacheFile;
        _log = log;
    }

    public string Path => _path;

    /// <summary>Load the cached table. A missing/corrupt file is not an error —
    /// it just means "no cache", and the caller falls back to the defaults.</summary>
    public (CheatOffsetTable? Table, string Version) Load()
    {
        try
        {
            if (!File.Exists(_path))
                return (null, "");

            using var doc = JsonDocument.Parse(File.ReadAllText(_path));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return (null, "");

            string version = root.TryGetProperty("version", out var v) &&
                             v.ValueKind == JsonValueKind.String
                ? v.GetString() ?? ""
                : "";

            if (!root.TryGetProperty("offsets", out var offsets) ||
                offsets.ValueKind != JsonValueKind.Object)
                return (null, version);

            var map = new Dictionary<string, ulong>(StringComparer.Ordinal);
            foreach (var prop in offsets.EnumerateObject())
            {
                // Zero is a legitimate field offset (`Instance.Name`), so it is
                // kept; the critical keys are checked by CheatOffsetTable.IsUsable.
                if (prop.Value.ValueKind == JsonValueKind.Number &&
                    prop.Value.TryGetUInt64(out ulong value))
                    map[prop.Name] = value;
            }

            if (map.Count < CheatOffsetTable.MinValidEntries)
                return (null, version);

            return (new CheatOffsetTable(map), version);
        }
        catch (Exception ex)
        {
            _log?.Warn($"cheat offsets: cache unreadable — {ex.Message}");
            return (null, "");
        }
    }

    /// <summary>Write atomically (tmp + move), like every other cache here.</summary>
    public bool Save(CheatOffsetTable table, string version)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path)!);
            string tmp = _path + ".tmp";

            var payload = new
            {
                version,
                saved = DateTimeOffset.Now,
                offsets = table.Snapshot(),
            };

            File.WriteAllText(tmp, JsonSerializer.Serialize(payload,
                new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, _path, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            _log?.Warn($"cheat offsets: could not save cache — {ex.Message}");
            return false;
        }
    }

    public void Clear()
    {
        try
        {
            if (File.Exists(_path))
                File.Delete(_path);
        }
        catch (Exception ex)
        {
            _log?.Warn($"cheat offsets: could not clear cache — {ex.Message}");
        }
    }
}

/// <summary>
/// Fetches the struct offsets for one Roblox build from the two community
/// sources that publish them, in order, and keeps the first table that parses
/// to a complete-looking layout.
///
/// The URLs are build-specific on purpose. There is no "latest" cheat table
/// worth trusting: the numbers only mean anything against the client they were
/// dumped from, so the build hash is part of the address.
/// </summary>
public sealed class CheatOffsetFetcher : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public CheatOffsetFetcher(HttpClient? http = null)
    {
        if (http is not null)
        {
            _http = http;
            _ownsHttp = false;
        }
        else
        {
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            _ownsHttp = true;
        }
    }

    /// <summary>Reports a human-readable description of what is happening.
    /// Background: the wrapper is written to the log, never shown as a dialog.</summary>
    public EventSink? Log { get; init; }

    /// <summary>
    /// Optional live check: when set, a parsed table must pass it before it is
    /// accepted, and the next URL is tried when it does not. The app supplies a
    /// probe against the running client so a complete-looking but wrong table
    /// (dead VisualEngine pointer) cannot be applied.
    /// </summary>
    public Func<CheatOffsetTable, bool>? Validate { get; init; }

    /// <summary>
    /// The dump URLs for a build, in the order they are tried.
    ///
    /// THE FIRST URL IS NOT VERSIONED, and that is the point: getvexor serves the
    /// layout for whatever build Roblox currently ships, so a new build is a
    /// working table without a new address. The versioned URLs follow as mirrors
    /// for an older client and for our own published table.
    /// </summary>
    public static string[] UrlsFor(string? clientVersion)
    {
        string version = (clientVersion ?? "").Trim();
        if (version.Length == 0)
            return [];

        var urls = new List<string>();

        // The LIVE route first: getvexor serves the layout for whatever build
        // Roblox currently ships, so a Roblox update must not change it.
        urls.Add("https://getvexor.fyi/offsets.json");
        urls.Add($"https://getvexor.fyi/{version}/offsets.json");
        // The community table for this exact build: uploaded from a user's own
        // dump, so it can be the only 88aa table right after an update — but
        // placed after the authoritative live route and checked by the caller
        // against the running client, because a bad upload must not poison
        // every user's ESP.
        if (CommunityOffsets.IsValidVersion(version))
            urls.Add(CommunityOffsets.TableUrl(version));
        // Our own table: published only for the exact build, only after the
        // app's own required keys validated, with the build id in the file.
        urls.Add($"https://raw.githubusercontent.com/Tcpzox/zox-offsets/main/struct/{version}.json");

        return [.. urls];
    }

    /// <summary>
    /// Try every source, in order. The first table that parses and passes the
    /// live check is the BASE; every later source that also passes is merged
    /// UNDER it — only the keys the base does not name are added (see
    /// <see cref="CheatOffsetTable.MergeMissing"/>).
    ///
    /// WHY MERGE INSTEAD OF STOP AT THE FIRST TABLE. The live getvexor table
    /// has ~500 entries and names only the fields its author needed; it has no
    /// <c>Primitive.CanCollide</c> (only a <c>Primitive.Flags</c> that lands in
    /// the object header) and no <c>Primitive.Anchored</c>. The per-build
    /// zox-offsets dump has ~8000 entries and names all of them. Stopping at
    /// the first table that passed left those keys missing, so the flag-based
    /// features (noclip, hitbox collision bit) read them as unavailable even
    /// though the dump for this exact build was one URL away.
    ///
    /// A later source is still checked by <see cref="Validate"/> before it is
    /// merged: a stale or broken table must not fill a hole with a wrong
    /// number, and a key the base names is never overridden (the base is the
    /// table the live client just accepted).
    /// </summary>
    public async Task<(CheatOffsetTable? Table, string Source, IReadOnlyList<string> Errors)>
        FetchAsync(string? clientVersion, CancellationToken ct = default)
    {
        var errors = new List<string>();
        var urls = UrlsFor(clientVersion);
        if (urls.Length == 0)
            return (null, "", ["no Roblox build known — using the shipped table"]);

        CheatOffsetTable? primary = null;
        string primarySource = "";
        int mergedKeys = 0;
        var mergeSources = new List<string>();
        var mergeErrors = new List<string>();

        foreach (string url in urls)
        {
            ct.ThrowIfCancellationRequested();
            string source = NewSource(url);

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("User-Agent",
                    "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
                request.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");

                using var response = await _http
                    .SendAsync(request, HttpCompletionOption.ResponseContentRead, ct)
                    .ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    errors.Add($"{source}: HTTP {(int)response.StatusCode}");
                    continue;
                }

                string text = await response.Content.ReadAsStringAsync(ct)
                    .ConfigureAwait(false);

                var map = CheatOffsetParser.Parse(text);
                if (map.Count < CheatOffsetTable.MinValidEntries)
                {
                    errors.Add($"{source}: {map.Count} entries, not a layout");
                    continue;
                }

                string? dumpVersion = CheatOffsetParser.FindVersion(text);
                if (dumpVersion is not null && clientVersion is not null &&
                    !string.Equals(dumpVersion, clientVersion.Trim(),
                        StringComparison.OrdinalIgnoreCase))
                {
                    // Still used: getvexor always serves the LIVE build, and a
                    // client one build behind is far closer to it than to the
                    // shipped defaults. The log names both builds.
                    Log?.Warn($"cheat offsets: dump is for {dumpVersion}, " +
                              $"client is {clientVersion} — using it anyway");
                }

                var table = new CheatOffsetTable(map);
                bool live = Validate is not { } accept || accept(table);
                if (primary is null)
                {
                    if (!live)
                    {
                        errors.Add($"{source}: failed the live check");
                        Log?.Warn($"cheat offsets: {source} table failed the live check — trying the next source");
                        continue;
                    }

                    primary = table;
                    primarySource = source;
                    continue;
                }

                // A later source is additive only, and still has to pass the
                // live check before any of its keys are trusted.
                if (!live)
                {
                    mergeErrors.Add($"{source}: failed the live check");
                    Log?.Warn($"cheat offsets: {source} failed the live check — not merged");
                    continue;
                }

                int added = primary.MergeMissing(map);
                if (added > 0)
                {
                    mergedKeys += added;
                    mergeSources.Add(source);
                    Log?.Info($"cheat offsets: merged {added} extra keys from {source}");
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                errors.Add($"{source}: {ex.Message}");
            }
        }

        if (primary is not null)
        {
            string mergedNote = mergedKeys > 0
                ? $" + {mergedKeys} keys merged from {string.Join(", ", mergeSources)}"
                : "";
            // The errors of the sources that did NOT win used to vanish with
            // the early return, which hid why a dump was not merged (HTTP 404,
            // failed live check, parse failure). They go to the log as one line.
            var missed = errors.Concat(mergeErrors).ToList();
            if (missed.Count > 0)
                Log?.Info($"cheat offsets: other sources — {string.Join("; ", missed)}");
            Log?.Ok($"cheat offsets: {primary.Count} from {primarySource}{mergedNote}");
            return (primary, primarySource, errors);
        }

        errors.AddRange(mergeErrors);
        Log?.Warn($"cheat offsets: no dump for {clientVersion} — " +
                  string.Join("; ", errors));
        return (null, "", errors);
    }

    private static string NewSource(string url)
    {
        try
        {
            return new Uri(url).Host;
        }
        catch (UriFormatException)
        {
            return url;
        }
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}
