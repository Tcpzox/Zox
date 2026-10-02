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
    public static Dictionary<string, ulong> ParseJson(string? text)
    {
        var found = new Dictionary<string, ulong>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text))
            return found;

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            return found;                     // not JSON — caller may try HPP
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return found;                 // array/scalar root: nothing to map

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (!TryParseOffsetValue(prop.Value, out ulong value))
                    continue;                // skip unusable entries, keep the rest
                found[prop.Name] = value;
                found[FlagTypes.CleanPrefix(prop.Name)] = value;
            }
        }
        return found;
    }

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