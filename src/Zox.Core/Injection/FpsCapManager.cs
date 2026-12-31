using System.Globalization;
using System.IO;
using System.Text;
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
/// MIT-derived; see THIRD-PARTY-NOTICES.md.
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
    private static string? _pathOverride;

    /// <summary>Test-only: point reads and writes at a scratch file.</summary>
    internal static void SetPathForTests(string? path) => _pathOverride = path;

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
    /// Path to the Roblox settings file:
    /// %LOCALAPPDATA%\Roblox\GlobalBasicSettings_13.xml on Windows.
    /// </summary>
    public static string SettingsFilePath
    {
        get
        {
            if (_pathOverride is not null)
                return _pathOverride;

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

            // Poll every 5s as fallback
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
                    xml = ApplyCap(File.ReadAllText(path), cap);
                    if (xml is null)
                    {
                        _log?.Error("FPS cap write failed: settings XML has no </settings> tag");
                        return false;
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

                // Atomic write. Roblox (and crash recovery after it) can leave
                // GlobalBasicSettings_13.xml with the ReadOnly attribute set;
                // File.Move then throws UnauthorizedAccessException even though
                // the folder and the temp file are fully writable. Clear the
                // attribute on both sides of the swap, and drop a stale .tmp
                // left behind by an earlier failed write.
                string tmp = path + ".tmp";
                ClearReadOnly(tmp);
                if (File.Exists(tmp))
                    File.Delete(tmp);
                File.WriteAllText(tmp, xml);

                // Retry the swap briefly: Roblox rewrites this file itself and
                // can hold it for a few milliseconds at a time.
                Exception? last = null;
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    try
                    {
                        ClearReadOnly(path);
                        File.Move(tmp, path, overwrite: true);
                        last = null;
                        break;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        last = ex;
                        Thread.Sleep(60);
                    }
                }

                if (last is not null)
                    throw last;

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

    /// <summary>
    /// Put <paramref name="cap"/> into the settings XML. Keeps one entry when
    /// the file already has duplicates (older builds could add a second one),
    /// replaces every existing value, and inserts before &lt;/settings&gt; when
    /// none exists. Returns null when the XML has no closing settings tag.
    /// </summary>
    internal static string? ApplyCap(string text, int cap)
    {
        var matches = CapRegex.Matches(text);
        if (matches.Count > 0)
        {
            var builder = new StringBuilder(text.Length + 8);
            int last = 0;
            for (int index = 0; index < matches.Count; index++)
            {
                Match match = matches[index];
                builder.Append(text, last, match.Index - last);
                if (index == 0)
                    builder.Append($"<int name=\"FramerateCap\"> {cap} </int>");
                last = match.Index + match.Length;
            }
            builder.Append(text, last, text.Length - last);
            return builder.ToString();
        }

        int close = text.LastIndexOf("</settings>", StringComparison.OrdinalIgnoreCase);
        if (close < 0)
            return null;

        return text[..close]
               + $"  <int name=\"FramerateCap\"> {cap} </int>\n"
               + text[close..];
    }

    private static void ClearReadOnly(string path)
    {
        if (!File.Exists(path))
            return;

        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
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