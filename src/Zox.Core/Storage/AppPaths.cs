namespace Zox.Core.Storage;

/// <summary>
/// Central knowledge of the on-disk layout. Everything under
/// %LOCALAPPDATA%\Zox. Root is injectable so unit tests can use a temp dir.
/// </summary>
public sealed class AppPaths
{
    private string? _rootOverride;

    public static AppPaths Instance { get; } = new();

    /// <summary>Data root. Overridable for tests; the real app never sets it.</summary>
    public string Root
    {
        get
        {
            if (_rootOverride is not null)
                return _rootOverride;
            string localAppData = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);
            // GetFolderPath can return "" in odd environments — fall back hard.
            if (string.IsNullOrWhiteSpace(localAppData))
                localAppData = AppContext.BaseDirectory;
            return Path.Combine(localAppData, "Zox");
        }
    }

    public string SettingsFile => Path.Combine(Root, "settings.json");
    public string FlagsFile => Path.Combine(Root, "flags.json");
    public string OverridesFile => Path.Combine(Root, "overrides.json");
    public string PresetsDir => Path.Combine(Root, "presets");
    public string CacheDir => Path.Combine(Root, "cache");
    public string OffsetCacheFile => Path.Combine(CacheDir, "offset_cache.json");
    public string OfficialFlagsFile => Path.Combine(CacheDir, "official_flags.json");
    public string LogsDir => Path.Combine(Root, "logs");

    /// <summary>Ensure every directory we touch exists. Cheap; call before I/O.</summary>
    public void EnsureDirectories()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(PresetsDir);
        Directory.CreateDirectory(CacheDir);
        Directory.CreateDirectory(LogsDir);
    }

    /// <summary>Test-only: point all paths at a scratch directory.</summary>
    internal void SetRootForTests(string path)
    {
        _rootOverride = path;
    }
}
