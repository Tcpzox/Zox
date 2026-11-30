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
/// Discovers Roblox installations under %LOCALAPPDATA%.
///
/// An install is recognised by the shape of its version folder, not by the
/// name of the launcher that put it there:
///
///   &lt;root&gt;\Versions\&lt;version-guid&gt;\RobloxPlayerBeta.exe
///   &lt;root&gt;\RblxVersions\&lt;version-guid&gt;\RobloxPlayerBeta.exe
///   &lt;root&gt;\Library\Versions\&lt;version-guid&gt;\RobloxPlayerBeta.exe
///
/// The official client is the first shape under "Roblox"; any other root
/// folder using one of the shapes is a client managed by something else, and
/// Zox finds it without knowing who manages it. The install id is the root
/// folder's own name in lower case — stable across runs, so a saved choice
/// keeps resolving — and the display name is that folder's name as it is on
/// disk. A layout that does not match simply is not a candidate; nothing here
/// throws, and no launcher has to be listed by name to be supported.
/// </summary>
public sealed class BootstrapperScanner
{
    public const string ExecutableName = "RobloxPlayerBeta.exe";

    private const string OfficialRoot = "Roblox";

    /// <summary>Relative paths, from a root folder, to a folder of version GUIDs.</summary>
    private static readonly string[][] VersionFolderShapes =
    [
        ["Versions"],
        ["RblxVersions"],
        ["Library", "Versions"],
    ];

    private const string OfficialId = "roblox";
    private const string OfficialDisplayName = "Roblox (official)";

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

        // The official client first: it is the one the Launch button should
        // mean when the user has never chosen.
        string official = Path.Combine(_localAppData, OfficialRoot);
        found.AddRange(ScanRoot(official, OfficialId, OfficialDisplayName));

        foreach (string root in SafeEnumerateDirectories(_localAppData)
                     .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            string name = Path.GetFileName(root);
            if (name.Length == 0)
                continue;

            // Already covered above, with its official display name.
            if (string.Equals(name, OfficialRoot, StringComparison.OrdinalIgnoreCase))
                continue;

            found.AddRange(ScanRoot(root, name.ToLowerInvariant(), $"{name} (Roblox)"));
        }

        return found;
    }

    private IEnumerable<RobloxInstall> ScanRoot(string root, string id, string displayName)
    {
        if (!Directory.Exists(root))
            yield break;

        foreach (string[] shape in VersionFolderShapes)
        {
            string versionsDir = Path.Combine(root, Path.Combine(shape));
            if (!Directory.Exists(versionsDir))
                continue;

            foreach (RobloxInstall install in ScanVersionsDir(id, displayName, versionsDir))
                yield return install;
        }
    }

    private IEnumerable<RobloxInstall> ScanVersionsDir(string id, string displayName, string versionsDir)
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
                id,
                displayName,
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