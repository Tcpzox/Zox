using System.Text.Json;
using System.Text.RegularExpressions;
using Zox.Core.Flags;

namespace Zox.Core.Community;

/// <summary>
/// Client-side copy of the server's validation rules
/// (services/community-board/src/worker.js). The server is still the judge;
/// these checks exist so the Post-a-list dialog answers in one frame instead
/// of after a network round trip.
/// </summary>
public static partial class CommunityRules
{
    public const int UsernameMin = 3;
    public const int UsernameMax = 20;
    public const int MaxTitle = 48;
    public const int MaxDescription = 200;
    public const int MaxTags = 4;
    public const int MaxFlags = 20000;
    public const int MaxValueLength = 4096;
    public const int MaxReportText = 500;
    public const int MaxSearchLength = 60;
    public const int MaxBodyBytes = 5 * 1024 * 1024;

    [GeneratedRegex("^[A-Za-z0-9_-]{3,20}$")]
    private static partial Regex UsernameRx();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{2,99}$")]
    private static partial Regex FlagNameRx();

    /// <summary>Username as stored and compared: trimmed, lowercase.</summary>
    public static string UsernameKey(string raw) => (raw ?? "").Trim().ToLowerInvariant();

    /// <summary>Null when the username is valid, else a sentence for the UI.</summary>
    public static string? UsernameError(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "Pick a username.";
        string trimmed = raw.Trim();
        if (!UsernameRx().IsMatch(trimmed))
            return $"Username must be {UsernameMin} to {UsernameMax} letters, digits, _ or -.";
        return null;
    }

    public static string? TitleError(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "Title is required.";
        int length = raw.Trim().Length;
        if (length < 1 || length > MaxTitle)
            return $"Title must be 1 to {MaxTitle} characters.";
        return null;
    }

    public static string? DescriptionError(string? raw)
    {
        if (raw is null)
            return null;
        if (raw.Trim().Length > MaxDescription)
            return $"Description can be at most {MaxDescription} characters.";
        return null;
    }

    public static string? TagsError(IReadOnlyList<string>? tags)
    {
        if (tags is null || tags.Count == 0)
            return "Choose 1 to 4 tags.";

        var seen = new HashSet<string>(StringComparer.Ordinal);
        int risk = 0;
        foreach (string? tag in tags)
        {
            if (string.IsNullOrWhiteSpace(tag) || !CommunityTags.IsKnown(tag))
                return "Unknown tag.";
            if (!seen.Add(tag.Trim().ToLowerInvariant()))
                continue;
            if (CommunityTags.IsRisk(tag))
                risk++;
        }

        if (seen.Count < 1 || seen.Count > MaxTags)
            return "Choose 1 to 4 tags.";
        if (risk > 1)
            return "Choose one risk tag: illegal or safe.";
        return null;
    }

    /// <summary>Checks a wire flag map (name → text value) against the server rules.</summary>
    public static string? FlagsError(IReadOnlyDictionary<string, string>? flags)
    {
        if (flags is null || flags.Count == 0)
            return "A list needs at least one flag.";
        if (flags.Count > MaxFlags)
            return $"No more than {MaxFlags} flags.";

        foreach (var (name, value) in flags)
        {
            if (string.IsNullOrEmpty(name) || !FlagNameRx().IsMatch(name))
                return $"Bad flag name: {Shorten(name)}";
            if (!FlagTypes.IsKnownFlagName(name))
                return $"Flag name has no Roblox prefix: {Shorten(name)}";
            if (FlagTypes.CleanPrefix(name).Length == 0)
                return $"Flag name needs a name after its prefix: {Shorten(name)}";
            if (value is null)
                return $"Bad value for {Shorten(name)}";
            if (value.Length > MaxValueLength)
                return $"Value too long for {Shorten(name)}";
        }

        try
        {
            int bytes = JsonSerializer.SerializeToUtf8Bytes(flags).Length;
            if (bytes > MaxBodyBytes)
                return "The flag list is too large.";
        }
        catch (JsonException)
        {
            return "The flag list could not be written.";
        }

        return null;
    }

    public static string? ReportError(string? reason, string? text)
    {
        if (!CommunityReportReasons.IsKnown(reason))
            return "Pick a report reason.";
        if (text is not null && text.Trim().Length > MaxReportText)
            return $"Report text can be at most {MaxReportText} characters.";
        return null;
    }

    private static string Shorten(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return "(empty)";
        return text.Length <= 40 ? text : text[..40];
    }
}

/// <summary>A wire flag map plus the repairs made while preparing it.</summary>
public sealed record CommunityPostFlags(Dictionary<string, string> Flags, List<string> Fixes)
{
    public string DescribeFixes() => Fixes.Count == 0
        ? ""
        : $"({string.Join("; ", Fixes.Take(3))}{(Fixes.Count > 3 ? $"; +{Fixes.Count - 3} more" : "")})";
}

/// <summary>
/// Conversions between the app's flag entries and the board's wire shape
/// (a plain <c>{"FFlagFoo": "true"}</c> map, the same shape as a preset file).
/// </summary>
public static class CommunityFlagLists
{
    /// <summary>
    /// First occurrence wins on a repeated name (case-insensitive), the same
    /// rule PresetStore and the flag exporter follow.
    /// </summary>
    public static Dictionary<string, string> ToWireFlags(IEnumerable<FlagEntry> entries)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Name))
                continue;
            string name = entry.Name.Trim();
            if (!seen.Add(name))
                continue;
            map[name] = entry.Value ?? "";
        }

        return map;
    }

    /// <summary>
    /// Prepares a flag list for a post: every name gets a real Roblox prefix
    /// (a bare name like <c>RenderTextureTotalBudgetCount</c> becomes
    /// <c>FIntRenderTextureTotalBudgetCount</c>, picked from the flag type or
    /// value), spaces in a name are dropped, and repeated names keep the first
    /// value. <see cref="CommunityPostFlags.Fixes"/> says what changed.
    /// </summary>
    public static CommunityPostFlags PrepareForPosting(IEnumerable<FlagEntry> entries)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fixes = new List<string>();

        foreach (var entry in entries ?? [])
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Name))
                continue;

            string original = entry.Name.Trim();
            string value = entry.Value ?? "";
            string name = FlagTypes.EnsurePrefix(original, entry.Type, value);
            if (name.Length == 0)
                continue;

            if (!string.Equals(name, original, StringComparison.Ordinal))
            {
                string compact = new string(original.Where(c => !char.IsWhiteSpace(c)).ToArray());
                string added = name.Length > compact.Length ? name[..(name.Length - compact.Length)] : "";
                bool hadPrefix = FlagTypes.Prefixes.Any(
                    p => original.StartsWith(p, StringComparison.OrdinalIgnoreCase));
                string note = hadPrefix
                    ? $"wrote {original} as {name}"
                    : $"added prefix {added} to {original}";
                if (!fixes.Contains(note))
                    fixes.Add(note);
            }

            if (!seen.Add(name))
                continue;
            map[name] = value;
        }

        return new CommunityPostFlags(map, fixes);
    }

    public static List<FlagEntry> ToFlagEntries(IReadOnlyDictionary<string, string>? flags)
    {
        var list = new List<FlagEntry>();
        if (flags is null)
            return list;

        foreach (var (name, value) in flags)
        {
            if (string.IsNullOrWhiteSpace(name))
                continue;
            list.Add(new FlagEntry(name, value ?? ""));
        }

        return list;
    }
}
