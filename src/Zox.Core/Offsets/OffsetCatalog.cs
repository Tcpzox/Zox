namespace Zox.Core.Offsets;

/// <summary>One fetchable offset source the user can pick in Settings.</summary>
public sealed record OffsetCatalogEntry(string Id, string Label, string[] Urls)
{
    public override string ToString() => Label;
}

/// <summary>
/// The offset tables Zox knows how to fetch, each with a stable id that
/// settings.json can name. Replaces the old hardcoded three-URL list as the
/// thing the UI offers: users can CHOOSE a source rather than have
/// every fetch merge everything, and a named choice needs a named catalog.
///
/// "all" is a real choice, not a fallback: the union is the best table when
/// no dump names the running build, so it stays the default. "custom" is a
/// user URL held on the settings, not here.
///
/// Merge strategy: when combining multiple sources, the most recently updated
/// value for each individual flag wins (based on per-key timestamps from JSON
/// "Dumped At" stamps or HTTP headers).
/// </summary>
public static class OffsetCatalog
{
    public const string AllSourceId = "all";
    public const string CustomSourceId = "custom";
    public const string DefaultSourceId = AllSourceId;

    /// <summary>
    /// The real, fetchable tables with their URL variants.
    /// Sources are fetched and merged with a "last updated wins" strategy per key.
    ///
    /// The imtheo/NtRead mirrors were removed on 2026-12-09 on the owner's
    /// instruction: getvexor serves the live build without a version in the URL,
    /// so a Roblox update no longer changes the address we must fetch.
    /// Verified live 2026-12-09: getvexor 15,286 flags for version-70bb79661b974de9.
    /// </summary>
    public static readonly OffsetCatalogEntry[] Sources =
    [
        // Our own table (github.com/Tcpzox/zox-offsets): published only after it
        // validated, only for the build it was dumped from, and with the build id
        // in the metadata — so it wins the merge against undated mirrors.
        new("zox",
            "zox-offsets — validated per-build tables",
            [
                "https://raw.githubusercontent.com/Tcpzox/zox-offsets/main/FFlags.json",
            ]),
        // getvexor: always the LIVE build, JSON first because its own stamp dates it.
        new("getvexor",
            "getvexor.fyi — live flag dump",
            [
                "https://getvexor.fyi/fflags.json",
                "https://getvexor.fyi/fflags.hpp",
            ]),
    ];

    /// <summary>Every catalog URL — what "all" fetches. JSON of each dump
    /// first (its own stamp dates it), the HPP twin after as fallback.
    /// DECLARED BEFORE Choices: static initializers run in order, and Choices
    /// passes this array into its "all" row.</summary>
    public static readonly string[] AllUrls =
    [
        ..Sources.SelectMany(s => s.Urls),
    ];

    /// <summary>The pickable list for a combo: every real source, then
    /// "all sources merged", then the custom URL row.</summary>
    public static readonly OffsetCatalogEntry[] Choices =
    [
        ..Sources,
        new(AllSourceId, "All sources (merged)", AllUrls),
        new(CustomSourceId, "Custom URL…", Array.Empty<string>()),
    ];

    /// <summary>The URLs to fetch for a settings source id. Unknown ids yield
    /// the "all" set — a fetch must never silently do nothing.</summary>
    public static string[] UrlsFor(string? sourceId, string? customUrl)
    {
        if (string.Equals(sourceId, CustomSourceId, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(customUrl))
        {
            return [customUrl.Trim()];
        }

        if (string.Equals(sourceId, AllSourceId, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(sourceId))
            return AllUrls;

        return Sources.FirstOrDefault(s => string.Equals(s.Id, sourceId,
                StringComparison.OrdinalIgnoreCase))?.Urls ?? AllUrls;
    }

    /// <summary>True when the id names something the settings page offers.</summary>
    public static bool IsKnownSource(string? sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId))
            return false;
        return Choices.Any(c => string.Equals(c.Id, sourceId,
            StringComparison.OrdinalIgnoreCase));
    }
}
