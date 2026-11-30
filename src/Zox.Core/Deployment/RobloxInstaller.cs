using System.Diagnostics;
using System.IO.Compression;
using Microsoft.Win32;
using Zox.Core.Logging;

namespace Zox.Core.Deployment;

/// <summary>Outcome of a full install/update pass.</summary>
public sealed record InstallResult(
    string VersionGuid,
    int PackagesInstalled,
    int PackagesSkipped,
    long BytesDownloaded,
    bool WebView2Installed);

/// <summary>
/// Bloxstrap-style Roblox install/update, ported from Bloxstrap's
/// Bootstrapper.cs (MIT, Copyright MaximumADHD).
///
/// Layout (per the Bloxstrap wiki):
///   %LOCALAPPDATA%\Roblox\Versions\&lt;guid&gt;\   installed versions
///   %LOCALAPPDATA%\Roblox\Downloads\              package cache, keyed by MD5
///
/// Both were CONFIRMED on a real install on 2026-10-02 (Voidstrap, whose
/// version folder is "RblxVersions" rather than "Versions" — see
/// VersionsDirName). The Downloads cache really is keyed by MD5 signature.
///
/// Still NOT exercised end to end: no install has been run by this code. The
/// unit tests cover manifest parsing, URL construction, mirror fallback, MD5
/// rejection and extraction using a fake transport.
/// </summary>
public sealed class RobloxInstaller
{
    private readonly CdnClient _cdn;
    private readonly VersionCheck _versions;
    private readonly EventSink? _log;

    public RobloxInstaller(CdnClient cdn, VersionCheck versions, EventSink? log = null)
    {
        _cdn = cdn;
        _versions = versions;
        _log = log;
    }

