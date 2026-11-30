using Xunit;
using Zox.Core.Presence;

namespace Zox.Core.Tests;

public class PlayTimeStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(
        Path.GetTempPath(), "zox-playtime-" + Guid.NewGuid().ToString("n") + ".json");

    public void Dispose()
    {
        try
        {
            File.Delete(_path);
        }
        catch (Exception)
        {
            // temp cleanup is best-effort
        }
    }

    [Fact]
    public void Add_AccumulatesAndSurvivesAReload()
    {
        var store = new PlayTimeStore(_path);
        store.Add(TimeSpan.FromMinutes(10));
        store.Add(TimeSpan.FromMinutes(5));

        var reloaded = new PlayTimeStore(_path);

        Assert.Equal(TimeSpan.FromMinutes(15), reloaded.Today);
        Assert.Equal(TimeSpan.FromMinutes(15), reloaded.Total);
    }

    [Fact]
    public void Add_KeepsDaysApart()
    {
        var store = new PlayTimeStore(_path);
        DateTime today = DateTime.Now.Date;
        store.Add(TimeSpan.FromMinutes(30), today.AddDays(-2));
        store.Add(TimeSpan.FromMinutes(7), today);

        Assert.Equal(TimeSpan.FromMinutes(7), store.Today);
        Assert.Equal(TimeSpan.FromMinutes(37), store.Total);
    }

    [Fact]
    public void Add_IgnoresNonPositiveAndClampsAbsurdSessions()
    {
        var store = new PlayTimeStore(_path);
        store.Add(TimeSpan.Zero);
        store.Add(TimeSpan.FromMinutes(-4));
        store.Add(TimeSpan.FromDays(9));

        Assert.Equal(TimeSpan.FromHours(24), store.Today);
    }

    [Fact]
    public void CorruptFile_ReadsAsEmptyInsteadOfThrowing()
    {
        File.WriteAllText(_path, "{ not json at all");

        var store = new PlayTimeStore(_path);

        Assert.Equal(TimeSpan.Zero, store.Total);
        store.Add(TimeSpan.FromMinutes(1));
        Assert.Equal(TimeSpan.FromMinutes(1), new PlayTimeStore(_path).Today);
    }

    [Fact]
    public void MissingFolder_IsCreatedOnFirstSave()
    {
        string path = Path.Combine(
            Path.GetTempPath(), "zox-playtime-" + Guid.NewGuid().ToString("n"), "playtime.json");
        try
        {
            new PlayTimeStore(path).Add(TimeSpan.FromMinutes(3));
            Assert.True(File.Exists(path));
        }
        finally
        {
            try
            {
                Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
            }
            catch (Exception)
            {
                // best-effort
            }
        }
    }
}

public class DiscordActivityTests
{
    [Theory]
    [InlineData(0, 0, "0m")]
    [InlineData(0, 42, "42m")]
    [InlineData(3, 7, "3h 07m")]
    [InlineData(12, 0, "12h 00m")]
    public void Format_UsesMinutesAndHours(int hours, int minutes, string expected)
    {
        Assert.Equal(expected, DiscordActivityBuilder.Format(
            new TimeSpan(hours, minutes, 0)));
    }

    [Fact]
    public void Build_RunningSessionCarriesAnElapsedTimer()
    {
        var start = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);

        var activity = DiscordActivityBuilder.Build(
            robloxRunning: true, start, TimeSpan.FromMinutes(42));

        Assert.Equal("Playing Roblox", activity.Details);
        Assert.Contains("42m", activity.State);
        Assert.Equal(1_700_000_000, activity.StartedUnix);
    }

    [Fact]
    public void Build_IdleHasNoTimer()
    {
        var activity = DiscordActivityBuilder.Build(
            robloxRunning: false, DateTimeOffset.Now, TimeSpan.FromHours(2));

        Assert.Equal("In the Zox launcher", activity.Details);
        Assert.Contains("2h 00m", activity.State);
        Assert.Null(activity.StartedUnix);
    }
}
