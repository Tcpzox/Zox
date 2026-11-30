using System.Text.Json;
using Zox.Core.Flags;

namespace Zox.Core.Offsets;

/// <summary>
/// Provides offsets from a local bundled JSON file. Used for offline scenarios
/// and as a fallback when network fetches fail. The file contains a map of
/// flag names to their memory offsets.
/// </summary>
public sealed class LocalOffsetSource
{
    public LocalOffsetSource() { }

    /// <summary>
    /// Parse local offsets JSON. Handles both flat and nested formats.
    /// Format: {"FFlagFoo": "0x12345678", "FIntBar": "0x87654321"} or
    /// {"FFlags": {"FFlagFoo": 12345678, "FIntBar": 2147483649}, "misc": {...}}
    /// </summary>

    /// <summary>
    /// Parse local offsets JSON. Handles both flat and nested formats.
    /// Format: {"FFlagFoo": "0x12345678", "FIntBar": "0x87654321"} or
    /// {"FFlags": {"FFlagFoo": 12345678, "FIntBar": 2147483649}, "misc": {...}}
    /// </summary>
    public static Dictionary<string, ulong> ParseLocalOffsets(string? json)
    {
        var found = new Dictionary<string, ulong>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json))
            return found;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.ValueKind == JsonValueKind.Object)
            {
                // Check if there's a known container at root level
                JsonElement? table = FindLocalTable(root);

                if (table.HasValue)
                {
                    AddLocalOffsets(table.Value, found);
                }
                else
                {
                    // Flat format at root level
                    AddLocalOffsets(root, found);
                }
            }

            return found;
        }
        catch (JsonException)
        {
            return found;
        }
    }

    private static readonly string[] LocalContainerKeys =
    [
        "offsets", "flags", "fflags", "flags_offsets", "data",
    ];

    private static JsonElement? FindLocalTable(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;

        foreach (var prop in element.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.Object)
                continue;

            if (LocalContainerKeys.Contains(
                    prop.Name, StringComparer.OrdinalIgnoreCase))
                return prop.Value;

            // Also check for version-stamped structures (metadata + offsets pattern)
            if (prop.Name.Equals("metadata", StringComparison.OrdinalIgnoreCase))
                continue;
        }

        // Try to find the first object-valued property that looks like a table
        foreach (var prop in element.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.Object)
            {
                // Heuristic: if it has numeric-like keys, it's probably a flag table
                bool looksLikeFlags = false;
                int sampleCount = 0;
                foreach (var innerProp in prop.Value.EnumerateObject())
                {
                    sampleCount++;
                    if (innerProp.Value.ValueKind == JsonValueKind.String ||
                        innerProp.Value.ValueKind == JsonValueKind.Number)
                    {
                        looksLikeFlags = true;
                        break;
                    }
                    if (sampleCount >= 5) break;
                }

                if (looksLikeFlags && sampleCount >= 1)
                    return prop.Value;
            }
        }

        return null;
    }

    private static void AddLocalOffsets(JsonElement source, Dictionary<string, ulong> into)
    {
        foreach (var prop in source.EnumerateObject())
        {
            if (!TryParseLocalValue(prop.Value, out ulong value))
                continue;

            into[prop.Name] = value;

            // Also store the prefix-stripped alias (FFlagFoo -> Foo)
            into[FlagTypes.CleanPrefix(prop.Name)] = value;
        }
    }

    private static bool TryParseLocalValue(JsonElement el, out ulong value)
    {
        value = 0;

        switch (el.ValueKind)
        {
            case JsonValueKind.Number:
                if (el.TryGetUInt64(out var u64))
                {
                    value = u64;
                    return true;
                }
                // Handle doubles that fit in ulong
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
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
            t.StartsWith("0X", StringComparison.OrdinalIgnoreCase))
        {
            t = t[2..];
        }

        return ulong.TryParse(t, System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture, out value);
    }
}