using System.Collections.Concurrent;
using Zox.Core.Deployment;
using Zox.Core.Logging;
using Xunit;
using Xunit.Abstractions;

namespace Zox.Core.Tests;

/// <summary>
/// LIVE end-to-end install: the first real exercise of the Phase 4 deployment
/// code. Downloads every package from Roblox's CDN and extracts it, then
/// checks the RESULT against PackageMap.
///
/// SAFETY: installs into a throwaway temp root, never %LOCALAPPDATA%\Roblox and
/// never your real Roblox install. WebView2 is present on this machine so the
/// conditional installer is a no-op — if it ever isn't, this test would try to
/// install a runtime, so it asserts that precondition instead of assuming it.
///
/// Skipped unless ZOX_LIVE_ROBLOX=1. Downloads ~250 MB.
///
/// Run:  ZOX_LIVE_ROBLOX=1 dotnet test --filter "FullyQualifiedName~LiveInstall"
/// </summary>
public sealed class LiveInstallTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    private readonly string _root = Path.Combine(Path.GetTempPath(),
        "zox-install-" + Guid.NewGuid());

    public LiveInstallTests(ITestOutputHelper output) => _out = output;

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (Exception)
        {
            // a locked file just leaves a temp dir behind; not worth failing on
        }
        GC.SuppressFinalize(this);
    }

    [LiveFact]
    public async Task Full_install_produces_the_expected_tree()
    {
        // Guard the one side effect we cannot undo: if WebView2 were missing,
        // InstallAsync would launch a system-wide runtime installer.
        Assert.True(RobloxInstaller.IsWebView2Installed(),
            "WebView2 absent — refusing to run, the install would try to install it");

        var log = new EventSink(historyCapacity: 200);
        using var http = new HttpClient();

        var cdn = new CdnClient(http)
        {
            Timeout = TimeSpan.FromMinutes(10),      // 135 MB package on a cold link
        };
        var versions = new VersionCheck(http);
        var registration = new RecordingRegistration();
        var installer = new RobloxInstaller(cdn, versions, log)
        {
            RobloxRoot = _root,
            // never point the live machine's protocol handlers at a temp tree
            Registration = registration,
        };

        var latest = await installer.LatestVersionAsync();
        _out.WriteLine($"latest version = {latest.VersionGuid}");
        _out.WriteLine($"install root    = {_root}");
        _out.WriteLine("(your real Roblox install is NOT touched)");

        var completed = new ConcurrentBag<string>();
        var progress = new Progress<CdnProgress>(p =>
        {
            if (p.Fraction >= 1.0)
                completed.Add(p.PackageName);
        });

        var result = await installer.InstallAsync(latest.VersionGuid, progress,
                                                  cleanOldVersions: false);

        _out.WriteLine($"installed={result.PackagesInstalled} " +
                       $"skipped={result.PackagesSkipped} " +
                       $"bytes={result.BytesDownloaded:N0} " +
                       $"webview2={result.WebView2Installed}");
        _out.WriteLine("extracted: " + string.Join(", ", completed.Order()));

        string versionDir = installer.VersionDirectory(latest.VersionGuid);

        // --- the executable must exist ---------------------------------
        Assert.True(File.Exists(installer.ExecutablePath(latest.VersionGuid)),
            $"RobloxPlayerBeta.exe missing from {versionDir}");

        // --- PackageMap must match reality ------------------------------
        // These are the exact paths derived from a real install.
        // If a package stops landing where PackageMap says, this fails.
        string[] expected =
        [
            "RobloxPlayerBeta.exe",
            "RobloxPlayerBeta.dll",
            "AppSettings.xml",
            "RobloxCrashHandler.exe",
            "WebView2Loader.dll",
            "content/avatar",
            "content/configs",
            "content/fonts",
            "content/models",
            "content/sky",
            "content/sounds",
            "content/textures",
            "PlatformContent/pc/fonts",
            "PlatformContent/pc/terrain",
            "PlatformContent/pc/shared_compression_dictionaries",
            "ExtraContent/places",
            "ExtraContent/LuaPackages",
            "ExtraContent/translations",
            "ExtraContent/models",
            "ExtraContent/textures",
            "shaders",
            "ssl",
            "ssl/cacert.pem",
        ];

        var missing = new List<string>();
        foreach (string relative in expected)
        {
            if (!File.Exists(Path.Combine(versionDir, relative))
                && !Directory.Exists(Path.Combine(versionDir, relative)))
                missing.Add(relative);
        }

        foreach (var m in missing)
            _out.WriteLine($"  MISSING: {m}");

        Assert.True(missing.Count == 0,
            $"{missing.Count} expected path(s) missing — PackageMap disagrees with " +
            "what the packages actually contain");

        // --- things that must NOT be extracted --------------------------
        Assert.False(Directory.Exists(Path.Combine(versionDir, "WebView2RuntimeInstaller")),
            "WebView2RuntimeInstaller should only be extracted when the runtime is missing");
        Assert.NotNull(PackageMap.SkipReason("WebView2RuntimeInstaller.zip"));
        Assert.NotNull(PackageMap.SkipReason("RobloxPlayerInstaller.exe"));

        // RobloxPlayerInstaller.exe is not a zip and must never be extracted
        Assert.False(File.Exists(Path.Combine(versionDir, "RobloxPlayerInstaller.exe")));

        // --- both texture packages share one directory --------------------
        Assert.Equal(PackageMap.DirectoryFor("content-textures2.zip"),
                     PackageMap.DirectoryFor("content-textures3.zip"));

        Assert.Equal(RobloxInstaller.AppSettingsXml,
            await File.ReadAllTextAsync(installer.AppSettingsPath(latest.VersionGuid)));
        var call = Assert.Single(registration.Calls);
        Assert.Equal(latest.VersionGuid, call.Guid);
        Assert.Equal(versionDir, call.Directory);

        _out.WriteLine($"OK — {expected.Length} expected paths present, tree matches PackageMap");
    }

    private sealed class RecordingRegistration : IRobloxRegistration
    {
        public List<(string Guid, string Directory)> Calls { get; } = [];

        public void Register(string versionGuid, string versionDirectory) =>
            Calls.Add((versionGuid, versionDirectory));
    }

    [LiveFact]
    public async Task Manifest_and_package_urls_are_reachable()
    {
        // Cheaper half of the above: proves the endpoints and URL scheme without
        // pulling 250 MB. Uses the smallest package in the manifest.
        using var http = new HttpClient();
        var cdn = new CdnClient(http) { Timeout = TimeSpan.FromMinutes(5) };

        var guid = (await new VersionCheck(http).GetLatestAsync()).VersionGuid;
        var manifest = await cdn.FetchManifestAsync(guid);

        Assert.NotEmpty(manifest);
        _out.WriteLine($"manifest has {manifest.Count} packages, " +
                       $"total packed {PackageManifest.TotalPackedSize(manifest):N0} bytes");

        var smallest = manifest.OrderBy(p => p.PackedSize).First();
        _out.WriteLine($"smallest = {smallest.Name} ({smallest.PackedSize:N0} bytes)");

        string dest = Path.Combine(_root, "downloads", smallest.Signature);
        bool ok = await cdn.DownloadPackageAsync(
            smallest,
            guid,                            // URL is {guid}-{packageName}
            dest);

        Assert.True(ok);
        _out.WriteLine($"downloaded + MD5-verified {smallest.Name}");
    }
}