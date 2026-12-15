using Zox.Core.Community;
using Xunit;

namespace Zox.Core.Tests;

public class CommunityCacheTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "zox-community-cache-" + Guid.NewGuid().ToString("N"));

    public CommunityCacheTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string CachePath => Path.Combine(_dir, "cache", "community.json");

    private static List<CommunityPost> Sample() =>
    [
        new CommunityPost
        {
            Id = "k7m2x9",
            Title = "Low ping pack",
            Description = "Cuts network wait.",
            Author = "milo",
            AuthorOwner = true,
            Tags = ["ping", "fps"],
            FlagCount = 3,
            CreatedAt = new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero),
            UpdatedAt = new DateTimeOffset(2026, 12, 15, 11, 0, 0, TimeSpan.Zero),
            Version = 2,
            Pinned = true,
            Upvotes = 12,
            Downvotes = 1,
            Score = 11,
            Uses = 340,
            MyVote = 1,
        },
    ];

    [Fact]
    public void Load_with_no_file_returns_null()
    {
        Assert.Null(new CommunityCache(CachePath).Load());
    }

    [Fact]
    public void Save_then_load_round_trips_every_card_field()
    {
        var cache = new CommunityCache(CachePath);

        Assert.True(cache.Save(Sample()));

        var snapshot = cache.Load();
        Assert.NotNull(snapshot);
        Assert.Single(snapshot!.Posts);
        var post = snapshot.Posts[0];
        Assert.Equal("k7m2x9", post.Id);
        Assert.Equal("Low ping pack", post.Title);
        Assert.Equal("Cuts network wait.", post.Description);
        Assert.Equal("milo", post.Author);
        Assert.True(post.AuthorOwner);
        Assert.Equal(["fps", "ping"], post.Tags.OrderBy(t => t));
        Assert.Equal(3, post.FlagCount);
        Assert.Equal(2, post.Version);
        Assert.True(post.Pinned);
        Assert.Equal(12, post.Upvotes);
        Assert.Equal(1, post.Downvotes);
        Assert.Equal(11, post.Score);
        Assert.Equal(340, post.Uses);
        Assert.Equal(1, post.MyVote);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero), post.CreatedAt);
        Assert.Null(post.Flags);
        Assert.True(snapshot.SavedAt > DateTimeOffset.MinValue);
        Assert.False(File.Exists(CachePath + ".tmp"));
    }

    [Fact]
    public void Save_of_an_empty_list_is_read_back_as_empty()
    {
        var cache = new CommunityCache(CachePath);
        Assert.True(cache.Save([]));

        var snapshot = cache.Load();
        Assert.NotNull(snapshot);
        Assert.Empty(snapshot!.Posts);
    }

    [Fact]
    public void Load_of_a_corrupt_file_returns_null()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
        File.WriteAllText(CachePath, "not json at all");

        Assert.Null(new CommunityCache(CachePath).Load());
    }

    [Fact]
    public void Save_replaces_the_previous_cache()
    {
        var cache = new CommunityCache(CachePath);
        cache.Save(Sample());
        cache.Save([new CommunityPost { Id = "other", Title = "Other", Tags = ["funny"] }]);

        var snapshot = cache.Load();
        Assert.Single(snapshot!.Posts);
        Assert.Equal("other", snapshot.Posts[0].Id);
    }
}
