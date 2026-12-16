using Zox.Core.Community;
using Xunit;

namespace Zox.Core.Tests;

public class CommunityIdentityStoreTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "zox-community-id-" + Guid.NewGuid().ToString("N"));

    public CommunityIdentityStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string IdentityPath => Path.Combine(_dir, "community", "identity.json");

    [Fact]
    public void Load_with_no_file_returns_null()
    {
        var store = new CommunityIdentityStore(IdentityPath);
        Assert.Null(store.Load());
    }

    [Fact]
    public void Save_then_load_round_trips_username_and_token()
    {
        var store = new CommunityIdentityStore(IdentityPath);

        Assert.True(store.Save(new CommunityIdentity("Milo", "secret-token-123")));

        var loaded = store.Load();
        Assert.NotNull(loaded);
        Assert.Equal("Milo", loaded!.Username);
        Assert.Equal("secret-token-123", loaded.Token);
        Assert.False(File.Exists(IdentityPath + ".tmp"));
    }

    [Fact]
    public void Save_overwrites_the_previous_identity()
    {
        var store = new CommunityIdentityStore(IdentityPath);
        store.Save(new CommunityIdentity("first", "token-one"));
        store.Save(new CommunityIdentity("second", "token-two"));

        var loaded = store.Load();
        Assert.Equal("second", loaded!.Username);
        Assert.Equal("token-two", loaded.Token);
    }

    [Theory]
    [InlineData("", "token")]
    [InlineData("ab", "token")]
    [InlineData("milo", "")]
    [InlineData("milo", "   ")]
    public void Save_refuses_an_empty_or_invalid_identity(string username, string token)
    {
        var store = new CommunityIdentityStore(IdentityPath);
        Assert.False(store.Save(new CommunityIdentity(username, token)));
        Assert.False(File.Exists(IdentityPath));
    }

    [Fact]
    public void Load_of_a_corrupt_file_returns_null()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(IdentityPath)!);
        File.WriteAllText(IdentityPath, "{ this is not json");

        var store = new CommunityIdentityStore(IdentityPath);
        Assert.Null(store.Load());
    }

    [Fact]
    public void Load_of_a_file_missing_fields_returns_null()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(IdentityPath)!);
        File.WriteAllText(IdentityPath, """{ "Username": "milo", "Token": "" }""");

        var store = new CommunityIdentityStore(IdentityPath);
        Assert.Null(store.Load());
    }

    [Fact]
    public void Save_keeps_every_username_this_pc_has_claimed()
    {
        var store = new CommunityIdentityStore(IdentityPath);
        store.Save(new CommunityIdentity("first", "token-one"));
        store.Save(new CommunityIdentity("second", "token-two"));

        var all = store.LoadAll();
        Assert.Equal(2, all.Count);
        Assert.Equal("first", all[0].Username);
        Assert.Equal("token-one", all[0].Token);
        Assert.Equal("second", all[1].Username);
        Assert.Equal("token-two", all[1].Token);

        // Load still means the most recent one.
        Assert.Equal("second", store.Load()!.Username);

        // Find returns the token for an older post's author, any casing.
        Assert.Equal("token-one", store.Find("FIRST")!.Token);
        Assert.Null(store.Find("never-used"));
    }

    [Fact]
    public void Saving_the_same_username_again_replaces_its_token_only()
    {
        var store = new CommunityIdentityStore(IdentityPath);
        store.Save(new CommunityIdentity("alpha", "old-token"));
        store.Save(new CommunityIdentity("beta", "beta-token"));
        store.Save(new CommunityIdentity("Alpha", "new-token"));

        var all = store.LoadAll();
        Assert.Equal(2, all.Count);
        Assert.Equal("beta", all[0].Username);
        Assert.Equal("Alpha", all[1].Username);
        Assert.Equal("new-token", all[1].Token);
        Assert.Equal("new-token", store.Find("alpha")!.Token);
    }

    [Fact]
    public void The_old_single_identity_file_still_loads()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(IdentityPath)!);
        File.WriteAllText(IdentityPath,
            """{ "Username": "zox", "Token": "old-token" }""");

        var store = new CommunityIdentityStore(IdentityPath);
        Assert.Equal("zox", store.Load()!.Username);
        Assert.Equal("old-token", store.Find("zox")!.Token);
    }

    [Fact]
    public void Clear_deletes_the_file_and_is_safe_on_a_missing_one()
    {
        var store = new CommunityIdentityStore(IdentityPath);
        store.Save(new CommunityIdentity("milo", "token"));

        Assert.True(store.Clear());
        Assert.False(File.Exists(IdentityPath));
        Assert.Null(store.Load());
        Assert.True(store.Clear());
    }
}
