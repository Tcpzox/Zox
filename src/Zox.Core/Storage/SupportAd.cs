using System.Text.Json;

namespace Zox.Core.Storage;

/// <summary>
/// The optional "Support with ad" destination. It is one click every 24 hours
/// so the countdown has an honest meaning: clicking again sooner does nothing.
/// </summary>
public static class SupportAd
{
    public const string Url = "https://shrinkme.click/zoxad";
    public static readonly TimeSpan Cooldown = TimeSpan.FromHours(24);
}

/// <summary>
/// Persists the last ad-support click time and answers how long remains before
/// the next one is allowed. Shared by the About page link and the hub's
/// Donate button, so whichever one is clicked starts the same 24-hour timer.
/// </summary>
public sealed class SupportAdTracker
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly string _path;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _gate = new();
    private DateTimeOffset? _lastClickUtc;

    public SupportAdTracker(string? path = null, Func<DateTimeOffset>? now = null)
    {
        _path = path ?? AppPaths.Instance.SupportAdFile;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        Load();
    }

    public DateTimeOffset? LastClickUtc
    {
        get { lock (_gate) return _lastClickUtc; }
    }

    /// <summary>Time left before another click is allowed; zero when ready.</summary>
    public TimeSpan Remaining
    {
        get
        {
            lock (_gate)
            {
                if (_lastClickUtc is not { } last)
                    return TimeSpan.Zero;
                TimeSpan left = last + SupportAd.Cooldown - _now();
                if (left <= TimeSpan.Zero)
                    return TimeSpan.Zero;
                // A clock rolled backwards must not stretch the timer past 24h.
                return left > SupportAd.Cooldown ? SupportAd.Cooldown : left;
            }
        }
    }

    public bool CanClick => Remaining <= TimeSpan.Zero;

    public DateTimeOffset? NextAvailableUtc
    {
        get
        {
            lock (_gate)
                return _lastClickUtc is { } last ? last + SupportAd.Cooldown : null;
        }
    }

    /// <summary>
    /// Record a click if the cooldown allows it. Returns false while cooling
    /// down, with the remaining time so the caller can show the timer.
    /// </summary>
    public bool TryRecordClick(out TimeSpan remaining)
    {
        lock (_gate)
        {
            TimeSpan left = RemainingLocked();
            if (left > TimeSpan.Zero)
            {
                remaining = left;
                return false;
            }

            _lastClickUtc = _now();
            SaveLocked();
            remaining = SupportAd.Cooldown;
            return true;
        }
    }

    /// <summary>Re-read the file in case the other window recorded a click.</summary>
    public void Reload()
    {
        lock (_gate)
            LoadLocked();
    }

    /// <summary>HH:MM:SS, hours counted in total (24:00:00 at the start).</summary>
    public static string FormatCountdown(TimeSpan left)
    {
        if (left < TimeSpan.Zero)
            left = TimeSpan.Zero;
        int totalSeconds = (int)Math.Ceiling(left.TotalSeconds);
        int hours = totalSeconds / 3600;
        int minutes = totalSeconds % 3600 / 60;
        int seconds = totalSeconds % 60;
        return $"{hours:00}:{minutes:00}:{seconds:00}";
    }

    private TimeSpan RemainingLocked()
    {
        if (_lastClickUtc is not { } last)
            return TimeSpan.Zero;
        TimeSpan left = last + SupportAd.Cooldown - _now();
        if (left <= TimeSpan.Zero)
            return TimeSpan.Zero;
        return left > SupportAd.Cooldown ? SupportAd.Cooldown : left;
    }

    private void Load()
    {
        lock (_gate)
            LoadLocked();
    }

    private void LoadLocked()
    {
        _lastClickUtc = null;
        try
        {
            if (!File.Exists(_path))
                return;
            string json = File.ReadAllText(_path);
            var state = JsonSerializer.Deserialize<State>(json, JsonOpts);
            if (state?.LastClickUtc is { } stamp)
                _lastClickUtc = stamp;
        }
        catch
        {
            // Corrupt or unreadable state means "no click recorded yet"; the
            // timer is a convenience, never a reason to break About.
            _lastClickUtc = null;
        }
    }

    private void SaveLocked()
    {
        try
        {
            string? dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(_path,
                JsonSerializer.Serialize(new State { LastClickUtc = _lastClickUtc }, JsonOpts));
        }
        catch
        {
            // In-memory cooldown still holds for this run if disk is unwritable.
        }
    }

    private sealed class State
    {
        public DateTimeOffset? LastClickUtc { get; set; }
    }
}
