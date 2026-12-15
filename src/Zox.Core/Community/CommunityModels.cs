using System.Text.Json.Serialization;
using Zox.Core.Flags;

namespace Zox.Core.Community;

/// <summary>
/// Outcome of one board call. Methods never throw for network or server
/// reasons: they return Ok=false with a code and a sentence for the UI.
/// </summary>
public sealed record CommunityResult<T>(bool Ok, T? Value, string ErrorCode, string Message)
{
    public static CommunityResult<T> Success(T value) => new(true, value, "", "");

    public static CommunityResult<T> Fail(string errorCode, string message) =>
        new(false, default, errorCode, message);
}

/// <summary>A claimed username and its secret token (returned once).</summary>
public sealed record CommunityClaim(string Username, string Token, bool Owner, bool Admin = false);

/// <summary>Result of a vote call. MyVote is 1, -1 or 0.</summary>
public sealed record CommunityVoteResult(int Upvotes, int Downvotes, int Score, int MyVote);

/// <summary>Result of a use call. Counted is false when this name already used the post.</summary>
public sealed record CommunityUseResult(int Uses, bool Counted);

/// <summary>
/// One post on the board. List calls fill the card fields; detail and
/// create/edit calls also fill <see cref="Flags"/>.
/// </summary>
public sealed class CommunityPost
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("description")] public string Description { get; set; } = "";
    [JsonPropertyName("author")] public string Author { get; set; } = "";
    [JsonPropertyName("authorOwner")] public bool AuthorOwner { get; set; }
    [JsonPropertyName("tags")] public List<string> Tags { get; set; } = [];
    [JsonPropertyName("flagCount")] public int FlagCount { get; set; }
    [JsonPropertyName("createdAt")] public DateTimeOffset CreatedAt { get; set; }
    [JsonPropertyName("updatedAt")] public DateTimeOffset UpdatedAt { get; set; }
    [JsonPropertyName("version")] public int Version { get; set; }
    [JsonPropertyName("pinned")] public bool Pinned { get; set; }
    [JsonPropertyName("upvotes")] public int Upvotes { get; set; }
    [JsonPropertyName("downvotes")] public int Downvotes { get; set; }
    [JsonPropertyName("score")] public int Score { get; set; }
    [JsonPropertyName("uses")] public int Uses { get; set; }
    [JsonPropertyName("myVote")] public int MyVote { get; set; }

    [JsonPropertyName("flags")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Flags { get; set; }

    /// <summary>True when the post carries the red Illegal warning tag.</summary>
    [JsonIgnore]
    public bool IsIllegal =>
        Tags?.Any(t => string.Equals(t, CommunityTags.Illegal, StringComparison.OrdinalIgnoreCase)) == true;

    /// <summary>The wire flag map as ready-to-apply entries. Empty when not loaded.</summary>
    [JsonIgnore]
    public List<FlagEntry> FlagEntries =>
        CommunityFlagLists.ToFlagEntries(Flags);

    /// <summary>Human tag list, e.g. "FPS · Ping".</summary>
    [JsonIgnore]
    public string TagSummary =>
        Tags is { Count: > 0 }
            ? string.Join(" · ", Tags.Select(CommunityTags.Label))
            : "No tags";

    public CommunityPost Clone() => new()
    {
        Id = Id,
        Title = Title,
        Description = Description,
        Author = Author,
        AuthorOwner = AuthorOwner,
        Tags = [.. Tags ?? []],
        FlagCount = FlagCount,
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt,
        Version = Version,
        Pinned = Pinned,
        Upvotes = Upvotes,
        Downvotes = Downvotes,
        Score = Score,
        Uses = Uses,
        MyVote = MyVote,
        Flags = Flags is null ? null : new Dictionary<string, string>(Flags),
    };
}

/// <summary>Query for the board list.</summary>
public sealed record CommunityQuery
{
    public CommunitySort Sort { get; init; } = CommunitySort.Latest;

    /// <summary>Every selected tag must be on the post.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>Matches title, author or flag name.</summary>
    public string Search { get; init; } = "";

    /// <summary>Only posts from the saved username.</summary>
    public bool Mine { get; init; }
}

/// <summary>Partial update for a post. Null fields are not sent.</summary>
public sealed record CommunityEdit
{
    public string? Title { get; init; }
    public string? Description { get; init; }
    public IReadOnlyList<string>? Tags { get; init; }
    public IReadOnlyDictionary<string, string>? Flags { get; init; }
}

/// <summary>One report from the owner's queue.</summary>
public sealed record CommunityReport(
    string Id,
    string PostId,
    string PostTitle,
    string PostAuthor,
    string PostStatus,
    string Reporter,
    string Reason,
    string Text,
    string Status,
    DateTimeOffset CreatedAt);
