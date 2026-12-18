using System.Text.RegularExpressions;
using Zox.Core.Flags;

namespace Zox.Core.Offsets;

/// <summary>Outcome of a multi-source fetch attempt.</summary>
public sealed record OffsetFetchResult(
    bool Success,
    IReadOnlyDictionary<string, ulong> Offsets,
    IReadOnlyList<string> OkSources,
    IReadOnlyList<string> Errors)
{
    public int SourceCount => OkSources.Count;

    /// <summary>Keys where two sources disagreed and the newer dump won.</summary>
    public int Conflicts { get; init; }

    /// <summary>The client build the winning table was dumped for, when known.</summary>
    public string? RobloxVersion { get; init; }

    /// <summary>How the table was chosen when several sources answered — the
    /// honest one-line reason the UI shows under the result.</summary>
    public string Selection { get; init; } = "";

    /// <summary>Short human-readable summary for the UI / log line.</summary>
    public string Summary => OkSources.Count > 0
        ? $"{OkSources.Count} source(s) answered"
        : (Errors.Count > 0 ? string.Join("; ", Errors.Take(3)) : "all sources failed");
}

/// <summary>
/// Fetches offset tables from the public sources — port of
/// OffsetManager.fetch's network half.
///
/// THE RULE THAT DECIDES EVERYTHING: the offset table only helps if it was
/// dumped for the Roblox build actually running. Community dumps disagree on
/// ~600 keys per build — an address dumped for yesterday's client is a wrong
/// address today, and writing to a wrong address is UNSAFE at best and a crash
/// at worst. So a single-source fetch of the RIGHT table beats any merge of
/// the WRONG ones.
///
/// Each source is parsed for the Roblox version it claims to be dumped for
/// (imtheo: "Roblox Version"; NtRead's HPP header; caches stamp it under
/// "metadata.client_version"). Tables matching the requested version win; the
/// freshest dump among them applies LAST. Only when NO table names the
/// running build do the others apply, ordered oldest-first so the freshest
/// undated table still wins. When a matching table exists, foreign tables are
/// only consulted for keys the right build does not define — their values can
/// never overwrite the client's own.
///
/// HttpClient is injected so tests can drive merge/retry without a network.
/// </summary>
public sealed class OffsetSource
{
    /// <summary>
    /// The public tables, fetched on every refresh. JSON first: a JSON body
    /// carries its own "Dumped At" stamp, while the HPP copy of the same dump
    /// has to fall back to the HTTP Last-Modified header.
    ///
    /// Merge strategy: latest timestamp wins per individual key, providing
    /// maximum coverage from all available sources.
    /// </summary>
    public static readonly string[] DefaultUrls =
    [
        // getvexor: the LIVE build, unversioned on purpose so a Roblox update
        // never changes the address. JSON first because it carries its own
        // "Dumped At" stamp; the HPP twin is the fallback.
        "https://getvexor.fyi/fflags.json",
        "https://getvexor.fyi/fflags.hpp",
        // Our own published table: validated against this app's required keys and
        // stamped with the build in "metadata.client_version" (github.com/Tcpzox/zox-offsets).
        "https://raw.githubusercontent.com/Tcpzox/zox-offsets/main/FFlags.json",
    ];

    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";

    private readonly HttpClient _http;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public OffsetSource(HttpClient http,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _delay = delay ?? Task.Delay;
    }

    /// <summary>Tries per source before giving up on it.</summary>
    public int AttemptsPerSource { get; init; } = 2;

    /// <summary>Per-request timeout (v3.1 used urlopen(timeout=10)).</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Pause between attempts on the same source (v3.1: 0.6 s).</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMilliseconds(600);

    /// <summary>
    /// How many sources are in flight at once.
    ///
    /// "All sources (merged)" is ten URLs. Fetched one after another with two
    /// 10 s attempts each, one unreachable host could keep the UI on "Updating
    /// offsets…" for well over three minutes — which is exactly the "it gets
    /// stuck when All is chosen" report. Fetched together, a refresh costs the
    /// slowest single source instead of the sum of all of them.
    /// </summary>
    public int MaxConcurrent { get; init; } = 6;

