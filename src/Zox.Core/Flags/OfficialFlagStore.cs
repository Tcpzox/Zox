using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using Zox.Core.Storage;

namespace Zox.Core.Flags;

/// <summary>
/// The community-maintained list of every flag Roblox ships with, used by the
/// flag editor so you can search real names instead of typing them from memory.
///
/// Two shapes have to be handled, because the tracker and our cache disagree:
///   live download → <c>{"FFlagFoo": true, ...}</c>            (bare object)
///   our cache     → <c>{"ts": 1790785114.4, "flags": {...}}</c>
///
/// The cached form is what makes offline browsing possible, so a failed refresh
/// must never destroy a good cache — the same last-good rule
/// <c>OffsetManager</c> follows.
/// </summary>
public sealed class OfficialFlagStore
{
    /// <summary>The tracker the Python injector used too.</summary>
    public const string TrackerUrl =
        "https://raw.githubusercontent.com/MaximumADHD/" +
        "Roblox-FFlag-Tracker/main/PCDesktopClient.json";

    /// <summary>How old a cache may be before the UI nudges a refresh.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromDays(7);

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };

    private readonly string _path;
    private readonly HttpClient _http;

    public OfficialFlagStore(string path, HttpClient? http = null)
    {
        _path = path;
        _http = http ?? new HttpClient();
    }

    public OfficialFlagStore() : this(AppPaths.Instance.OfficialFlagsFile) { }

    /// <summary>Flag name → value as text, exactly as published.</summary>
    public Dictionary<string, string> Flags { get; private set; } =
        new(StringComparer.Ordinal);

    /// <summary>When the cache was written, if it came from a cache file.</summary>
    public DateTimeOffset? Updated { get; private set; }

    public bool IsStale =>
        Updated is null || DateTimeOffset.UtcNow - Updated.Value > StaleAfter;

    /// <summary>Read the cache. False when there is none or it is unreadable.</summary>
    public bool LoadFromDisk()
    {
        try
        {
            if (!File.Exists(_path))
            {
                Flags = new Dictionary<string, string>(StringComparer.Ordinal);
                Updated = null;
                return false;
            }

            var (flags, unixSeconds) = Parse(File.ReadAllText(_path));
            if (flags.Count == 0)
            {
                Flags = new Dictionary<string, string>(StringComparer.Ordinal);
                Updated = null;
                return false;
            }

            Flags = flags;
            Updated = unixSeconds > 0
                ? DateTimeOffset.FromUnixTimeSeconds((long)unixSeconds)
                : File.GetLastWriteTimeUtc(_path);
            return true;
        }
        catch
        {
            Flags = new Dictionary<string, string>(StringComparer.Ordinal);
            Updated = null;
            return false;
        }
    }

    /// <summary>
    /// Download a fresh list and cache it. On any failure the previous cache
    /// and its timestamp are left exactly as they were.
    /// </summary>
    public async Task<(bool Ok, string Message)> RefreshAsync(
        CancellationToken cancellationToken = default)
    {
        string payload;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, TrackerUrl);
            request.Headers.UserAgent.ParseAdd("Zox");
            request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue
            {
                NoCache = true,
            };

            using var response = await _http
                .SendAsync(request, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
                return (false, $"The tracker returned {(int)response.StatusCode}.");

            payload = await response.Content.ReadAsStringAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return (false, "Cancelled.");
        }
        catch (Exception ex)
        {
            return (false, $"Could not reach the tracker: {ex.Message}");
        }

        var (flags, _) = Parse(payload);
        if (flags.Count == 0)
            return (false, "The downloaded list was empty.");

        // Write the cache BEFORE adopting the new list, so a disk failure
        // leaves the in-memory state matching what is on disk.
        var envelope = new Dictionary<string, object>
        {
            ["ts"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0,
            ["flags"] = flags,
        };

        try
        {
            string? dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(envelope, JsonOpts));
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            return (false, $"Downloaded {flags.Count:N0} flags but could not cache them: {ex.Message}");
        }

        Flags = flags;
        Updated = DateTimeOffset.UtcNow;
        return (true, $"{flags.Count:N0} flags · live · up to date");
    }

    /// <summary>
    /// Parse either shape. Nested objects and arrays are dropped — the tracker
    /// has started shipping metadata blocks alongside flags, and those are not
    /// writable values.
    /// </summary>
    public static (Dictionary<string, string> Flags, double Ts) Parse(string? json)
    {
        var flags = new Dictionary<string, string>(StringComparer.Ordinal);
        double ts = 0;

        if (string.IsNullOrWhiteSpace(json))
            return (flags, ts);

        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException) { return (flags, ts); }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return (flags, ts);

            var root = doc.RootElement;

            // Cached shape: { "ts": ..., "flags": { ... } }
            if (root.TryGetProperty("flags", out var nested)
                && nested.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("ts", out var tsElement)
                    && tsElement.ValueKind == JsonValueKind.Number
                    && tsElement.TryGetDouble(out double parsedTs))
                {
                    ts = parsedTs;
                }

                AddAll(nested, flags);
                return (flags, ts);
            }

            // Live shape: a bare name -> value object.
            AddAll(root, flags);
        }

        return (flags, ts);
    }

    private static void AddAll(JsonElement source, Dictionary<string, string> into)
    {
        foreach (var prop in source.EnumerateObject())
        {
            // Metadata blocks, not flags.
            if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                continue;

            if (string.IsNullOrWhiteSpace(prop.Name))
                continue;

            into[prop.Name] = AsText(prop.Value);
        }
    }

    private static string AsText(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString() ?? "",
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null => "",
        JsonValueKind.Number => el.GetRawText(),
        _ => el.GetRawText(),
    };

    /// <summary>Human summary for the editor's status line.</summary>
    public string Describe()
    {
        if (Flags.Count == 0)
            return "No official flag list cached yet.";

        string when = Updated is null
            ? "unknown date"
            : Updated.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

        return $"{Flags.Count:N0} flags · cache · {when}"
             + (IsStale ? " · over a week old, refresh?" : "");
    }
}