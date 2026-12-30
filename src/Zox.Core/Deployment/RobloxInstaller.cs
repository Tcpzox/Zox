using System.Diagnostics;
using System.IO.Compression;
using System.Text;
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
/// Roblox install/update (MIT-derived; see THIRD-PARTY-NOTICES.md).
///
/// Layout (per the bootstrapper documentation):
///   %LOCALAPPDATA%\Roblox\Versions\&lt;guid&gt;\   installed versions
///   %LOCALAPPDATA%\Roblox\Downloads\              package cache, keyed by MD5
///
/// Both were CONFIRMED on a real install on 2026-10-02 (a managed one, whose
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
    /// launchers that manage their own copy use their own name — one on this
    /// machine uses "RblxVersions". The scanner sets this per detected install.
    /// </summary>
    public string VersionsDirName { get; init; } = "Versions";

    public string VersionsDir => Path.Combine(RobloxRoot, VersionsDirName);
    public string DownloadsDir => Path.Combine(RobloxRoot, "Downloads");

    public string VersionDirectory(string guid) => Path.Combine(VersionsDir, guid);
    public string ExecutableName => "RobloxPlayerBeta.exe";

    public string ExecutablePath(string guid) =>
        Path.Combine(VersionDirectory(guid), ExecutableName);

    /// <summary>
    /// The bootstrapper-written config the client resolves its content folder
    /// from. WITHOUT THIS FILE RobloxPlayerBeta.exe exits with code 1 before
    /// writing a log line or an event-log entry — it looks like Roblox is not
    /// installed at all. The official installer writes it next to the client;
    /// its exact bytes were captured from a real install on 2026-12-28.
    /// </summary>
    public const string AppSettingsFileName = "AppSettings.xml";

    public const string AppSettingsXml =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
        "<Settings>\n" +
        "\t<ContentFolder>content</ContentFolder>\n" +
        "\t<BaseUrl>http://www.roblox.com</BaseUrl>\n" +
        "</Settings>\n";

    public string AppSettingsPath(string guid) =>
        Path.Combine(VersionDirectory(guid), AppSettingsFileName);

    /// <summary>
    /// Writes the per-user Windows registration that points roblox:// and the
    /// shell at the installed version. Overridable so tests use a fake.
    /// </summary>
    public IRobloxRegistration Registration { get; init; } = new WindowsRobloxRegistration();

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
            if (IsInstalled(name))
                found.Add(name);
        }
        found.Sort(StringComparer.OrdinalIgnoreCase);
        return found;
    }

    /// <summary>
    /// True when this exact version is launchable: the executable AND the
    /// bootstrapper-written AppSettings.xml both exist. A folder with only
    /// the executable cannot start (the client exits with code 1), so it is
    /// not an install.
    /// </summary>
    public bool IsInstalled(string guid) =>
        File.Exists(ExecutablePath(guid)) && File.Exists(AppSettingsPath(guid));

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
    /// the packages that belong in an install, verify + extract them into a
    /// staging folder, finish the client (AppSettings.xml + executable check),
    /// promote it, register it, then clean up other versions.
    ///
    /// Staging matters: the download/extract runs outside Versions, so a
    /// failed or cancelled install never leaves a half-version folder that the
    /// scanner would pick as the newest install. Old versions are deleted only
    /// after the new one is verified launch-ready and registered.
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
        string stagingDir = Path.Combine(DownloadsDir,
            $"staging-{versionGuid}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);

        try
        {
            int installed = 0, skipped = 0;
            long bytes = 0;

            try
            {
                foreach (var package in manifest)
                {
                    ct.ThrowIfCancellationRequested();

                    // WebView2 is conditional and handled after the main loop.
                    if (package.Name == "WebView2RuntimeInstaller.zip")
                    {
                        skipped++;
                        continue;
                    }

                    // Not in the package map => skipped. See PackageMap.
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

                    string target = Path.Combine(stagingDir,
                        PackageMap.DirectoryFor(package.Name) ?? "");
                    ExtractVerified(cachePath, target, package.Name);

                    installed++;
                    _log?.Info($"roblox: extracted {package.Name}");
                }

                // The client exits with code 1 and no log when AppSettings.xml
                // is missing — the official bootstrapper writes it, Zox did not.
                File.WriteAllText(Path.Combine(stagingDir, AppSettingsFileName),
                    AppSettingsXml, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

                if (!File.Exists(Path.Combine(stagingDir, ExecutableName)))
                    throw new InvalidDataException(
                        $"roblox: {versionGuid} has no {ExecutableName} after extraction; " +
                        "existing versions were left untouched");

                bool webview = await EnsureWebView2Async(manifest, versionGuid, ct)
                    .ConfigureAwait(false);

                // Promote only after the staged tree is complete. If the same
                // GUID is already on disk (repairing an older broken install),
                // keep it as a backup until the new folder is in place.
                Promote(stagingDir, versionDir);

                Registration.Register(versionGuid, versionDir);

                if (cleanOldVersions)
                {
                    foreach (string dir in Directory.EnumerateDirectories(VersionsDir))
                    {
                        string old = Path.GetFileName(dir);
                        if (string.Equals(old, versionGuid, StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (TryDeleteDirectory(dir))
                            _log?.Info($"roblox: removed old version {old}");
                        else
                            _log?.Warn($"roblox: could not remove old version {old}");
                    }
                }

                var result = new InstallResult(versionGuid, installed, skipped, bytes, webview);
                _log?.Ok($"roblox: installed {versionGuid} ({installed} package(s), {bytes} bytes)");
                return result;
            }
            finally
            {
                if (Directory.Exists(stagingDir))
                    TryDeleteDirectory(stagingDir);
            }
        }
        catch (Exception ex)
        {
            _log?.Error($"roblox: install {versionGuid} failed — {ex.Message}");
            throw;
        }
    }

    /// <summary>
    /// Move the verified staging tree into Versions\&lt;guid&gt;. An existing
    /// folder for the same GUID is moved aside first and restored if the
    /// promotion fails, so a repair never destroys the previous tree on a
    /// failed move.
    /// </summary>
    private void Promote(string stagingDir, string versionDir)
    {
        string? backup = null;
        if (Directory.Exists(versionDir))
        {
            backup = Path.Combine(DownloadsDir, $"old-{Path.GetFileName(versionDir)}-{Guid.NewGuid():N}");
            Directory.Move(versionDir, backup);
        }

        try
        {
            Directory.Move(stagingDir, versionDir);
        }
        catch
        {
            if (backup is not null && !Directory.Exists(versionDir))
                Directory.Move(backup, versionDir);
            throw;
        }

        if (backup is not null)
            TryDeleteDirectory(backup);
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
    /// HARDENING: every entry path is validated before extraction.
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
    /// Checked via the EdgeUpdate client registry keys.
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

    private static bool TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}