namespace Zox.Core.Storage;

/// <summary>
/// The settings values that are really small closed vocabularies, kept as one
/// place each so the Settings page's combo and
/// <see cref="ZoxSettings.Normalize"/> can never disagree about what is valid.
///
/// These are plain string constants rather than enums on purpose: the values
/// round-trip through settings.json, and an enum whose members are renamed
/// would silently change what a stored setting means. A string that stops being
/// recognised falls back to the default loudly, which is recoverable.
/// </summary>
public static class CleanerRetention
{
    public const string DefaultLabel = "After 1 Day";

    public static readonly IReadOnlyList<string> Labels =
    [
        "Never",
        "After 1 Hour",
        "After 1 Day",
        "After 1 Week",
        "After 1 Month",
    ];

    public static bool IsKnown(string? value) =>
        value is not null && Labels.Contains(value, StringComparer.Ordinal);

    /// <summary>
    /// The label as a cutoff age, or null for "Never" and for anything
    /// unrecognised — a null cutoff means the cleaner does nothing, which is
    /// the safe reading of an unknown value.
    /// </summary>
    public static TimeSpan? ToAge(string? label) => label switch
    {
        "After 1 Hour" => TimeSpan.FromHours(1),
        "After 1 Day" => TimeSpan.FromDays(1),
        "After 1 Week" => TimeSpan.FromDays(7),
        "After 1 Month" => TimeSpan.FromDays(30),
        _ => null,
    };
}

/// <summary>
/// Windows scheduling priority for the Roblox process.
///
/// Realtime is intentionally not offered. A realtime-priority Roblox starves
/// the compositor and the input thread, which shows up as the whole desktop
/// stuttering — the game becomes unplayable for the opposite reason to the one
/// the setting exists for.
/// </summary>
public static class RobloxPriorityScale
{
    public const string DefaultLabel = "High";

    public static readonly IReadOnlyList<string> Labels =
    [
        "High",
        "Above normal",
        "Normal",
        "Below normal",
        "Low",
    ];

    public static bool IsKnown(string? value) =>
        value is not null && Labels.Contains(value, StringComparer.Ordinal);
}

/// <summary>What a snap-tap group does while two of its keys are held.</summary>
public static class SnapTapPriorityMode
{
    public const string DefaultLabel = "Last key wins (Snap Tap)";

    public static readonly IReadOnlyList<string> Labels =
    [
        "Last key wins (Snap Tap)",
        "First key wins (classic)",
    ];

    public static bool IsKnown(string? value) =>
        value is not null && Labels.Contains(value, StringComparer.Ordinal);

    /// <summary>True for the standard behaviour: the newest key takes over.</summary>
    public static bool IsLastKeyWins(string? value) =>
        !string.Equals(value, "First key wins (classic)", StringComparison.Ordinal);
}

/// <summary>
/// Turns the snap-tap key-groups text box into actual key groups.
///
/// The format is Voidstrap's and is deliberately forgiving: groups separated by
/// commas, keys separated by whitespace, so "A D, W S" and "a d ,w s" are the
/// same three-pairs answer. Keys are single characters — the whole feature is
/// WASD-style movement pairs, and a key name that is longer than one character
/// means the user typed something this cannot act on.
/// </summary>
public static class SnapTapGroups
{
    /// <summary>
    /// Parse into groups of keys. A group with fewer than two usable keys is
    /// dropped: a one-key "group" cannot cancel anything, and keeping it would
    /// imply a pairing that does not exist.
    /// </summary>
    public static List<string[]> Parse(string? text)
    {
        var groups = new List<string[]>();

        if (string.IsNullOrWhiteSpace(text))
            return groups;

        foreach (var chunk in text.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var keys = chunk
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(k => k.ToUpperInvariant())
                .Where(k => k.Length == 1)
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            if (keys.Length >= 2)
                groups.Add(keys);
        }

        return groups;
    }

    /// <summary>Flatten back to the text form, for writing a cleaned value back.</summary>
    public static string Format(IEnumerable<string[]> groups) =>
        string.Join(", ", groups.Select(g => string.Join(' ', g)));
}