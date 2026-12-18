using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Zox.Core.Flags;

namespace Zox.Core.Offsets;

/// <summary>
/// Turns offset tables (HPP / JSON / TXT) into name -> offset maps.
/// Port of OffsetManager._parse_hpp / _parse_json / import_file from v3.1.
///
/// Every parse registers BOTH the full name and its prefix-stripped alias
/// (FFlagFoo -> Foo), which is what makes the cheap exact lookup in
/// <see cref="OffsetResolver"/> work for either spelling.
/// </summary>
public static class OffsetParser
{
    /// <summary>Ported verbatim from v3.1 HPP_PATTERNS[0]. Don't "improve" it:
    /// the alternation order and the optional trailing ';' are load-bearing.</summary>
    public const string HppPattern =
        @"(?:uintptr_t|uint32_t|uint64_t|size_t|auto|const\s+\w+|DWORD)\s+" +
        @"(\w+)\s*=\s*(0x[0-9A-Fa-f]+)\s*;?";

    private static readonly Regex HppRegex = new(
        HppPattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Parse a C++ header of offsets. Unmatched lines are ignored.</summary>
    public static Dictionary<string, ulong> ParseHpp(string? text)
    {
        var found = new Dictionary<string, ulong>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(text))
            return found;

        foreach (Match m in HppRegex.Matches(text))
        {
            string name = m.Groups[1].Value;
            if (!TryParseHex(m.Groups[2].Value, out ulong value))
                continue;
            found[name] = value;
            found[FlagTypes.CleanPrefix(name)] = value;
        }
        return found;
    }

    /// <summary>
    /// Parse a JSON offset table.
    ///
    /// VALUE QUIRK (ported on purpose, do not "fix"): string values are read as
    /// HEX (python int(str(v), 16)), so "1A2B" and "0x1A2B" agree, but a
    /// decimal-looking string like "255" means 0x255 = 597. Numeric JSON values
    /// are read as decimal, since JSON numbers are decimal by definition.
    /// This keeps us byte-compatible with the Vanta cache we import in Phase 8.
    /// </summary>
    public static Dictionary<string, ulong> ParseJson(string? text) =>
        ParseJsonTable(text).Map;