    /// <summary>
    /// Fetch and merge all sources. Never throws for network reasons — failures
    /// come back in <see cref="OffsetFetchResult.Errors"/>.
    ///
    /// <paramref name="clientVersion"/> is the Roblox build to match (e.g.
    /// "version-02c37bc51a384b8f"); null or empty means "no version known",
    /// which falls back to plain freshness ordering.
    /// </summary>
    public async Task<OffsetFetchResult> FetchAsync(
        IReadOnlyList<string>? urls = null,
        string? clientVersion = null,
        CancellationToken ct = default)
    {
        urls ??= DefaultUrls;

        // Sources are independent, so they run side by side. List order is not
        // lost: every table keeps the index of its URL, and the merge still
        // breaks ties by that index, so the result is identical to a serial
        // fetch — only arrived at sooner.
        using var throttle = new SemaphoreSlim(Math.Max(1, MaxConcurrent));
        var outcomes = await Task.WhenAll(urls.Select((url, index) =>
                FetchOneAsync(url, index, throttle, ct)))
            .ConfigureAwait(false);

        var tables = new List<SourceTable>(outcomes.Length);
        var errors = new List<string>();
        foreach (var outcome in outcomes)
        {
            if (outcome.Table is not null)
                tables.Add(outcome.Table);
            errors.AddRange(outcome.Errors);
        }

        return Merge(tables, clientVersion, errors);
    }

    /// <summary>One source, with its retries. Never throws for network reasons.
    /// The throttle slot is released before the retry pause, so a waiting
    /// source gets the slot instead of idling behind a backoff.</summary>
    private async Task<(SourceTable? Table, List<string> Errors)> FetchOneAsync(
        string url, int order, SemaphoreSlim throttle, CancellationToken ct)
    {
        string host = HostOf(url);
        var errors = new List<string>();
        string? text = null;
        DateTimeOffset lastModified = DateTimeOffset.MinValue;

        for (int attempt = 0; attempt < Math.Max(1, AttemptsPerSource); attempt++)
        {
            ct.ThrowIfCancellationRequested();

            bool fetched = false;
            await throttle.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(RequestTimeout);

                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                req.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");

                using var resp = await _http
                    .SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token)
                    .ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    throw new HttpRequestException($"HTTP {(int)resp.StatusCode}");

                if (resp.Content is { } content)
                {
                    if (content.Headers.LastModified is { } lm)
                        lastModified = lm;

                    text = await content.ReadAsStringAsync(cts.Token)
                        .ConfigureAwait(false);
                }
                fetched = true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;                              // caller cancelled — not a failure
            }
            catch (Exception ex)
            {
                errors.Add($"{host}: {ex.Message}");
                text = null;
            }
            finally
            {
                throttle.Release();
            }

