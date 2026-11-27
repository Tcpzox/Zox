using System.Diagnostics;
using Zox.Core.Memory;

namespace Zox.Core.Launch;

/// <summary>One Roblox installation the launcher can start.</summary>
public sealed record RobloxInstall(
    string Id,               // stable key stored in settings.LaunchSource
    string DisplayName,
    string ExecutablePath,
    string? VersionGuid,
    bool IsRunning)
{
    /// <summary>Folder holding the executable — the install root for this version.</summary>
    public string InstallDirectory =>
        Path.GetDirectoryName(ExecutablePath) ?? ExecutablePath;
}

/// <summary>
/// Discovers Roblox installations across the official client and the
/// Bloxstrap-family launchers.
///
/// LAYOUTS — verified on this machine 2026-10-02 vs assumed from Bloxstrap:
///   roblox     %LOCALAPPDATA%\Roblox\Versions\&lt;guid&gt;\          ASSUMED
///   voidstrap  %LOCALAPPDATA%\Voidstrap\RblxVersions\&lt;guid&gt;\  VERIFIED (note:
///              "RblxVersions", NOT "Versions" — an earlier scan that assumed
///              "Versions" reported no Roblox installed, which was wrong)
///   bloxstrap  %LOCALAPPDATA%\Bloxstrap\Library\Versions\&lt;guid&gt;\  ASSUMED
///   frostap    %LOCALAPPDATA%\Frostap\Library\Versions\&lt;guid&gt;\    ASSUMED
///
/// The unverified entries are listed as candidates rather than asserted, and
/// a layout change degrades to "not found" instead of a crash. Re-derive them
/// from a real install if you have one.
/// </summary>
public sealed class BootstrapperScanner
{
    public const string ExecutableName = "RobloxPlayerBeta.exe";

    private sealed record KnownLayout(
        string Id, string DisplayName, string RootFolder, string[] VersionFolders);

    private static readonly KnownLayout[] Known =
    [
        new("roblox", "Roblox (official)", "Roblox", ["Versions"]),
        new("voidstrap", "Voidstrap", "Voidstrap", ["RblxVersions", "Versions"]),
        new("bloxstrap", "Bloxstrap", "Bloxstrap", ["Library\\Versions", "Versions"]),
        new("frostap", "Frostap", "Frostap", ["Library\\Versions", "Versions"]),
    ];

    private readonly string _localAppData;
    private readonly Func<string, uint> _findPid;

    /// <param name="localAppData">Root to scan. Defaults to the real
    /// %LOCALAPPDATA%; tests pass a temp tree.</param>
    /// <param name="findPid">Process lookup, injectable so tests don't depend
    /// on a running Roblox.</param>
    public BootstrapperScanner(
        string? localAppData = null,
        Func<string, uint>? findPid = null)
    {
        _localAppData = !string.IsNullOrWhiteSpace(localAppData)
            ? localAppData
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _findPid = findPid ?? ProcessLocator.FindPid;
    }

    /// <summary>
    /// All installs found, official first. Never throws: a missing or
    /// unreadable folder simply yields no install for that launcher.
    /// </summary>
    public IReadOnlyList<RobloxInstall> Scan()
    {
        var found = new List<RobloxInstall>();

        foreach (var layout in Known)
        {
            string root = Path.Combine(_localAppData, layout.RootFolder);
            if (!Directory.Exists(root))
                continue;

            foreach (var install in ScanLayout(layout, root))
                found.Add(install);
        }

        return found;
    }

    private IEnumerable<RobloxInstall> ScanLayout(KnownLayout layout, string root)
    {
        foreach (string relative in layout.VersionFolders)
        {
            string versionsDir = Path.Combine(root, relative);
            if (!Directory.Exists(versionsDir))
                continue;

            foreach (RobloxInstall install in ScanVersionsDir(layout, versionsDir))
                yield return install;
        }
    }

    private IEnumerable<RobloxInstall> ScanVersionsDir(KnownLayout layout, string versionsDir)
    {
        // Version folders are opaque GUIDs, so "newest" means most recently
        // written — which for an installer is the most recently installed one.
        var candidates = new List<(string Guid, string Exe, DateTime Touched)>();

        foreach (string dir in SafeEnumerateDirectories(versionsDir))
        {
            string exe = Path.Combine(dir, ExecutableName);
            if (!File.Exists(exe))
                continue;
            DateTime touched;
            try
            {
                touched = Directory.GetLastWriteTimeUtc(dir);
            }
            catch (Exception)
            {
                touched = DateTime.MinValue;
            }
            candidates.Add((Path.GetFileName(dir), exe, touched));
        }

        foreach (var c in candidates.OrderByDescending(c => c.Touched))
        {
            yield return new RobloxInstall(
                layout.Id,
                layout.DisplayName,
                c.Exe,
                LooksLikeGuid(c.Guid) ? c.Guid : null,
                IsRunning(c.Exe));
        }
    }

    /// <summary>
    /// Resolve the install the user selected, honouring settings.LaunchSource
    /// and a custom path. Falls back to the first available install so the
    /// Launch button is never dead just because settings point somewhere stale.
    /// </summary>
    public RobloxInstall? Resolve(string? launchSource, string? customPath = null)
    {
        var all = Scan();

        if (launchSource == "custom" && !string.IsNullOrWhiteSpace(customPath))
        {
            if (File.Exists(customPath))
            {
                return new RobloxInstall("custom", "Custom path", customPath,
                    VersionFromPath(customPath), IsRunning(customPath));
            }
        }
        else if (!string.IsNullOrWhiteSpace(launchSource))
        {
            var match = all.FirstOrDefault(i =>
                string.Equals(i.Id, launchSource, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                return match;
        }

        return all.FirstOrDefault();
    }

    /// <summary>True when Roblox is running right now (any install).</summary>
    public bool IsRobloxRunning() => _findPid(ProcessLocator.RobloxProcessName) != 0;

    private bool IsRunning(string executablePath)
    {
        uint pid = _findPid(ProcessLocator.RobloxProcessName);
        if (pid == 0)
            return false;

        // A PID alone doesn't say WHICH install is running. Compare the
        // process's image path so two installs don't both claim to be active.
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            string? actual = proc.MainModule?.FileName;
            return actual is not null &&
                   string.Equals(
                       Path.GetFullPath(actual),
                       Path.GetFullPath(executablePath),
                       StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            // access denied or the process died between the two calls
            return true;                 // it IS running, we just can't tell which
        }
    }

    private static string? VersionFromPath(string executablePath)
    {
        string? dir = Path.GetDirectoryName(executablePath);
        string name = dir is null ? "" : Path.GetFileName(dir);
        return LooksLikeGuid(name) ? name : null;
    }

    private static bool LooksLikeGuid(string name) =>
        !string.IsNullOrEmpty(name) && name.StartsWith("version-", StringComparison.OrdinalIgnoreCase);

    private static string[] SafeEnumerateDirectories(string path)
    {
        try
        {
            return Directory.GetDirectories(path);
        }
        catch (Exception)
        {
            return [];      // permissions/IO — treat as "nothing here"
        }
    }
}