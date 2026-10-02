namespace Zox.Core.Offsets;

/// <summary>Outcome of a multi-source fetch attempt.</summary>
public sealed record OffsetFetchResult(
    bool Success,
    IReadOnlyDictionary<string, ulong> Offsets,
    IReadOnlyList<string> OkSources,
    IReadOnlyList<string> Errors)
{
    public int SourceCount => OkSources.Count;

    /// <summary>Short human-readable summary for the UI / log line.</summary>
    public string Summary => OkSources.Count > 0
        ? $"{OkSources.Count} source(s) merged"
        : (Errors.Count > 0 ? string.Join("; ", Errors.Take(3)) : "all sources failed");
}

/// <summary>
/// Fetches offset tables from the public sources — port of
/// OffsetManager.fetch's network half.
///
/// Every source is tried (twice, with a short pause) and the results are
/// UNIONED rather than first-wins: a source being down or stale just means we
/// have fewer flags, not a failed fetch. On total failure the caller keeps its
/// last-good cache, so the app stays usable offline.
///
/// HttpClient is injected so tests can drive merge/retry without a network.
/// </summary>
public sealed class OffsetSource
{
    /// <summary>The three tables v3.1 merges. Order matters: later sources win
    /// on a key collision, so the most reliable table goes last.</summary>
    public static readonly string[] DefaultUrls =
    [
        "https://imtheo.lol/Offsets/FFlags.hpp",
        "https://raw.githubusercontent.com/AxoIsAxo/roblox-fflags/main/FFlags.hpp",
        "https://raw.githubusercontent.com/luau/UniversalOffsetDumper/main/FFlags.hpp",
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
    /// Fetch and merge all sources. Never throws for network reasons — failures
    /// come back in <see cref="OffsetFetchResult.Errors"/>.
    /// </summary>
    public async Task<OffsetFetchResult> FetchAsync(
        IReadOnlyList<string>? urls = null,
        CancellationToken ct = default)
    {
        urls ??= DefaultUrls;
        var merged = new Dictionary<string, ulong>(StringComparer.Ordinal);
        var okSources = new List<string>();
        var errors = new List<string>();

        foreach (string url in urls)
        {
            ct.ThrowIfCancellationRequested();
            string host = HostOf(url);

            string? text = null;
            for (int attempt = 0; attempt < Math.Max(1, AttemptsPerSource); attempt++)
            {
                try
                {
                    using var cts = CancellationTokenSource
                        .CreateLinkedTokenSource(ct);
                    cts.CancelAfter(RequestTimeout);

                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                    req.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");

                    using var resp = await _http
                        .SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token)
                        .ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                        throw new HttpRequestException(
                            $"HTTP {(int)resp.StatusCode}");

                    text = await resp.Content.ReadAsStringAsync(cts.Token)
                        .ConfigureAwait(false);
                    break;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;                          // caller cancelled — not a failure
                }
                catch (Exception ex)
                {
                    errors.Add($"{host}: {ex.Message}");
                    text = null;
                    if (attempt == 0 && AttemptsPerSource > 1)
                        await _delay(RetryDelay, ct).ConfigureAwait(false);
                }
            }

            if (string.IsNullOrEmpty(text))
                continue;

            var parsed = OffsetParser.ParseHpp(text);
            if (parsed.Count == 0)
                continue;                          // source alive but useless

            foreach (var (k, v) in parsed)
                merged[k] = v;                     // union; later source wins
            okSources.Add(host);
        }

        return new OffsetFetchResult(merged.Count > 0, merged, okSources, errors);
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