    /// <summary>%LOCALAPPDATA%\Roblox (overridable for tests).</summary>
    public string RobloxRoot { get; init; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Roblox");

    /// <summary>
    /// Folder that holds version GUIDs. Stock Roblox uses "Versions", but the
    /// Bloxstrap family uses its own name — Voidstrap on this machine uses
    /// "RblxVersions". Phase 5's scanner sets this per detected launcher.
    /// </summary>
    public string VersionsDirName { get; init; } = "Versions";

    public string VersionsDir => Path.Combine(RobloxRoot, VersionsDirName);
    public string DownloadsDir => Path.Combine(RobloxRoot, "Downloads");

    public string VersionDirectory(string guid) => Path.Combine(VersionsDir, guid);
    public string ExecutableName => "RobloxPlayerBeta.exe";

    public string ExecutablePath(string guid) =>
        Path.Combine(VersionDirectory(guid), ExecutableName);

    // ------------------------------------------------------------ discovery

    /// <summary>Version GUIDs already on disk, newest folder name first-ish.</summary>
    public IReadOnlyList<string> InstalledVersions()
    {
        if (!Directory.Exists(VersionsDir))
            return [];
        var found = new List<string>();
        foreach (string dir in Directory.EnumerateDirectories(VersionsDir))
        {
            string name = Path.GetFileName(dir);
            if (File.Exists(ExecutablePath(name)))
                found.Add(name);
        }
        found.Sort(StringComparer.OrdinalIgnoreCase);
        return found;
    }

    /// <summary>True when this exact version is fully installed.</summary>
    public bool IsInstalled(string guid) => File.Exists(ExecutablePath(guid));

    /// <summary>The newest installed version GUID, or null when there is none.</summary>
    public string? LatestInstalledVersion() =>
        InstalledVersions().LastOrDefault();

    /// <summary>True when an install of the latest version is warranted.</summary>
    public async Task<bool> NeedsInstallAsync(CancellationToken ct = default)
    {
        ClientVersion latest = await _versions
            .GetLatestAsync(ct: ct).ConfigureAwait(false);
        return !IsInstalled(latest.VersionGuid);
    }

    // ------------------------------------------------------------ install

    /// <summary>
    /// Install (or reinstall) a specific version: fetch the manifest, download
    /// the packages that belong in an install, verify + extract them, then
    /// clean up other versions and handle WebView2.
    /// </summary>
    public async Task<InstallResult> InstallAsync(
        string versionGuid,
        IProgress<CdnProgress>? progress = null,
        bool cleanOldVersions = true,
        CancellationToken ct = default)
    {
        _log?.Info($"roblox: installing {versionGuid}");

        var manifest = await _cdn.FetchManifestAsync(versionGuid, ct: ct)
            .ConfigureAwait(false);
        _log?.Info($"roblox: manifest lists {manifest.Count} package(s)");

        Directory.CreateDirectory(DownloadsDir);
        string versionDir = VersionDirectory(versionGuid);
        Directory.CreateDirectory(versionDir);

        int installed = 0, skipped = 0;
        long bytes = 0;

        foreach (var package in manifest)
        {
            ct.ThrowIfCancellationRequested();

            // WebView2 is conditional and handled after the main loop.
            if (package.Name == "WebView2RuntimeInstaller.zip")
            {
                skipped++;
                continue;
            }

            // Not in the package map => Bloxstrap skips it too. See PackageMap.
            if (!PackageMap.ShouldExtract(package.Name))
            {
                string why = PackageMap.SkipReason(package.Name) ?? "not in package map";
                _log?.Debug($"roblox: skipping {package.Name} ({why})");
                skipped++;
                continue;
            }

            string cachePath = Path.Combine(DownloadsDir, package.CacheFileName);
            var perPackage = new Progress<CdnProgress>(p =>
                progress?.Report(new CdnProgress(p.PackageName, p.BytesRead, p.TotalBytes)));

            await _cdn.DownloadPackageAsync(package, versionGuid, cachePath, perPackage,
                stealFromDir: DownloadsDir, ct: ct).ConfigureAwait(false);

            bytes += package.PackedSize;

            string target = Path.Combine(versionDir,
                PackageMap.DirectoryFor(package.Name) ?? "");
            ExtractVerified(cachePath, target, package.Name);

            installed++;
            _log?.Info($"roblox: extracted {package.Name}");
        }

        bool webview = await EnsureWebView2Async(manifest, versionGuid, ct).ConfigureAwait(false);

        if (cleanOldVersions)
        {
            foreach (string old in InstalledVersions())
            {
                if (string.Equals(old, versionGuid, StringComparison.OrdinalIgnoreCase))
                    continue;
                TryDeleteDirectory(VersionDirectory(old));
                _log?.Info($"roblox: removed old version {old}");
            }
        }

        var result = new InstallResult(versionGuid, installed, skipped, bytes, webview);
        _log?.Ok($"roblox: installed {versionGuid} ({installed} package(s), {bytes} bytes)");
        return result;
    }

    /// <summary>Install whatever the CDN currently points at.</summary>
    public async Task<InstallResult> InstallLatestAsync(
        IProgress<CdnProgress>? progress = null,
        bool cleanOldVersions = true,
        CancellationToken ct = default)
    {
        ClientVersion latest = await LatestVersionAsync(ct).ConfigureAwait(false);
        return await InstallAsync(latest.VersionGuid, progress, cleanOldVersions, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Which deployment channel this installer tracks: "production" (default)
    /// or a named channel such as "zlive". It only changes which build the
    /// version endpoint names; package URLs stay root-addressed as before.
    /// </summary>
    public string Channel { get; set; } = DeploymentChannel.Production;

    /// <summary>Query the settings CDN for this channel's current version.</summary>
    public Task<ClientVersion> LatestVersionAsync(CancellationToken ct = default) =>
        _versions.GetLatestAsync(VersionCheck.UrlForChannel(Channel), ct);

    /// <summary>
    /// An installer that writes into the same folder tree as an already
    /// detected install, so a channel switch replaces the client the launcher
    /// actually resolves instead of creating a second, invisible copy.
    /// </summary>
    public static RobloxInstaller ForExistingInstall(
        CdnClient cdn, VersionCheck versions, Launch.RobloxInstall install, EventSink? log = null)
    {
        string installDir = install.InstallDirectory;
        string versionsDir = Path.GetDirectoryName(installDir) ?? installDir;
        string root = Path.GetDirectoryName(versionsDir) ?? versionsDir;

        return new RobloxInstaller(cdn, versions, log)
        {
            RobloxRoot = root,
            VersionsDirName = Path.GetFileName(versionsDir),
        };
    }

    // ------------------------------------------------------------ extract

    /// <summary>
    /// Extract a package zip into <paramref name="target"/>.
    ///
    /// HARDENING vs Bloxstrap: every entry path is validated before extraction.
    /// These zips come off the network, and an entry named "../../evil.dll"
    /// would otherwise let a compromised mirror write anywhere the user can.
    /// </summary>
    internal static void ExtractVerified(string zipPath, string target, string packageName)
    {
        Directory.CreateDirectory(target);
        string rootFull = Path.GetFullPath(target)
            .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            // Roblox packages use POSIX-style ABSOLUTE directory entries — the
            // real content-avatar.zip contains "/", "/abilities/", "/animations/"
            // and so on. On Windows a leading "\" is ROOTED, so Path.Combine()
            // silently discards the target and yields "\", which escapes the
            // install directory. Strip leading separators first, then validate.
            string entryPath = entry.FullName
                .Replace('/', Path.DirectorySeparatorChar)
                .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (entryPath.Length == 0)
                continue;                       // the bare "/" root marker

            string destination = Path.GetFullPath(Path.Combine(target, entryPath));

            if (!destination.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    $"{packageName}: entry '{entry.FullName}' escapes the target directory");

            if (entryPath.EndsWith(Path.DirectorySeparatorChar))
            {
                Directory.CreateDirectory(destination);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, overwrite: true);
        }
    }

    // ------------------------------------------------------------ WebView2

    /// <summary>
    /// True when the WebView2 Evergreen runtime is already installed.
    /// Checked via the EdgeUpdate client registry keys, same as Bloxstrap.
    /// </summary>
    public static bool IsWebView2Installed()
    {
        const string clientKey =
            @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        using var machine = Registry.LocalMachine.OpenSubKey(clientKey);
        if (machine?.GetValue("pv") is string pv && pv.Length > 0)
            return true;
        using var user = Registry.CurrentUser.OpenSubKey(clientKey);
        return user?.GetValue("pv") is string upv && upv.Length > 0;
    }

    /// <summary>
    /// Download + run the WebView2 runtime installer, but ONLY when the runtime
    /// is missing. The package contains an online installer which is run
    /// silently with "/silent /install".
    /// </summary>
    private async Task<bool> EnsureWebView2Async(
        IReadOnlyList<RobloxPackage> manifest, string versionGuid, CancellationToken ct)
    {
        if (IsWebView2Installed())
            return false;

        var package = PackageManifest.Find(manifest, "WebView2RuntimeInstaller.zip");
        if (package is null)
        {
            _log?.Warn("roblox: WebView2 missing but installer package not in manifest");
            return false;
        }

        string cachePath = Path.Combine(DownloadsDir, package.CacheFileName);
        await _cdn.DownloadPackageAsync(package, "", cachePath, progress: null, ct: ct)
            .ConfigureAwait(false);

        string staging = Path.Combine(DownloadsDir, "webview2");
        ExtractVerified(cachePath, staging, package.Name);

        string? installer = Directory.EnumerateFiles(staging, "MicrosoftEdgeWebview2Setup.exe",
            SearchOption.AllDirectories).FirstOrDefault();
        if (installer is null)
        {
            _log?.Warn("roblox: WebView2 installer executable not found in package");
            return false;
        }

        _log?.Info("roblox: installing WebView2 runtime (silent)");
        var psi = new ProcessStartInfo(installer, "/silent /install")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var proc = Process.Start(psi);
        proc?.WaitForExit();
        _log?.Info("roblox: WebView2 installer finished");
        return true;
    }

    // ------------------------------------------------------------ launch

    /// <summary>Start RobloxPlayerBeta.exe for a version. Default args "--app".</summary>
    public bool Launch(string versionGuid, string arguments = "--app")
    {
        string exe = ExecutablePath(versionGuid);
        if (!File.Exists(exe))
            throw new FileNotFoundException($"Roblox is not installed: {exe}", exe);

        Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = false });
        _log?.Info($"roblox: launched {versionGuid} ({arguments})");
        return true;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}