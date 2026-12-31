namespace Zox.Core.Storage;

/// <summary>
/// Central knowledge of the on-disk layout. Everything Zox owns lives under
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
            string localAppData = LocalAppData;
            return Path.Combine(localAppData, "Zox");
        }
    }

    public string SettingsFile => Path.Combine(Root, "settings.json");
    public string FlagsFile => Path.Combine(Root, "flags.json");
    public string BlacklistFile => Path.Combine(Root, "blacklist.json");
    public string ListFixFile => Path.Combine(Root, "listfix.json");
    public string OverridesFile => Path.Combine(Root, "overrides.json");

    /// <summary>Unfair presets + per-place auto-apply bindings.</summary>
    public string UnfairPresetsFile => Path.Combine(Root, "unfair-presets.json");

    /// <summary>Quick Launch pinned places (<c>launch/favourites.json</c>).</summary>
    public string QuickLaunchDir => Path.Combine(Root, "launch");
    public string QuickLaunchFile => Path.Combine(QuickLaunchDir, "favourites.json");

    /// <summary>When the user last clicked the "Support with ad" link; used
    /// for the 24-hour timer on About and the hub's Donate button.</summary>
    public string SupportAdFile => Path.Combine(Root, "support-ad.json");
    public string PresetsDir => Path.Combine(Root, "presets");
    public string CacheDir => Path.Combine(Root, "cache");
    public string OffsetCacheFile => Path.Combine(CacheDir, "offset_cache.json");

    /// <summary>Struct offsets (camera/instance/primitive) for the last build
    /// they were dumped for — the table the aimbot and ESP read through.</summary>
    public string CheatOffsetCacheFile => Path.Combine(CacheDir, "cheat_offsets.json");
    public string OfficialFlagsFile => Path.Combine(CacheDir, "official_flags.json");

    /// <summary>Community identity (username + token). Local only, never synced.</summary>
    public string CommunityDir => Path.Combine(Root, "community");
    public string CommunityIdentityFile => Path.Combine(CommunityDir, "identity.json");
    /// <summary>Last good board list, shown when the board is offline.</summary>
    public string CommunityCacheFile => Path.Combine(CacheDir, "community.json");
    /// <summary>Multi-account manager: DPAPI-protected cookies and list.</summary>
    public string MultiDir => Path.Combine(Root, "multi");
    public string MultiAccountsFile => Path.Combine(MultiDir, "accounts.json");
    /// <summary>Native helpers extracted at runtime (the bundled WinDivert DLL/driver).</summary>
    public string NativeDir => Path.Combine(Root, "native");
    public string LogsDir => Path.Combine(Root, "logs");

    /// <summary>
    /// Roblox's own log folder: %LOCALAPPDATA%\Roblox\logs.
    ///
    /// This is not Zox's, and nothing here creates it. It exists because the
    /// cleaner prunes it by age the same way it prunes Zox's logs — that is
    /// the folder Roblox's own "clear logs" support writes to, and leaving it
    /// to grow forever is a slow disk leak nobody notices.
    /// </summary>
    public string RobloxLogsDir => Path.Combine(LocalAppData, "Roblox", "logs");

    /// <summary>
    /// The log file the running Zox is appending to right now.
    ///
    /// The cleaner must never delete this. It is dated, so once the date rolls
    /// over it stops being protected and becomes prunable like any other old
    /// log — but while it is today's file, deleting it would pull the ground
    /// out from under the logger that every page writes to.
    /// </summary>
    public string ActiveLogFile => Path.Combine(LogsDir, $"{DateTime.Now:yyyy-MM-dd}.log");

    private static string LocalAppData
    {
        get
        {
            string path = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);

            // GetFolderPath can return "" in odd environments — fall back hard.
            return string.IsNullOrWhiteSpace(path) ? AppContext.BaseDirectory : path;
        }
    }

    /// <summary>Ensure every directory we touch exists. Cheap; call before I/O.</summary>
    public void EnsureDirectories()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(PresetsDir);
        Directory.CreateDirectory(CacheDir);
        Directory.CreateDirectory(CommunityDir);
        Directory.CreateDirectory(MultiDir);
        Directory.CreateDirectory(QuickLaunchDir);
        Directory.CreateDirectory(NativeDir);
        Directory.CreateDirectory(LogsDir);
    }

    /// <summary>Test-only: point all paths at a scratch directory.</summary>
    internal void SetRootForTests(string path)
    {
        _rootOverride = path;
    }
}
