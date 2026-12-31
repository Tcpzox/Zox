using Zox.Core.Multi;
using Xunit;

namespace Zox.Core.Tests.Multi;

public class RobloxDeepLinkTests
{
    [Fact]
    public void Public_place_builds_a_place_id_link()
    {
        Assert.Equal(
            "roblox://experiences/start?placeId=1818",
            RobloxDeepLink.Build(new JoinTarget { PlaceId = 1818 }));
    }

    [Fact]
    public void Job_id_is_escaped_into_gameInstanceId()
    {
        string url = RobloxDeepLink.Build(new JoinTarget { PlaceId = 1818, JobId = "job/1+2" });
        Assert.Equal("roblox://experiences/start?placeId=1818&gameInstanceId=job%2F1%2B2", url);
    }

    [Fact]
    public void Private_server_uses_link_and_access_codes_instead_of_job_id()
    {
        string url = RobloxDeepLink.Build(new JoinTarget
        {
            PlaceId = 1818,
            JobId = "ignored",
            LinkCode = "link+/=",
            AccessCode = "acc=1",
        });

        Assert.Contains("placeId=1818", url);
        Assert.Contains("accessCode=acc%3D1", url);
        Assert.Contains("linkCode=link%2B%2F%3D", url);
        Assert.DoesNotContain("gameInstanceId", url);
    }

    [Fact]
    public void Invalid_place_builds_nothing()
    {
        Assert.Equal("", RobloxDeepLink.Build(new JoinTarget { PlaceId = 0 }));
        Assert.Equal("", RobloxDeepLink.Build(new JoinTarget { PlaceId = -5 }));
    }

    [Fact]
    public void LaunchLink_parses_the_same_roblox_scheme_links()
    {
        Assert.True(LaunchLink.TryParseTarget(
            "roblox://experiences/start?placeId=1818&gameInstanceId=job-1", out var publicTarget, out _));
        Assert.Equal(1818, publicTarget.PlaceId);
        Assert.Equal("job-1", publicTarget.JobId);
        Assert.False(publicTarget.IsPrivateServer);

        Assert.True(LaunchLink.TryParseTarget(
            "roblox://experiences/start?placeId=1818&accessCode=acc&linkCode=lnk", out var privateTarget, out _));
        Assert.True(privateTarget.IsPrivateServer);
        Assert.Equal("acc", privateTarget.AccessCode);
        Assert.Equal("lnk", privateTarget.LinkCode);
    }
}

public class QuickLaunchStoreTests : IDisposable
{
    private readonly string _dir;
    private readonly string _path;

    public QuickLaunchStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "zox-quicklaunch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "launch", "favourites.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void Build_accepts_place_id_links_and_private_codes()
    {
        var fromId = QuickLaunchStore.Build("", "1818", "", out string error);
        Assert.NotNull(fromId);
        Assert.Equal("", error);
        Assert.Equal("Place 1818", fromId!.Name);
        Assert.Equal(1818, fromId.PlaceId);
        Assert.Equal("", fromId.JobId);
        Assert.Equal("place 1818", fromId.Describe());

        var fromPrivateLink = QuickLaunchStore.Build(
            "Adopt Me", "https://www.roblox.com/games/1818/Adopt-Me?privateServerLinkCode=ABC123", "", out _);
        Assert.NotNull(fromPrivateLink);
        Assert.Equal("Adopt Me", fromPrivateLink!.Name);
        Assert.Equal("ABC123", fromPrivateLink.LinkCode);
        Assert.Equal("place 1818 - private server", fromPrivateLink.Describe());

        var withCode = QuickLaunchStore.Build(
            "Job to private", "https://www.roblox.com/games/1818?gameId=job-9", "CODE9", out _);
        Assert.NotNull(withCode);
        Assert.Equal("", withCode!.JobId);
        Assert.Equal("CODE9", withCode.LinkCode);
    }

    [Fact]
    public void Build_rejects_missing_place_and_cleans_names()
    {
        Assert.Null(QuickLaunchStore.Build("x", "not a place", "", out string error));
        Assert.NotEqual("", error);

        string longName = new('a', 90);
        var pinned = QuickLaunchStore.Build(longName, "1818", "", out _);
        Assert.NotNull(pinned);
        Assert.Equal(QuickLaunchStore.MaxNameLength, pinned!.Name.Length);
    }

    [Fact]
    public void Save_and_load_round_trip_deduplicate_and_bound_the_list()
    {
        var store = new QuickLaunchStore(_path);
        Assert.Empty(store.Load());

        var items = new List<LaunchFavourite>
        {
            new() { Name = "Keep", PlaceId = 1818, JobId = "job-1" },
            new() { Name = "Duplicate", PlaceId = 1818, JobId = "job-1" },
            new() { Name = "", PlaceId = 42 },
            new() { Name = "Invalid", PlaceId = 0 },
        };
        for (int i = 0; i < 230; i++)
            items.Add(new LaunchFavourite { Name = $"Place {i}", PlaceId = 5000 + i });

        Assert.True(store.Save(items));
        var loaded = store.Load();
        Assert.Equal(QuickLaunchStore.MaxFavourites, loaded.Count);
        Assert.Equal("Keep", loaded[0].Name);
        Assert.Equal(1818, loaded[0].PlaceId);
        Assert.Equal("job-1", loaded[0].JobId);
        Assert.Equal("Place 42", loaded[1].Name);
    }