    /// <summary>
    /// Parse a JSON offset table and report how fresh the dump claims to be.
    ///
    /// Table containers. Community dumps nest the real table under a key
    /// (imtheo: {"FFlags": {...}}, NtRead: {"FFlagOffsets": {...}, "FFlags":
    /// {...}}, our own cache: {"metadata": ..., "offsets": {...}}) and park
    /// metadata scalars beside it. Only known container names are descended
    /// into — that keeps NtRead's FFlagOffsets block (engine offsets that are
    /// NOT flags) and imtheo's metadata ("Total Offsets": 14636, which would
    /// otherwise import as a flag) out of the table. A flat name -> offset
    /// object still parses as before.
    /// </summary>
    /// <remarks>
    /// Found live 2026-10-05: imtheo's real table sits TWO levels down
    /// ("FFlagOffsets" → "FFlags"), so the single-level scan here returned
    /// ZERO flags from the JSON endpoint and the fetch silently fell back to
    /// the HPP copy — which then lost the merge because an HPP body carries no
    /// "Dumped At" stamp. Two layers is the depth every live source uses, so
    /// descending into a nested known-container is safe and flat tables are
    /// unaffected.
    /// </remarks>
    public static (Dictionary<string, ulong> Map, DateTimeOffset? Freshness) ParseJsonTable(string? text)
    {
        var found = new Dictionary<string, ulong>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text))
            return (found, null);

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            return (found, null);             // not JSON — caller may try HPP
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return (found, null);         // array/scalar root: nothing to map

            JsonElement? table = FindTable(root, depth: 0);

            AddTable(table ?? root, found);

            return (found, FreshnessOf(root));
        }
    }

    /// <summary>How deep FindTable may descend. Two covers every live shape
    /// (imtheo's FFlagOffsets → FFlags); more would only invite surprises.</summary>
    private const int MaxTableDepth = 2;

    /// <summary>
    /// First known container at or below <paramref name="depth"/> wins.
    /// Metadata scalars ("Total Offsets", stamps, versions) are not objects,
    /// so they are skipped by construction — see the guard below.
    /// </summary>
    private static JsonElement? FindTable(JsonElement element, int depth)
    {
        if (element.ValueKind != JsonValueKind.Object || depth > MaxTableDepth)
            return null;

        foreach (var prop in element.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.Object)
                continue;                     // metadata scalar — not a table

            if (FlagJsonSanitizer.ContainerKeys.Contains(
                    prop.Name, StringComparer.OrdinalIgnoreCase))
                return prop.Value;            // first container wins

            if (FindTable(prop.Value, depth + 1) is { } nested)
                return nested;
        }
        return null;
    }

    private static void AddTable(JsonElement source, Dictionary<string, ulong> into)
    {
        var raw = new List<(string Name, ulong Value)>();
        foreach (var prop in source.EnumerateObject())
        {
            if (!TryParseOffsetValue(prop.Value, out ulong value))
                continue;                     // skip unusable entries, keep the rest
            raw.Add((prop.Name, value));
        }

        // A large table is a flag dump, and real flag dumps give every flag its
        // own address (getvexor: 0 shared values in 15,537 entries). The board
        // table uploaded on 2026-12-17 from a bad local scan had 4,225 names
        // sharing 2,086 addresses plus four far outliers — injecting those wrote
        // into unrelated module data and crashed the client. Drop ambiguous and
        // isolated entries on read so a poisoned table cannot be applied even if
        // it is already published.
        if (raw.Count >= MinSanitizeEntries)
            raw = SanitizeFlagEntries(raw);

        foreach (var (name, value) in raw)
        {
            into[name] = value;
            into[FlagTypes.CleanPrefix(name)] = value;
        }
    }

    /// <summary>Tables smaller than this are hand-written/partial and are not
    /// filtered by the flag-table heuristics.</summary>
    private const int MinSanitizeEntries = 200;

    /// <summary>Keep only entries whose offset is unique in the table and sits in
    /// a dense cluster (at least three values within ±1 MB). Real tables pass
    /// untouched; scanner mis-attributions are removed.</summary>
    internal static List<(string Name, ulong Value)> SanitizeFlagEntries(
        List<(string Name, ulong Value)> raw)
    {
        var counts = new Dictionary<ulong, int>(raw.Count);
        foreach (var (_, value) in raw)
            counts[value] = counts.GetValueOrDefault(value) + 1;

        var unique = raw.Where(r => counts[r.Value] == 1).ToList();

        var sorted = unique.Select(r => r.Value).OrderBy(v => v).ToArray();
        const ulong Radius = 1_000_000UL;
        var dense = new HashSet<ulong>();
        foreach (ulong v in sorted)
        {
            ulong lo = v > Radius ? v - Radius : 0;
            ulong hi = v + Radius;
            int start = LowerBound(sorted, lo);
            int end = UpperBound(sorted, hi);
            if (end - start >= 3)
                dense.Add(v);
        }

        return unique.Where(r => dense.Contains(r.Value)).ToList();
    }

    private static int LowerBound(ulong[] sorted, ulong value)
    {
        int lo = 0, hi = sorted.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (sorted[mid] < value) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private static int UpperBound(ulong[] sorted, ulong value)
    {
        int lo = 0, hi = sorted.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (sorted[mid] <= value) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    /// <summary>
    /// How fresh does this dump say it is? Looks for a stamp at the root (or
    /// under a "metadata" block, where our own cache keeps one): imtheo writes
    /// "Dumped At": "20:12 29/09/2026", trackers write "updated"/"ts".
    /// </summary>
    public static DateTimeOffset? FreshnessOf(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;

        foreach (var scope in new[] { root, Scrape(root, "metadata") })
        {
            if (scope.ValueKind != JsonValueKind.Object)
                continue;

            foreach (var prop in scope.EnumerateObject())
            {
                if (!StampKeys.Contains(prop.Name, StringComparer.OrdinalIgnoreCase))
                    continue;

                if (prop.Value.ValueKind == JsonValueKind.String
                    && FlagJsonSanitizer.TryParseStamp(prop.Value.GetString(),
                        out DateTimeOffset parsed))
                    return parsed;

                // unix seconds (or milliseconds) as a number
                if (prop.Value.ValueKind == JsonValueKind.Number
                    && prop.Value.TryGetDouble(out double unix))
                {
                    if (unix > 1e12)
                        unix /= 1000.0;       // milliseconds
                    if (unix is > 0 and < 4_102_444_800)   // up to 2100
                        return DateTimeOffset.FromUnixTimeSeconds((long)unix);
                }
            }
        }
        return null;
    }

    private static readonly string[] StampKeys =
    [
        "dumped at", "dumped_at", "updated", "updateddate", "date",
        "timestamp", "ts", "last modified", "lastmodified",
    ];

    /// <summary>Keys a dump uses to stamp itself, shared with the version
    /// finder — internal so <see cref="OffsetSource"/> can reuse the list
    /// without a second copy drifting.</summary>
    internal static readonly string[] KnownStampKeys = StampKeys;

    private static readonly string[] VersionKeys =
    [
        "roblox version", "client version", "client_version",
        "clientversion", "version", "roblox_version",
    ];

    /// <summary>
    /// Which Roblox build a JSON dump says it is for. Looks at the root and
    /// under "metadata" (where our own cache writes one): imtheo writes
    /// "Roblox Version": "version-02c37bc51a384b8f". Null when the dump does
    /// not say — which is information too: an unversioned dump can never be
    /// trusted over one that names the running build.
    /// </summary>
    public static string? FindVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            foreach (var scope in new[] { root, Scrape(root, "metadata") })
            {
                if (scope.ValueKind != JsonValueKind.Object)
                    continue;

                foreach (var prop in scope.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String
                        && VersionKeys.Contains(prop.Name,
                            StringComparer.OrdinalIgnoreCase))
                    {
                        string v = prop.Value.GetString()?.Trim() ?? "";
                        if (v.Length > 0)
                            return v;
                    }
                }
            }
        }
        catch (JsonException)
        {
            // not JSON — the HPP comment fallback in OffsetSource handles text
        }
        return null;
    }

    private static JsonElement Scrape(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(name, out var found)
            ? found
            : default;

    /// <summary>
    /// Extension-agnostic import: JSON for .json, otherwise HPP with a JSON
    /// fallback. Port of import_file().
    /// </summary>
    public static Dictionary<string, ulong> ParseFile(string path)
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception)
        {
            return [];
        }

        if (Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
            return ParseJson(text);

        var outMap = ParseHpp(text);
        if (outMap.Count == 0)
            outMap = ParseJson(text);         // .txt holding JSON
        return outMap;
    }

    /// <summary>Clipboard paste: no extension to go on, so try HPP then JSON.</summary>
    public static Dictionary<string, ulong> ParseText(string? text)
    {
        var outMap = ParseHpp(text);
        return outMap.Count > 0 ? outMap : ParseJson(text);
    }

    /// <summary>
    /// Single-value coercion shared with <see cref="OffsetCache"/>: JSON number
    /// -> decimal, JSON string -> hex. Public so the cache can reuse it.
    /// </summary>
    public static bool TryParseOffsetValue(JsonElement el, out ulong value)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Number:
                if (el.TryGetUInt64(out value))
                    return true;
                // tolerate an integral double the way python's int() truncates
                if (el.TryGetDouble(out double d) && d >= 0 && d == Math.Floor(d)
                    && d < 18_446_744_073_709_551_616d)
                {
                    value = (ulong)d;
                    return true;
                }
                value = 0;
                return false;

            case JsonValueKind.String:
                return TryParseHex(el.GetString(), out value);

            default:
                value = 0;
                return false;
        }
    }

    /// <summary>Hex with or without the 0x prefix. Bare digits are hex digits.</summary>
    private static bool TryParseHex(string? s, out ulong value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(s))
            return false;
        string t = s.Trim();
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            t = t[2..];
        return ulong.TryParse(t, NumberStyles.HexNumber,
            CultureInfo.InvariantCulture, out value);
    }
}