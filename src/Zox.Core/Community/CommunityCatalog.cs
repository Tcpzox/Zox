namespace Zox.Core.Community;

/// <summary>One fixed tag a post can carry (docs/community-board.md section 3).</summary>
public sealed record CommunityTag(string Id, string Label, string Description, bool IsRisk);

/// <summary>
/// The fixed tag list. People pick from this list; they do not type tags.
/// The ids must match the server exactly (services/community-board/src/worker.js).
/// </summary>
public static class CommunityTags
{
    public const string Illegal = "illegal";
    public const string Safe = "safe";
    public const string Fps = "fps";
    public const string Ping = "ping";
    public const string Random = "random";
    public const string Funny = "funny";
    public const string Nice = "nice";

    public static readonly CommunityTag[] All =
    [
        new(Illegal, "Illegal", "Flags that break Roblox rules. Use at your own risk.", true),
        new(Safe, "Safe", "On the Roblox allowlist.", true),
        new(Fps, "FPS", "Helps frame rate.", false),
        new(Ping, "Ping", "Helps network latency.", false),
        new(Random, "Random", "Mixed changes with no single goal.", false),
        new(Funny, "Funny", "Joke or meme lists.", false),
        new(Nice, "Nice", "Clean look, small polish.", false),
    ];

    public static readonly string[] Ids = All.Select(t => t.Id).ToArray();
    public static readonly string[] RiskIds = All.Where(t => t.IsRisk).Select(t => t.Id).ToArray();

    public static bool IsKnown(string? id) => Find(id) is not null;

    public static CommunityTag? Find(string? id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : All.FirstOrDefault(t =>
                string.Equals(t.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string Label(string? id) => Find(id)?.Label ?? (id ?? "");

    public static bool IsRisk(string? id) => Find(id)?.IsRisk == true;
}

/// <summary>How the board list is ordered.</summary>
public enum CommunitySort
{
    Latest,
    Uses,
    Random,
}

/// <summary>Sort ids and labels, kept in one place so the UI and API agree.</summary>
public static class CommunitySorts
{
    public static readonly CommunitySort[] All =
        [CommunitySort.Latest, CommunitySort.Uses, CommunitySort.Random];

    public static string Id(CommunitySort sort) => sort switch
    {
        CommunitySort.Uses => "uses",
        CommunitySort.Random => "random",
        _ => "latest",
    };

    public static string Label(CommunitySort sort) => sort switch
    {
        CommunitySort.Uses => "Most used",
        CommunitySort.Random => "Random",
        _ => "Latest",
    };
}

/// <summary>One reason a post can be reported.</summary>
public sealed record CommunityReason(string Id, string Label);

/// <summary>The fixed report reasons the server accepts.</summary>
public static class CommunityReportReasons
{
    public static readonly CommunityReason[] All =
    [
        new("spam", "Spam"),
        new("stolen", "Stolen list"),
        new("broken", "Broken flags"),
        new("content", "Bad content"),
        new("other", "Other"),
    ];

    public static bool IsKnown(string? id) =>
        All.Any(r => string.Equals(r.Id, id, StringComparison.Ordinal));

    public static string Label(string? id) =>
        All.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.Ordinal))?.Label
        ?? (id ?? "");
}
