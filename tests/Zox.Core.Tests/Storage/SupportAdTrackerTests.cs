using Zox.Core.Storage;
using Xunit;

namespace Zox.Core.Tests;

public class SupportAdTrackerTests : IDisposable
{
    private readonly string _dir;
    private readonly string _path;
    private DateTimeOffset _now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

    public SupportAdTrackerTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "zox-ad-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "support-ad.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private SupportAdTracker NewTracker() => new(_path, () => _now);

    [Fact]
    public void Url_is_the_requested_support_link_and_cooldown_is_24_hours()
    {
        Assert.Equal("https://shrinkme.click/zoxad", SupportAd.Url);
        Assert.Equal(TimeSpan.FromHours(24), SupportAd.Cooldown);
    }

    [Fact]
    public void Fresh_tracker_allows_a_click_and_starts_a_24h_timer()
    {
        var t = NewTracker();
        Assert.True(t.CanClick);
        Assert.Equal(TimeSpan.Zero, t.Remaining);
        Assert.Null(t.NextAvailableUtc);

        Assert.True(t.TryRecordClick(out TimeSpan remaining));
        Assert.Equal(TimeSpan.FromHours(24), remaining);
        Assert.False(t.CanClick);
        Assert.Equal(TimeSpan.FromHours(24), t.Remaining);
        Assert.Equal(SupportAd.Cooldown, t.Remaining);
    }

    [Fact]
    public void Second_click_during_cooldown_is_refused_and_leaves_the_deadline_alone()
    {
        var t = NewTracker();
        Assert.True(t.TryRecordClick(out _));
        DateTimeOffset firstDeadline = t.NextAvailableUtc!.Value;

        _now = _now.AddHours(3);
        Assert.False(t.TryRecordClick(out TimeSpan remaining));
        Assert.Equal(TimeSpan.FromHours(21), remaining);
        Assert.Equal(firstDeadline, t.NextAvailableUtc);
    }

    [Fact]
    public void Timer_expires_after_exactly_24_hours()
    {
        var t = NewTracker();
        Assert.True(t.TryRecordClick(out _));

        _now = _now.AddHours(23).AddMinutes(59).AddSeconds(59);
        Assert.False(t.CanClick);
        Assert.Equal(TimeSpan.FromSeconds(1), t.Remaining);

        _now = _now.AddSeconds(1);
        Assert.True(t.CanClick);
        Assert.Equal(TimeSpan.Zero, t.Remaining);
        Assert.True(t.TryRecordClick(out _));
    }

    [Fact]
    public void Click_time_persists_across_instances_and_reload()
    {
        var first = NewTracker();
        Assert.True(first.TryRecordClick(out _));

        _now = _now.AddHours(5);
        var second = NewTracker();
        Assert.False(second.CanClick);
        Assert.Equal(TimeSpan.FromHours(19), second.Remaining);

        // A third instance (the hub's Donate button) records a later click;
        // the second sees it after Reload.
        _now = _now.AddHours(20);
        Assert.True(second.CanClick);
        Assert.True(new SupportAdTracker(_path, () => _now).TryRecordClick(out _));
        _now = _now.AddHours(1);
        second.Reload();
        Assert.Equal(TimeSpan.FromHours(23), second.Remaining);
    }

    [Fact]
    public void Clock_rolling_backwards_caps_the_timer_at_24_hours()
    {
        var t = NewTracker();
        Assert.True(t.TryRecordClick(out _));

        _now = _now.AddDays(-3);
        Assert.Equal(SupportAd.Cooldown, t.Remaining);
        Assert.False(t.CanClick);
    }

    [Fact]
    public void Corrupt_state_file_means_no_click_recorded()
    {
        File.WriteAllText(_path, "{ not json");
        var t = NewTracker();
        Assert.True(t.CanClick);
        Assert.Equal(TimeSpan.Zero, t.Remaining);
    }

    [Theory]
    [InlineData(24 * 3600, "24:00:00")]
    [InlineData(3600 + 61, "01:01:01")]
    [InlineData(59, "00:00:59")]
    [InlineData(1, "00:00:01")]
    [InlineData(0, "00:00:00")]
    [InlineData(-5, "00:00:00")]
    public void FormatCountdown_renders_HH_MM_SS(int seconds, string expected)
    {
        Assert.Equal(expected, SupportAdTracker.FormatCountdown(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void Fractional_seconds_round_up_so_the_label_never_shows_zero_early()
    {
        Assert.Equal("00:00:01", SupportAdTracker.FormatCountdown(TimeSpan.FromMilliseconds(200)));
    }
}
