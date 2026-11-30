using System.Globalization;
using System.Text.Json;
using Zox.Core.Storage;

namespace Zox.Core.Presence;

/// <summary>
/// Roblox play time, kept per calendar day in
/// <c>%LOCALAPPDATA%\Zox\playtime.json</c>.
///
/// Voidstrap derives this from Roblox's own join/leave log lines; Zox does not
/// parse Roblox logs, so it measures what it can actually see: how long the
/// RobloxPlayerBeta process was up while Zox was running. That misses a client
/// started while Zox was closed — and says so in the UI rather than pretending.
///
/// Day keys are local dates. A session that crosses midnight is credited to
/// the day it ended when the session closes; the per-minute presence refresh
/// keeps the displayed value current either way.
/// </summary>
public sealed class PlayTimeStore
{
    /// <summary>Keeps the file small; ~13 months of history is plenty.</summary>
    private const int MaxDays = 400;

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly object _gate = new();
    private readonly string _path;
    private Dictionary<string, double> _seconds = new(StringComparer.Ordinal);

    /// <param name="path">Explicit file for tests. Defaults to the real Zox data folder.</param>
    public PlayTimeStore(string? path = null)
    {
        _path = path ?? DefaultPath;
        Load();
    }

    public static string DefaultPath => Path.Combine(AppPaths.Instance.Root, "playtime.json");

    public TimeSpan Today
    {
        get
        {
            lock (_gate)
                return TimeSpan.FromSeconds(LookupLocked(KeyFor(DateTime.Now)));
        }
    }

    public TimeSpan Total
    {
        get
        {
            lock (_gate)
                return TimeSpan.FromSeconds(_seconds.Values.Sum());
        }
    }

    /// <summary>Add a finished (or in-progress) session. Saves immediately.</summary>
    public void Add(TimeSpan duration) => Add(duration, DateTime.Now);

    /// <summary>Add a duration to a specific local day. Exposed for tests.</summary>
    public void Add(TimeSpan duration, DateTime localDate)
    {
        if (duration <= TimeSpan.Zero)
            return;

        // A session that claims more than a day is a stuck stopwatch, not play
        // time; clamping keeps one bad clock change from poisoning the total.
        if (duration > TimeSpan.FromHours(24))
            duration = TimeSpan.FromHours(24);

        lock (_gate)
        {
            string key = KeyFor(localDate);
            _seconds[key] = LookupLocked(key) + duration.TotalSeconds;
            SaveLocked();
        }
    }

    private static string KeyFor(DateTime localDate) =>
        localDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private double LookupLocked(string key) =>
        _seconds.TryGetValue(key, out double value) && value > 0 ? value : 0;

    private void Load()
    {
        try
        {
            if (!File.Exists(_path))
                return;

            var loaded = JsonSerializer.Deserialize<Dictionary<string, double>>(
                File.ReadAllText(_path));
            if (loaded is null)
                return;

            // A corrupt or hand-edited file must not take the feature down:
            // keep only parsable days with a sane positive value.
            lock (_gate)
            {
                _seconds = loaded
                    .Where(pair => !string.IsNullOrWhiteSpace(pair.Key)
                                   && double.IsFinite(pair.Value)
                                   && pair.Value is > 0 and < 86_400 * 5)
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

                PruneLocked();
            }
        }
        catch (Exception)
        {
            lock (_gate)
                _seconds = new Dictionary<string, double>(StringComparer.Ordinal);
        }
    }

    private void SaveLocked()
    {
        try
        {
            PruneLocked();
            Directory.CreateDirectory(Path.GetDirectoryName(_path) ?? ".");
            string temporary = _path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(_seconds, JsonOpts));
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception)
        {
            // Losing a save costs history, not correctness; never throw at the
            // watcher that reports it.
        }
    }

    private void PruneLocked()
    {
        if (_seconds.Count <= MaxDays)
            return;

        foreach (string key in _seconds
                     .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                     .Take(_seconds.Count - MaxDays)
                     .Select(pair => pair.Key)
                     .ToList())
        {
            _seconds.Remove(key);
        }
    }
}