    [Fact]
    public void Corrupt_or_missing_file_loads_empty()
    {
        var store = new QuickLaunchStore(_path);
        Assert.Empty(store.Load());

        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, "not json");
        Assert.Empty(store.Load());
    }
}

public class RobloxLogFollowerTests : IDisposable
{
    private readonly string _dir;

    public RobloxLogFollowerTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "zox-log-follower-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static string JoinLines(long placeId, string jobId, long userId, string timestamp = "2026-12-31T12:00:00.000Z") =>
        $"{timestamp},0.0,ABCD,6 [FLog::Output] ! Joining game '{jobId}' place {placeId} at 1.2.3.4\n" +
        $"{timestamp},0.1,ABCD,6 [FLog::GameJoinLoadTime] Report game_join_loadtime: placeid:{placeId}, join_time:2.73, universeid:8220026920, userid:{userId},\n";

    [Fact]
    public void Poll_reads_identity_and_appended_disconnect_incrementally()
    {
        string log = Path.Combine(_dir, "20261231T120000Z_Player_ABC_last.log");
        File.WriteAllText(log, JoinLines(1818, "job-123", 42));

        var follower = new RobloxLogFollower(_dir);
        var identity = follower.Poll();

        Assert.Equal(log, follower.CurrentLogPath);
        Assert.Equal(42, identity.UserId);
        Assert.Equal(1818, identity.PlaceId);
        Assert.Equal("job-123", identity.JobId);
        Assert.True(identity.IsInServer);
        Assert.False(identity.IsDisconnected);

        // First half of a line is buffered, not parsed as a broken line.
        const string disconnect = "2026-12-31T12:00:20.000Z,20.0,ABCD,6,Info Client:Disconnect reason";
        File.AppendAllText(log, disconnect[..20]);
        identity = follower.Poll();
        Assert.False(identity.IsDisconnected);
        Assert.Null(identity.LastDisconnectUnixMs);

        // The rest completes the buffered line.
        File.AppendAllText(log, disconnect[20..] + "\n");
        identity = follower.Poll();
        Assert.True(identity.IsDisconnected);
        Assert.False(identity.IsInServer);
        Assert.Equal(1818, identity.PlaceId);
        Assert.Equal("job-123", identity.JobId);
        Assert.NotNull(identity.LastDisconnectUnixMs);
    }

    [Fact]
    public void Teleport_grace_keeps_a_fresh_join_connected_after_an_old_disconnect()
    {
        var identity = new RobloxLogIdentity();
        identity.Absorb(
            "2026-12-31T12:00:00.000Z,0.0,ABCD,6,Info ! Joining game 'job-1' place 1818 at x\n" +
            "2026-12-31T12:00:02.000Z,2.0,ABCD,6,Info Client:Disconnect old server\n");

        Assert.False(identity.IsDisconnected);
        Assert.True(identity.IsInServer);

        identity.AbsorbLine("2026-12-31T12:00:20.000Z,20.0,ABCD,6,Info Client:Disconnect later\n");
        Assert.True(identity.IsDisconnected);
        Assert.False(identity.IsInServer);
    }

    [Fact]
    public void Follower_switches_to_a_newer_log_and_resets_identity()
    {
        string older = Path.Combine(_dir, "20261231T120000Z_Player_OLD_last.log");
        string newer = Path.Combine(_dir, "20261231T121000Z_Player_NEW_last.log");
        File.WriteAllText(older, JoinLines(1818, "old-job", 42));
        File.WriteAllText(newer, JoinLines(2020, "new-job", 77, "2026-12-31T12:10:00.000Z"));

        var now = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(older, now.AddMinutes(-1));
        File.SetLastWriteTimeUtc(newer, now.AddMinutes(-10));

        var follower = new RobloxLogFollower(_dir);
        var identity = follower.Poll();
        Assert.Equal(older, follower.CurrentLogPath);
        Assert.Equal(1818, identity.PlaceId);
        Assert.Equal(42, identity.UserId);

        // The newer file starts being written: the follower switches and
        // seeds itself from the new file's tail.
        File.SetLastWriteTimeUtc(newer, now);
        File.SetLastWriteTimeUtc(older, now.AddMinutes(-10));
        identity = follower.Poll();
        Assert.Equal(newer, follower.CurrentLogPath);
        Assert.Equal(2020, identity.PlaceId);
        Assert.Equal("new-job", identity.JobId);
        Assert.Equal(77, identity.UserId);
        Assert.False(identity.IsDisconnected);
        Assert.Null(identity.LastDisconnectUnixMs);
    }

    [Fact]
    public void Missing_or_future_only_logs_return_an_empty_identity()
    {
        var follower = new RobloxLogFollower(Path.Combine(_dir, "does-not-exist"));
        var identity = follower.Poll();
        Assert.Null(identity.PlaceId);
        Assert.Equal("", identity.JobId);
        Assert.False(identity.IsInServer);

        string crash = Path.Combine(_dir, "20261231T120000Z_CrashHandler_last.log");
        File.WriteAllText(crash, "irrelevant\n");
        var dirOnlyCrash = new RobloxLogFollower(_dir);
        Assert.Null(dirOnlyCrash.Poll().PlaceId);
        Assert.Equal("", dirOnlyCrash.CurrentLogPath);
    }
}
