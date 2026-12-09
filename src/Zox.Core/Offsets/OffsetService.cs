using System.Net.Http.Headers;
using System.Text.Json;
using Zox.Core.Flags;

namespace Zox.Core.Offsets;

/// <summary>
/// Fetches the list of available offsets from the upstream catalog so users
/// can browse and add flags from the offset table without knowing the exact
/// names.
/// </summary>
public class OffsetService
{
    private readonly HttpClient _http;

    public OffsetService(HttpClient http)
    {
        _http = http;
    }

    /// <summary>
    /// Fetch all available offsets from getvexor.fyi. Returns a list of
    /// OffsetEntry objects with name, RVA, prefix, and inferred type.
    /// </summary>
    public async Task<List<OffsetEntry>> FetchOffsetsAsync(CancellationToken ct = default)
    {
        var entries = new List<OffsetEntry>();
        // Unversioned: getvexor resolves it to the LIVE build, so a Roblox
        // update does not change this address.
        string url = "https://getvexor.fyi/fflags.json";

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
            var cacheControl = new CacheControlHeaderValue();
            cacheControl.NoCache = true;
            request.Headers.CacheControl = cacheControl;

            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
                return entries;

            string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            entries = ParseOffsetJson(text) ?? new();
        }
        catch (Exception)
        {
            // Network or parse errors - return empty list
        }

        return entries;
    }

    /// <summary>
    /// Parse an offset dump JSON (getvexor shape) into OffsetEntry objects.
    /// Handles both flat and nested table formats, including two-level nesting
    /// like {"FFlagOffsets": {"FFlags": {...}}}.
    /// </summary>
    public static List<OffsetEntry> ParseOffsetJson(string json)
    {
        var entries = new List<OffsetEntry>();
        if (string.IsNullOrWhiteSpace(json))
            return entries;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.ValueKind == JsonValueKind.Object)
            {
                // Handle nested tables (the dump uses an "FFlags" key, up to 2 levels)
                JsonElement? table = FindTable(root);
                var target = table ?? root;

                foreach (var prop in target.EnumerateObject())
                {
                    if (TryParseOffsetValue(prop.Value, out ulong rva))
                    {
                        string prefix = FlagTypes.CleanPrefix(prop.Name) ?? "FFlag";
                        int type = OffsetEntry.InferType(prefix, "");
                        entries.Add(new OffsetEntry
                        {
                            Name = prop.Name,
                            Rva = rva,
                            Prefix = prefix,
                            Type = type,
                            TypeStr = OffsetEntry.TypeLabel(type)
                        });
                    }
                }
            }

            // Sort by name (case-insensitive)
            entries.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception)
        {
            // JSON parse error
        }

        return entries;
    }

    private static int InferTypeForName(string name)
    {
        string lower = name.ToLowerInvariant();
        if (lower.Contains("flag") || lower.Contains("log")) return 0;  // bool
        if (lower.Contains("int")) return 1;  // int
        if (lower.Contains("float")) return 2;  // float
        return 3;  // string
    }

    public static string TypeLabel(int type) => type switch
    {
        0 => "Bool",
        1 => "Int",
        2 => "Float",
        _ => "String"
    };

    /// <summary>
    /// Find the actual table containing flags. Handles nested structures like:
    /// {"FFlagOffsets": {"FFlags": {...}}} (2 levels) or {"FFlags": {...}} (1 level)
    /// </summary>
    private static JsonElement? FindTable(JsonElement element, int depth = 0)
    {
        if (element.ValueKind != JsonValueKind.Object || depth > 2)
            return null;

        foreach (var prop in element.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.Object)
            {
                string keyLower = prop.Name.ToLowerInvariant();
                // "fflags", "fflagoffsets", "flags", "offsets" are container keys
                if (keyLower == "fflags" || keyLower == "fflagoffsets" ||
                    keyLower == "flags" || keyLower == "offsets")
                {
                    // First level match - but might need to descend further
                    JsonElement? furtherNested = FindTable(prop.Value, depth + 1);
                    return furtherNested ?? prop.Value;
                }

                // Keep descending to find nested structure
                JsonElement? deeper = FindTable(prop.Value, depth + 1);
                if (deeper is not null)
                    return deeper;
            }
        }

        // If this element looks like a flag table (name -> offset mapping), return it
        foreach (var prop in element.EnumerateObject())
        {
            if (TryParseOffsetValue(prop.Value, out _))
                return element;  // This is a flag table
        }

        return null;
    }

    private static bool TryParseOffsetValue(JsonElement el, out ulong value)
    {
        value = 0;

        switch (el.ValueKind)
        {
            case JsonValueKind.Number:
                if (el.TryGetUInt64(out value))
                    return true;
                if (el.TryGetDouble(out double d) && d >= 0 && d == Math.Floor(d) && d <= ulong.MaxValue)
                {
                    value = (ulong)d;
                    return true;
                }
                return false;

            case JsonValueKind.String:
                return TryParseHex(el.GetString(), out value);

            default:
                return false;
        }
    }

    private static bool TryParseHex(string? s, out ulong value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(s))
            return false;

        string t = s.Trim();
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            t = t[2..];

        return ulong.TryParse(t, System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture, out value);
    }
}