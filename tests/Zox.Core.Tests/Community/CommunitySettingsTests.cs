using Zox.Core.Community;
using Zox.Core.Storage;
using Xunit;

namespace Zox.Core.Tests;

public class CommunitySettingsTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "zox-community-settings-" + Guid.NewGuid().ToString("N"));

    public CommunitySettingsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string SettingsPath => Path.Combine(_dir, "settings.json");

    [Fact]
    public void Defaults_point_at_the_live_board_with_no_admin_key()
    {
        var s = new ZoxSettings();
        Assert.Equal("https://zox-board.zoxboard.workers.dev", s.CommunityBoardUrl);
        Assert.Equal("", s.CommunityAdminKey);
        Assert.Equal(CommunityClient.DefaultBaseUrl, s.CommunityBoardUrl);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a url")]
    [InlineData("ftp://example.test")]
    [InlineData("http://")]
    public void Normalize_falls_back_to_the_live_board_for_a_bad_url(string bad)
    {
        var s = new ZoxSettings { CommunityBoardUrl = bad };
        s.Normalize();
        Assert.Equal(CommunityClient.DefaultBaseUrl, s.CommunityBoardUrl);
    }

    [Fact]
    public void Normalize_trims_the_url_trailing_slash_and_admin_key()
    {
        var s = new ZoxSettings
        {
            CommunityBoardUrl = "  https://example.test/board///  ",
            CommunityAdminKey = "  secret-key  ",
        };
        s.Normalize();

        Assert.Equal("https://example.test/board", s.CommunityBoardUrl);
        Assert.Equal("secret-key", s.CommunityAdminKey);
    }

    [Fact]
    public void Save_then_load_round_trips_board_url_and_admin_key()
    {
        var store = new SettingsStore(SettingsPath);
        var s = new ZoxSettings
        {
            CommunityBoardUrl = "https://example.test",
            CommunityAdminKey = "my-admin-key",
        };
        Assert.True(store.Save(s));

        var loaded = store.Load();
        Assert.Equal("https://example.test", loaded.CommunityBoardUrl);
        Assert.Equal("my-admin-key", loaded.CommunityAdminKey);
    }
}
