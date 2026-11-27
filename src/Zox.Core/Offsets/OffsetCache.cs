using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Zox.Core.Offsets;

/// <summary>
/// Where a cached offset table came from. <see cref="Updated"/> is a preformatted
/// local-time string, not a DateTime, so the on-disk schema stays identical to
/// the cache Vanta writes — we import that file verbatim in Phase 8.
/// </summary>
public sealed record OffsetMetadata(string Source, string Updated, int Count)
{
    public static readonly OffsetMetadata Empty = new("", "", 0);

    /// <summary>Date part only ("2026-10-02") for compact UI labels.</summary>
    public string UpdatedDate =>
        Updated.Length >= 10 ? Updated[..10] : Updated;

    public static OffsetMetadata Fresh(string source, int count) =>
        new(source, DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:ss",
            CultureInfo.InvariantCulture), count);
}

/// <summary>
/// Last-good offset cache (cache/offset_cache.json) — port of
/// OffsetManager._load_cache / save_cache.
///
/// Two deliberate hardenings over v3.1:
///   • per-entry resilience: one bad offset drops that entry, not the whole file
///   • atomic write (tmp + move), matching SettingsStore, so a crash mid-save
///     can't leave a truncated cache that would wipe every offset we had.
/// </summary>
public sealed class OffsetCache
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private readonly string _path;
    private readonly object _ioLock = new();

    /// <summary>
    /// The Roblox build the current table was dumped for ("version-…"), or
    /// empty when unknown. Persisted under <c>metadata.client_version</c> — a
    /// NEW key, so files written by older builds (and Vanta's own cache) load
    /// unchanged and simply have no version claim.
    /// </summary>
    public string TableClientVersion { get; set; } = "";

    public OffsetCache(string path)
    {
        _path = path;
    }

    public OffsetCache() : this(Storage.AppPaths.Instance.OffsetCacheFile)
    {
    }

    /// <summary>True when a cache file exists on disk.</summary>
    public bool Exists => File.Exists(_path);

    /// <summary>
    /// Load the cache. Missing or corrupt file yields empty results — a bad
    /// cache must never stop the app, it just means we re-fetch.
    /// </summary>
    public (Dictionary<string, ulong> Offsets, OffsetMetadata Metadata) Load()
    {
        var offsets = new Dictionary<string, ulong>(StringComparer.Ordinal);
        try
        {
            string json;
            lock (_ioLock)
            {
                if (!File.Exists(_path))
                    return (offsets, OffsetMetadata.Empty);
                json = File.ReadAllText(_path);
            }

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return (offsets, OffsetMetadata.Empty);

            var meta = OffsetMetadata.Empty;
            if (root.TryGetProperty("metadata", out var metaEl)
                && metaEl.ValueKind == JsonValueKind.Object)
            {
                meta = new OffsetMetadata(
                    Str(metaEl, "source"),
                    Str(metaEl, "updated"),
                    (int)Num(metaEl, "count"));
            }

            TableClientVersion = metaEl.ValueKind == JsonValueKind.Object
                ? (OffsetSource.NormalizeVersion(Str(metaEl, "client_version")) ?? "")
                : "";

            if (root.TryGetProperty("offsets", out var offEl)
                && offEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in offEl.EnumerateObject())
                {
                    // accept both "0x1A2B" (what we write) and 1234 (what a
                    // hand-edited cache might contain)
                    if (OffsetParser.TryParseOffsetValue(prop.Value, out ulong v))
                        offsets[prop.Name] = v;
                }
            }
            return (offsets, meta);
        }
        catch (Exception)
        {
            return (new Dictionary<string, ulong>(StringComparer.Ordinal),
                    OffsetMetadata.Empty);
        }
    }

    /// <summary>Atomically write the cache as hex strings. False on any failure.</summary>
    public bool Save(IReadOnlyDictionary<string, ulong> offsets, OffsetMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(offsets);
        try
        {
            string dir = Path.GetDirectoryName(_path) ?? ".";
            Directory.CreateDirectory(dir);

            var payload = new CacheFile
            {
                Metadata = new MetadataDto
                {
                    Source = metadata.Source,
                    Updated = metadata.Updated,
                    Count = metadata.Count,
                    ClientVersion = OffsetSource.NormalizeVersion(TableClientVersion) ?? "",
                },
                Offsets = new Dictionary<string, string>(StringComparer.Ordinal),
            };
            foreach (var (k, v) in offsets)
                payload.Offsets[k] = "0x" + v.ToString("x", CultureInfo.InvariantCulture);

            string json = JsonSerializer.Serialize(payload, JsonOpts);
            lock (_ioLock)
            {
                string tmp = _path + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, _path, overwrite: true);
            }
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // ----------------------------------------------------------- DTO / helpers

    // JsonPropertyName is NOT optional here: the on-disk schema must stay
    // lowercase ("metadata"/"offsets") to stay interchangeable with Vanta's
    // cache, which we import verbatim in Phase 8. PascalCase C# defaults would
    // silently produce a file nothing else can read.
    private sealed class CacheFile
    {
        [JsonPropertyName("metadata")]
        public MetadataDto Metadata { get; set; } = new();

        [JsonPropertyName("offsets")]
        public Dictionary<string, string> Offsets { get; set; } = new();
    }

    private sealed class MetadataDto
    {
        [JsonPropertyName("source")]
        public string Source { get; set; } = "";

        [JsonPropertyName("updated")]
        public string Updated { get; set; } = "";

        [JsonPropertyName("count")]
        public int Count { get; set; }

        [JsonPropertyName("client_version")]
        public string ClientVersion { get; set; } = "";
    }

    private static string Str(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? ""
            : "";

    private static double Num(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            && v.TryGetDouble(out double d)
            ? d
            : 0;
}