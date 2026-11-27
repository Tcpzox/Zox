using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Zox.Core.Logging;
using Zox.Core.Storage;

namespace Zox.Core.Injection;

/// <summary>
/// Manages the Roblox FPS cap by reading/writing GlobalBasicSettings_13.xml.
///
/// Roblox reads <int name="FramerateCap"> from this file on startup and
/// watches it for changes. This replaces the deprecated FastFlag approach.
///
/// Ported from Voidstrap's RobloxFpsCap (MIT, KloBraticc/Voidstrap).
/// </summary>
public static class FpsCapManager
{
    private static readonly Regex CapRegex = new(
        @"<int name=""FramerateCap"">\s*(-?\d+)\s*</int>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private static readonly object _lock = new();
    private static FileSystemWatcher? _watcher;
    private static Timer? _pollTimer;
    private static DateTime _lastWriteUtc;
    private static volatile int _currentCap = 0;
    private static bool _started;
    private static EventSink? _log;

    /// <summary>Current cap value (0 = uncapped/not set).</summary>
    public static int CurrentCap => _currentCap;

    /// <summary>True when the cap is effectively unlimited (0 or >= 1000).</summary>
    public static bool IsUnlimited
    {
        get
        {
            int c = _currentCap;
            return c <= 0 || c >= 1000;
        }
    }

    /// <summary>
    /// Path to the Roblox settings file. Matches Voidstrap's resolution logic:
    /// %LOCALAPPDATA%\Roblox\GlobalBasicSettings_13.xml on Windows.
    /// </summary>
    public static string SettingsFilePath
    {
        get
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "Roblox", "GlobalBasicSettings_13.xml");
        }
    }

    /// <summary>
    /// Start watching the settings file for changes. Idempotent.
    /// </summary>
    /// <param name="log">Logger for diagnostics. Optional but recommended.</param>
    public static void Start(EventSink? log = null)
    {
        lock (_lock)
        {
            _log = log;
            if (_started)
                return;
            _started = true;

            Reload();

            // Poll every 5s as fallback (matches Voidstrap)
            _pollTimer = new Timer(OnPoll, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));

            // Watch for file changes
            try
            {
                string? dir = Path.GetDirectoryName(SettingsFilePath);
                if (dir != null && Directory.Exists(dir))
                {
                    _watcher = new FileSystemWatcher(dir, "GlobalBasicSettings_13.xml")
                    {
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                        EnableRaisingEvents = true
                    };
                    _watcher.Changed += OnFileChanged;
                    _watcher.Created += OnFileChanged;
                    _watcher.Renamed += OnFileRenamed;
                    _watcher.Error += OnWatcherError;
                }
            }
            catch (Exception ex)
            {
                _log?.Warn($"FPS cap watcher failed to start: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Write the FPS cap to the settings file.
    /// Creates the file with minimal XML if it doesn't exist.
    /// </summary>
    /// <param name="cap">Target FPS. 0 or >= 1000 = uncapped.</param>
    /// <returns>True on success.</returns>
    public static bool WriteCap(int cap)
    {
        lock (_lock)
        {
            try
            {
                string path = SettingsFilePath;
                string? dir = Path.GetDirectoryName(path);
                if (dir != null && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                string xml;
                if (File.Exists(path))
                {
                    // Update existing file
                    string text = File.ReadAllText(path);
                    var match = CapRegex.Match(text);
                    if (match.Success)
                    {
                        xml = CapRegex.Replace(text, $"<int name=\"FramerateCap\"> {cap} </int>");
                    }
                    else
                    {
                        // No existing cap entry — insert BEFORE the closing
                        // tag. The old fallback appended after </settings>,
                        // which produces a second root element: not XML, and
                        // silently ignored by Roblox. Refuse instead.
                        int close = text.LastIndexOf("</settings>",
                            StringComparison.OrdinalIgnoreCase);
                        if (close < 0)
                        {
                            _log?.Error("FPS cap write failed: settings XML has no </settings> tag");
                            return false;
                        }
                        xml = text[..close]
                              + $"  <int name=\"FramerateCap\"> {cap} </int>\n"
                              + text[close..];
                    }
                }
                else
                {
                    // Create minimal settings file
                    xml = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
                          "<settings>\n" +
                          $"  <int name=\"FramerateCap\"> {cap} </int>\n" +
                          "</settings>";
                }

                // Atomic write
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, xml);
                File.Move(tmp, path, overwrite: true);

                _currentCap = cap;
                _lastWriteUtc = File.GetLastWriteTimeUtc(path);
                _log?.Ok($"FPS cap written: {Describe(cap)}");
                return true;
            }
            catch (Exception ex)
            {
                _log?.Error($"FPS cap write failed: {ex.Message}");
                return false;
            }
        }
    }

    /// <summary>Apply the user's FPS cap setting if enabled.</summary>
    public static void ApplyIfEnabled(ZoxSettings settings)
    {
        if (settings.FpsUncapEnabled)
            WriteCap(settings.FpsUncapTarget);
    }

    /// <summary>Reload the cap from disk.</summary>
    public static void Reload()
    {
        try
        {
            string path = SettingsFilePath;
            if (!File.Exists(path))
            {
                _currentCap = 0;
                return;
            }

            _lastWriteUtc = File.GetLastWriteTimeUtc(path);
            string text = File.ReadAllText(path);
            var match = CapRegex.Match(text);
            if (match.Success && int.TryParse(match.Groups[1].Value, out int v))
            {
                _currentCap = v;
            }
        }
        catch
        {
            _currentCap = 0;
        }
    }

    /// <summary>Stop watching and release resources.</summary>
    public static void Shutdown()
    {
        lock (_lock)
        {
            try
            {
                _watcher?.Dispose();
                _watcher = null;
                _pollTimer?.Dispose();
                _pollTimer = null;
            }
            catch { }
            _started = false;
        }
    }

    private static void OnFileChanged(object? sender, FileSystemEventArgs e)
    {
        // Debounce: wait 250ms for the write to settle
        Task.Delay(250).ContinueWith(_ => Reload());
    }

    private static void OnFileRenamed(object? sender, RenamedEventArgs e)
    {
        Task.Delay(250).ContinueWith(_ => Reload());
    }

    private static void OnWatcherError(object? sender, ErrorEventArgs e)
    {
        _log?.Warn($"FPS cap watcher error: {e.GetException().Message}");
    }

    private static void OnPoll(object? state)
    {
        try
        {
            string path = SettingsFilePath;
            if (File.Exists(path) && File.GetLastWriteTimeUtc(path) != _lastWriteUtc)
                Reload();
        }
        catch { }
    }

    /// <summary>Human-readable description of a cap value.</summary>
    public static string Describe(int cap)
    {
        if (cap <= 0)
            return "not set (uncapped)";
        if (cap >= 1000)
            return $"{cap} (unlimited)";
        return cap.ToString();
    }
}