            if (fetched)
                break;
            if (attempt == 0 && AttemptsPerSource > 1)
                await _delay(RetryDelay, ct).ConfigureAwait(false);
        }

        return string.IsNullOrEmpty(text)
            ? (null, errors)
            : (SourceTable.Parse(order, host, url, text, lastModified), errors);
    }

    /// <summary>
    /// The merge strategy: "latest timestamp wins" per individual flag key.
    /// This means each flag's offset comes from whichever source updated it
    /// most recently, not which source was fetched last as a whole.
    /// </summary>
    /// <remarks>
    /// Per-key timestamp tracking: for JSON tables, "Dumped At" stamps each table's
    /// entries. For HPP, we use the HTTP Last-Modified header as a table-level stamp.
    /// Since HPP doesn't per-key-time-stamp, all keys in a HPP get the same timestamp.
    ///
    /// Client-version priority: If a key exists in a table that matches the client
    /// version, we prefer that version's value - this is a safety rule to prevent
    /// wrong offsets from being written to a live client.
    ///
    /// Conflict detection: a conflict is counted when two sources provide different
    /// values for the same key. Since we're using latest wins, a conflict means
    /// there's meaningful disagreement about the offset.
    /// </remarks>
    public static OffsetFetchResult Merge(
        IReadOnlyList<SourceTable> tables, string? clientVersion,
        IReadOnlyList<string>? errors = null)
    {
        var version = NormalizeVersion(clientVersion);

        // Track per-key: (value, timestamp, source, version, isClientMatch)
        var keyInfo = new Dictionary<string, KeyMetadata>(StringComparer.Ordinal);
        var conflicts = new HashSet<string>(StringComparer.Ordinal);

        // Track which keys belong to client-matching tables
        var clientKeyVersions = new Dictionary<string, string?>(StringComparer.Ordinal);

        // First pass: identify client-matching keys
        foreach (var t in tables)
        {
            if (version is null || !VersionsEqual(t.Version, version))
                continue;

            foreach (var k in t.Map.Keys)
            {
                clientKeyVersions[k] = t.Version;
            }
        }

        // When at least one table names the running client, a key that only a
        // foreign table defines is NOT data for this build: the flag names are
        // shared, but an address dumped from another build can point at a
        // different flag or at unrelated memory. Writing there is what made
        // Zox flip a wrong flag on join and crash the client. Drop those keys
        // instead of filling them from the wrong build.
        bool haveVersionedTable = version is not null &&
            tables.Any(t => VersionsEqual(t.Version, version));

        // Second pass: merge values with timestamp-based resolution
        foreach (var t in tables)
        {
            bool isClientMatch = version is not null && VersionsEqual(t.Version, version);

            if (haveVersionedTable && !isClientMatch)
                continue;

            foreach (var (k, v) in t.Map)
            {
                // Check if this key is defined by a client-matching table
                bool keyIsInClientTable = clientKeyVersions.ContainsKey(k);

                // If key is in a client table, only update if the current table is also client-matching
                // This prevents foreign tables from overwriting client keys
                if (keyIsInClientTable && !isClientMatch)
                    continue; // Skip - foreign table can't overwrite client key

                // Key is either not in any client table, or we're processing a client table
                if (keyInfo.TryGetValue(k, out var existing))
                {
                    // Track conflict when values differ
                    if (existing.Value != v)
                        conflicts.Add(k);

                    // Check if this source's timestamp is more recent
                    bool isNewer = t.Fresh > existing.Timestamp ||
                                   (t.Fresh == existing.Timestamp && t.Order > existing.SourceIndex);

                    if (isNewer)
                    {
                        keyInfo[k] = new KeyMetadata
                        {
                            Value = v,
                            Timestamp = t.Fresh,
                            SourceIndex = t.Order,
                            SourceHost = t.Host,
                            IsClientMatch = isClientMatch,
                            Version = t.Version,
                        };
                    }
                }
                else
                {
                    keyInfo[k] = new KeyMetadata
                    {
                        Value = v,
                        Timestamp = t.Fresh,
                        SourceIndex = t.Order,
                        SourceHost = t.Host,
                        IsClientMatch = isClientMatch,
                        Version = t.Version,
                    };
                }
            }
        }

        // Build the merged result
        var merged = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (var (key, info) in keyInfo)
        {
            merged[key] = info.Value;
        }

        // Determine the winning version for the UI
        string? winnerVersion = null;
        int clientKeyCount = keyInfo.Count(kvp => kvp.Value.IsClientMatch);

        // Winner is the client version if we have it
        if (version is not null && clientKeyCount > 0)
        {
            winnerVersion = version;
        }
        else if (merged.Count > 0)
        {
            // Find version with most keys
            var versionKeyCount = new Dictionary<string, int>();
            foreach (var info in keyInfo.Values)
            {
                if (info.Version is not null)
                {
                    versionKeyCount[info.Version] = versionKeyCount.GetValueOrDefault(info.Version, 0) + 1;
                }
            }

            if (versionKeyCount.Count > 0)
            {
                // Build a lookup of the freshest table per version
                // (multiple tables can have the same version string, e.g., mirrors)
                var tableFreshByVersion = tables
                    .Where(t => t.Version is not null)
                    .GroupBy(t => t.Version!)
                    .ToDictionary(g => g.Key, g => g.Max(t => t.Fresh));

                // Find version with most keys, breaking ties by table freshness
                var winner = versionKeyCount
                    .OrderByDescending(kvp => kvp.Value)
                    .ThenByDescending(kvp => tableFreshByVersion.TryGetValue(kvp.Key, out var fresh)
                        ? fresh
                        : DateTimeOffset.MinValue)
                    .First();
                winnerVersion = winner.Key;
            }
        }

        // Collect unique sources that contributed, sorted by freshness
        var okSources = tables
            .Where(t => t.Map.Count > 0)
            .GroupBy(t => t.Host)
            .Select(g => new { Host = g.Key, Fresh = g.Max(t => t.Fresh), FirstOrder = g.Min(t => t.Order) })
            .OrderByDescending(x => x.Fresh)
            .ThenByDescending(x => x.FirstOrder)
            .Select(x => x.Host)
            .ToList();

        // Build selection message
        bool haveClientMatch = tables.Any(t => version is not null && VersionsEqual(t.Version, version));
        bool hasClientKey = keyInfo.Any(kvp => kvp.Value.IsClientMatch);

        string selection = haveClientMatch && hasClientKey
            ? $"using the dump for your client ({winnerVersion}), {tables.Count} source(s) for other keys"
            : (!haveClientMatch && merged.Count > 0)
                ? "no dump names your client — merged from all sources"
                : "freshest dump won";

        return new OffsetFetchResult(merged.Count > 0, merged, okSources, errors ?? [])
        {
            Conflicts = conflicts.Count,
            RobloxVersion = winnerVersion,
            Selection = selection,
        };
    }

    /// <summary>Metric for a key's metadata during merge.</summary>
    private readonly record struct KeyMetadata(
        ulong Value,
        DateTimeOffset Timestamp,
        int SourceIndex,
        string SourceHost,
        bool IsClientMatch,
        string? Version
    );

    // ------------------------------------------------------------ one source

    /// <summary>One fetched table plus everything we know about its provenance.
    /// A record so tests can adjust Fresh with a `with` expression.</summary>
    public sealed record SourceTable
    {
        public required int Order { get; init; }
        public required string Host { get; init; }
        public required IReadOnlyDictionary<string, ulong> Map { get; init; }
        public DateTimeOffset Fresh { get; init; }
        public string? Version { get; init; }

        public static SourceTable Parse(int order, string host, string url,
            string text, DateTimeOffset lastModified)
        {
            var (map, stamp, version) = ParseTable(text);

            // JSON tables carry their own stamp; HPP falls back to the header.
            DateTimeOffset fresh = stamp ?? lastModified;
            return new SourceTable
            {
                Order = order,
                Host = host,
                Map = map,
                Fresh = fresh,
                Version = version,
            };
        }

        /// <summary>Parse any table shape: JSON (with nested containers) or HPP.</summary>
        public static (Dictionary<string, ulong> Map, DateTimeOffset? Stamp,
            string? Version) ParseTable(string text)
        {
            var (map, stamp) = OffsetParser.ParseJsonTable(text);
            if (map.Count == 0)
            {
                map = OffsetParser.ParseHpp(text);
                stamp = null;
            }
            if (map.Count == 0)
                return (map, null, null);

            // Version: JSON dumps write it at the root ("Roblox Version");
            // HPP dumps write it in a comment ("Roblox Version : version-…").
            string? version = OffsetParser.FindVersion(text)
                              ?? FindHppVersion(text);
            return (map, stamp, NormalizeVersion(version));
        }

        /// <summary>"Roblox Version : version-02c37bc51a384b8f" out of an HPP header.</summary>
        private static readonly Regex HppVersionRegex = new(
            @"Roblox\s*Version\s*[:=]\s*(""?(?<v>version-[0-9a-f]+|[\w.\-]+)""?)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant |
            RegexOptions.IgnoreCase);

        private static string? FindHppVersion(string text)
        {
            var m = HppVersionRegex.Match(text);
            return m.Success ? m.Groups["v"].Value : null;
        }
    }

    // ------------------------------------------------------------ versions

    /// <summary>Case-normalise and trim; empty → null. Quoted HPP strings
    /// ("version-…") lose their quotes here.</summary>
    public static string? NormalizeVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return null;
        string v = version.Trim().Trim('"').Trim();
        return v.Length == 0 ? null : v;
    }

    /// <summary>Exact compare, ordinally. Version strings are build ids — a
    /// fuzzy match would defeat the whole point.</summary>
    public static bool VersionsEqual(string? a, string? b)
    {
        var na = NormalizeVersion(a);
        var nb = NormalizeVersion(b);
        return na is not null && nb is not null &&
               string.Equals(na, nb, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Host component of a URL, for log/cache labels.</summary>
    public static string HostOf(string url)
    {
        try
        {
            var uri = new Uri(url);
            return uri.Host;
        }
        catch (UriFormatException)
        {
            // fall back to the naive python-style split
            string[] parts = url.Split('/');
            return parts.Length > 2 ? parts[2] : url;
        }
    }
}
