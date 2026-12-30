using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Zox.Core.Deployment;
using Xunit;

namespace Zox.Core.Tests;

public class VersionCheckTests
{
    /// <summary>Shape captured from the live endpoint 2026-10-02.</summary>
    private const string RealResponse = """
        {"version":"1.0.0.0","clientVersionUpload":"version-02c37bc51a384b8f",
         "bootstrapperVersion":"1.0.0.0"}
        """;

    private static (VersionCheck Check, FakeHttpHandler Handler, HttpClient Client)
        Build(string url, string body)
    {
        var handler = new FakeHttpHandler().When(url, FakeHttpHandler.Reply.Ok(body));
        var client = new HttpClient(handler);
        return (new VersionCheck(client), handler, client);
    }

    [Fact]
    public async Task GetLatestAsync_reads_the_guid_and_versions()
    {
        const string url = "https://clientsettingscdn.example/v2/client-version/WindowsPlayer";
        var (check, _, client) = Build(url, RealResponse);

        var latest = await check.GetLatestAsync(url);

        Assert.Equal("version-02c37bc51a384b8f", latest.VersionGuid);
        Assert.Equal("1.0.0.0", latest.BootstrapperVersion);
        client.Dispose();
    }

    [Fact]
    public async Task GetLatestAsync_throws_when_the_field_is_missing()
    {
        const string url = "https://clientsettingscdn.example/v2/client-version/WindowsPlayer";
        var (check, _, client) = Build(url, """{"version":"1.0.0.0"}""");

        await Assert.ThrowsAsync<InvalidDataException>(() => check.GetLatestAsync(url));
        client.Dispose();
    }

    [Fact]
    public async Task GetLatestAsync_throws_on_a_failed_response()
    {
        const string url = "https://clientsettingscdn.example/v2/client-version/WindowsPlayer";
        var (check, _, client) = Build(url, "nope");
        // a 200 that isn't JSON (captive portal / proxy) surfaces as InvalidDataException,
        // not a raw JsonException
        await Assert.ThrowsAsync<InvalidDataException>(() => check.GetLatestAsync(url));
        client.Dispose();
    }

    [Fact]
    public void NeedsUpdate_compares_guids_case_insensitively()
    {
        var check = new VersionCheck(new HttpClient());
        var latest = new ClientVersion { VersionGuid = "version-abc" };

        Assert.False(check.NeedsUpdate("version-abc", latest));
        Assert.False(check.NeedsUpdate("VERSION-ABC", latest));
        Assert.True(check.NeedsUpdate("version-old", latest));
        Assert.True(check.NeedsUpdate(null, latest));     // nothing installed
    }

    [Fact]
    public void DefaultUrl_is_the_endpoint_we_verified()
    {
        Assert.Equal(
            "https://clientsettingscdn.roblox.com/v2/client-version/WindowsPlayer",
            VersionCheck.DefaultUrl);
    }
}

public sealed class CdnClientTests : IDisposable
{
    private const string BaseOne = "https://one.example/";
    private const string BaseTwo = "https://two.example/";
    private static readonly string ManifestUrl1 = CdnClient.ManifestUrl(BaseOne, "version-abc");
    private static readonly string ManifestUrl2 = CdnClient.ManifestUrl(BaseTwo, "version-abc");
    private static readonly string[] BothBases = [BaseOne, BaseTwo];

    private readonly string _dir = Path.Combine(Path.GetTempPath(),
        "zox-cdn-" + Guid.NewGuid());

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static string Md5Of(string body) =>
        Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(body)))
            .ToLowerInvariant();

    private static (CdnClient Client, FakeHttpHandler Handler, HttpClient Http) Build(
        FakeHttpHandler handler)
    {
        var http = new HttpClient(handler);
        return (new CdnClient(http, (_, _) => Task.CompletedTask), handler, http);
    }

    // ------------------------------------------------------------- URLs

    [Fact]
    public void ManifestUrl_is_the_guid_prefixed_filename_at_the_root()
    {
        Assert.Equal(ManifestUrl1,
            CdnClient.ManifestUrl("https://one.example/", "version-abc"));
        Assert.Equal(ManifestUrl1,
            CdnClient.ManifestUrl("https://one.example", "version-abc"));  // no slash
    }

    [Fact]
    public void PackageUrl_is_guid_dash_filename_not_the_signature()
    {
        // Verified against the live CDN: /<signature> 403s, this form works.
        Assert.Equal("https://one.example/version-abc-RobloxApp.zip",
            CdnClient.PackageUrl("https://one.example/", "version-abc", "RobloxApp.zip"));
    }

    [Fact]
    public void DefaultBaseUrls_start_with_the_balanced_cdn()
    {
        Assert.Equal("https://setup.rbxcdn.com/", CdnClient.DefaultBaseUrls[0]);
        Assert.Contains(CdnClient.DefaultBaseUrls, u => u.Contains("setup-ak"));
        Assert.Contains(CdnClient.DefaultBaseUrls, u => u.Contains("s3.amazonaws.com"));
    }

    // ------------------------------------------------------------- manifest

    [Fact]
    public async Task FetchManifestAsync_uses_the_first_mirror_that_works()
    {
        var handler = new FakeHttpHandler()
            .When(ManifestUrl1, FakeHttpHandler.Reply.Ok("v0\nA.zip\naaa\n1\n2\n"));
        var (cdn, _, http) = Build(handler);

        var packages = await cdn.FetchManifestAsync("version-abc", BothBases);

        Assert.Single(packages);
        Assert.Equal("A.zip", packages[0].Name);
        Assert.Equal(1, handler.TotalRequests);
        http.Dispose();
    }

    [Fact]
    public async Task FetchManifestAsync_falls_through_to_the_next_mirror()
    {
        var handler = new FakeHttpHandler()
            .When(ManifestUrl2,
                FakeHttpHandler.Reply.Ok("v0\nA.zip\naaa\n1\n2\n"));
        var (cdn, _, http) = Build(handler);

        var packages = await cdn.FetchManifestAsync("version-abc", BothBases);

        Assert.Single(packages);
        Assert.Equal(2, handler.TotalRequests);       // first mirror 404'd
        http.Dispose();
    }

    [Fact]
    public async Task FetchManifestAsync_throws_when_every_mirror_fails()
    {
        var handler = new FakeHttpHandler();
        var (cdn, _, http) = Build(handler);

        await Assert.ThrowsAsync<System.Net.Http.HttpRequestException>(
            () => cdn.FetchManifestAsync("version-abc", BothBases));
        http.Dispose();
    }

    // ------------------------------------------------------------- packages

    [Fact]
    public async Task DownloadPackageAsync_verifies_md5_and_moves_into_place()
    {
        const string body = "pretend-zip-bytes";
        var package = new RobloxPackage("RobloxApp.zip", Md5Of(body), body.Length, 999);
        var handler = new FakeHttpHandler()
            .When("https://one.example/version-abc-RobloxApp.zip",
                  FakeHttpHandler.Reply.Ok(body));
        var (cdn, _, http) = Build(handler);
        string dest = Path.Combine(_dir, "cache", package.Signature);

        var progress = new List<CdnProgress>();
        var ok = await cdn.DownloadPackageAsync(package, "version-abc", dest,
            new Progress<CdnProgress>(p => progress.Add(p)),
            baseUrls: ["https://one.example/"]);

        Assert.True(ok);
        Assert.True(File.Exists(dest));
        Assert.False(File.Exists(dest + ".part"));        // temp cleaned up
        Assert.Equal(body, await File.ReadAllTextAsync(dest));
        Assert.Contains(progress, p => p.Fraction >= 1.0);
        http.Dispose();
    }

    [Fact]
    public async Task DownloadPackageAsync_reuses_a_cached_file_without_downloading()
    {
        const string body = "cached-content";
        var package = new RobloxPackage("RobloxApp.zip", Md5Of(body), body.Length, 999);
        var handler = new FakeHttpHandler();
        var (cdn, _, http) = Build(handler);

        string dest = Path.Combine(_dir, package.Signature);
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(dest, body);

        var ok = await cdn.DownloadPackageAsync(package, "version-abc", dest,
            progress: null, baseUrls: ["https://one.example/"]);

        Assert.True(ok);
        Assert.Equal(0, handler.TotalRequests);           // never hit the network
        http.Dispose();
    }

    [Fact]
    public async Task DownloadPackageAsync_copies_from_the_stock_bootstrapper_cache()
    {
        // the official Roblox bootstrapper caches packages keyed by MD5, so a
        // file it already fetched can be reused instead of re-downloading
        const string body = "already-on-disk";
        var package = new RobloxPackage("RobloxApp.zip", Md5Of(body), body.Length, 999);
        var handler = new FakeHttpHandler();
        var (cdn, _, http) = Build(handler);

        string donorDir = Path.Combine(_dir, "donor");
        Directory.CreateDirectory(donorDir);
        await File.WriteAllTextAsync(Path.Combine(donorDir, package.Signature), body);
        string dest = Path.Combine(_dir, "mine", package.Signature);

        var ok = await cdn.DownloadPackageAsync(package, "version-abc", dest,
            progress: null, stealFromDir: donorDir,
            baseUrls: ["https://one.example/"]);

        Assert.True(ok);
        Assert.Equal(body, await File.ReadAllTextAsync(dest));
        Assert.Equal(0, handler.TotalRequests);           // copied, not fetched
        http.Dispose();
    }

    [Fact]
    public async Task DownloadPackageAsync_redownloads_when_the_cache_is_corrupt()
    {
        const string body = "good-content";
        var package = new RobloxPackage("RobloxApp.zip", Md5Of(body), body.Length, 999);
        var handler = new FakeHttpHandler()
            .When("https://one.example/version-abc-RobloxApp.zip",
                  FakeHttpHandler.Reply.Ok(body));
        var (cdn, _, http) = Build(handler);

        string dest = Path.Combine(_dir, package.Signature);
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(dest, "corrupt");

        var ok = await cdn.DownloadPackageAsync(package, "version-abc", dest,
            progress: null, baseUrls: ["https://one.example/"]);

        Assert.True(ok);
        Assert.Equal(body, await File.ReadAllTextAsync(dest));
        http.Dispose();
    }

    [Fact]
    public async Task DownloadPackageAsync_rejects_a_body_whose_md5_does_not_match()
    {
        const string body = "tampered-by-a-mirror";
        var package = new RobloxPackage("RobloxApp.zip", Md5Of("the-real-thing"),
                                        body.Length, 999);
        var handler = new FakeHttpHandler()
            .When("https://one.example/version-abc-RobloxApp.zip",
                  FakeHttpHandler.Reply.Ok(body));
        var (cdn, _, http) = Build(handler);
        string dest = Path.Combine(_dir, package.Signature);

        await Assert.ThrowsAsync<System.Net.Http.HttpRequestException>(
            () => cdn.DownloadPackageAsync(package, "version-abc", dest, progress: null,
                                           baseUrls: ["https://one.example/"]));

        Assert.False(File.Exists(dest));      // never promoted into the cache
        Assert.False(File.Exists(dest + ".part"));
        http.Dispose();
    }

    [Fact]
    public async Task Md5FileAsync_returns_lowercase_hex()
    {
        string path = Path.Combine(_dir, "f.bin");
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(path, "abc");

        string md5 = await CdnClient.Md5FileAsync(path);

        Assert.Equal(32, md5.Length);
        Assert.Equal(md5.ToLowerInvariant(), md5);
        Assert.Equal("900150983cd24fb0d6963f7d28e17f72", md5);   // md5("abc")
    }
}

public class RobloxInstallerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(),
        "zox-inst-" + Guid.NewGuid());

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    private RobloxInstaller Installer()
    {
        var handler = new FakeHttpHandler();
        var http = new HttpClient(handler);
        return new RobloxInstaller(
            new CdnClient(http, (_, _) => Task.CompletedTask),
            new VersionCheck(http))
        {
            RobloxRoot = _dir,
        };
    }

    private void FakeInstalledVersion(string guid)
    {
        string dir = Path.Combine(_dir, "Versions", guid);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "RobloxPlayerBeta.exe"), "MZ");
        File.WriteAllText(Path.Combine(dir, RobloxInstaller.AppSettingsFileName),
            RobloxInstaller.AppSettingsXml);
    }

    private sealed class RecordingRegistration : IRobloxRegistration
    {
        public List<(string Guid, string Directory)> Calls { get; } = [];

        public void Register(string versionGuid, string versionDirectory) =>
            Calls.Add((versionGuid, versionDirectory));
    }

    private static byte[] BuildZipBytes(params (string Name, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = zip.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open());
                writer.Write(content);
            }
        }
        return ms.ToArray();
    }

    private static string ManifestFor(params (string Name, byte[] Bytes)[] packages)
    {
        var sb = new StringBuilder("v0\n");
        foreach (var (name, bytes) in packages)
        {
            string md5 = Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();
            sb.Append(name).Append('\n')
              .Append(md5).Append('\n')
              .Append(bytes.Length).Append('\n')
              .Append(bytes.Length).Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>InstallAsync against a fake CDN serving one RobloxApp.zip.</summary>
    private (RobloxInstaller Installer, RecordingRegistration Registration) WireInstaller(
        string guid, byte[] robloxAppZip)
    {
        const string cdn = "https://setup.rbxcdn.com/";
        var handler = new FakeHttpHandler()
            .When(CdnClient.ManifestUrl(cdn, guid),
                FakeHttpHandler.Reply.Ok(ManifestFor(("RobloxApp.zip", robloxAppZip))))
            .When(CdnClient.PackageUrl(cdn, guid, "RobloxApp.zip"),
                FakeHttpHandler.Reply.Bytes(robloxAppZip));
        var http = new HttpClient(handler);
        var registration = new RecordingRegistration();
        var installer = new RobloxInstaller(
            new CdnClient(http, (_, _) => Task.CompletedTask),
            new VersionCheck(http))
        {
            RobloxRoot = _dir,
            Registration = registration,
        };
        return (installer, registration);
    }

    // ------------------------------------------------------------- discovery

    [Fact]
    public void InstalledVersions_lists_only_folders_holding_the_executable()
    {
        FakeInstalledVersion("version-aaa");
        Directory.CreateDirectory(Path.Combine(_dir, "Versions", "version-empty"));

        var found = Installer().InstalledVersions();

        Assert.Equal(["version-aaa"], found);
    }

    [Fact]
    public void IsInstalled_and_LatestInstalledVersion()
    {
        var installer = Installer();
        Assert.False(installer.IsInstalled("version-aaa"));
        Assert.Null(installer.LatestInstalledVersion());

        FakeInstalledVersion("version-aaa");
        FakeInstalledVersion("version-bbb");

        Assert.True(installer.IsInstalled("version-bbb"));
        Assert.Equal("version-bbb", installer.LatestInstalledVersion());
    }

    [Fact]
    public void Layout_matches_the_documented_roblox_paths()
    {
        var installer = Installer();

        Assert.Equal(Path.Combine(_dir, "Versions", "version-aaa"),
                     installer.VersionDirectory("version-aaa"));
        Assert.Equal(Path.Combine(_dir, "Downloads"), installer.DownloadsDir);
        Assert.EndsWith("RobloxPlayerBeta.exe",
                        installer.ExecutablePath("version-aaa"));
    }

    [Fact]
    public void VersionsDirName_is_overridable_for_bootstrapper_layouts()
    {
        // A launcher that manages its own copy uses "RblxVersions", the official client "Versions"
        var installer = Installer();
        var managed = new RobloxInstaller(
            new CdnClient(new HttpClient(new FakeHttpHandler())),
            new VersionCheck(new HttpClient(new FakeHttpHandler())))
        {
            RobloxRoot = _dir,
            VersionsDirName = "RblxVersions",
        };

        Assert.EndsWith("Versions", installer.VersionsDirName);
        Assert.Equal(Path.Combine(_dir, "RblxVersions", "version-aaa"),
                     managed.VersionDirectory("version-aaa"));
    }

    [Fact]
    public void Launch_throws_when_the_version_is_not_installed()
    {
        Assert.Throws<FileNotFoundException>(
            () => Installer().Launch("version-missing"));
    }

    [Fact]
    public void IsInstalled_requires_AppSettings_next_to_the_executable()
    {
        // the 0.1.12 reinstall bug: exe present, AppSettings.xml absent, and
        // RobloxPlayerBeta.exe exits with code 1 without writing a single log line
        string dir = Path.Combine(_dir, "Versions", "version-half");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "RobloxPlayerBeta.exe"), "MZ");
        var installer = Installer();

        Assert.False(installer.IsInstalled("version-half"));
        Assert.Empty(installer.InstalledVersions());

        File.WriteAllText(installer.AppSettingsPath("version-half"),
            RobloxInstaller.AppSettingsXml);

        Assert.True(installer.IsInstalled("version-half"));
        Assert.Equal(["version-half"], installer.InstalledVersions());
    }

    // ---------------------------------------------------------------- install

    [Fact]
    public async Task InstallAsync_writes_app_settings_registers_and_then_removes_old_versions()
    {
        FakeInstalledVersion("version-old");
        const string guid = "version-new";
        byte[] zip = BuildZipBytes(
            ("RobloxPlayerBeta.exe", "MZ"),
            ("RobloxPlayerBeta.dll", "dll"));
        var (installer, registration) = WireInstaller(guid, zip);

        var result = await installer.InstallAsync(guid, cleanOldVersions: true);

        Assert.Equal(1, result.PackagesInstalled);
        Assert.True(File.Exists(installer.ExecutablePath(guid)));
        Assert.Equal(RobloxInstaller.AppSettingsXml,
            await File.ReadAllTextAsync(installer.AppSettingsPath(guid)));
        Assert.True(installer.IsInstalled(guid));

        var call = Assert.Single(registration.Calls);
        Assert.Equal(guid, call.Guid);
        Assert.Equal(installer.VersionDirectory(guid), call.Directory);

        Assert.False(Directory.Exists(Path.Combine(_dir, "Versions", "version-old")));
        Assert.Equal([guid], installer.InstalledVersions());
        Assert.Empty(Directory.GetDirectories(Path.Combine(_dir, "Downloads"), "staging-*"));
    }

    [Fact]
    public async Task InstallAsync_without_the_executable_fails_before_removing_old_versions()
    {
        FakeInstalledVersion("version-old");
        const string guid = "version-broken";
        byte[] zip = BuildZipBytes(("WebView2Loader.dll", "dll"));
        var (installer, registration) = WireInstaller(guid, zip);

        await Assert.ThrowsAsync<InvalidDataException>(
            () => installer.InstallAsync(guid, cleanOldVersions: true));

        Assert.True(Directory.Exists(Path.Combine(_dir, "Versions", "version-old")));
        Assert.False(Directory.Exists(installer.VersionDirectory(guid)));
        Assert.Empty(registration.Calls);
        Assert.Empty(Directory.GetDirectories(Path.Combine(_dir, "Downloads"), "staging-*"));
    }

    [Fact]
    public async Task InstallAsync_repairs_a_same_guid_folder_that_lacked_app_settings()
    {
        string dir = Path.Combine(_dir, "Versions", "version-same");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "RobloxPlayerBeta.exe"), "stale");
        Assert.False(Installer().IsInstalled("version-same"));

        byte[] zip = BuildZipBytes(("RobloxPlayerBeta.exe", "MZ"));
        var (installer, registration) = WireInstaller("version-same", zip);

        await installer.InstallAsync("version-same", cleanOldVersions: true);

        Assert.True(installer.IsInstalled("version-same"));
        Assert.Equal("MZ", await File.ReadAllTextAsync(installer.ExecutablePath("version-same")));
        Assert.Equal(RobloxInstaller.AppSettingsXml,
            await File.ReadAllTextAsync(installer.AppSettingsPath("version-same")));
        Assert.Single(registration.Calls);
    }

    // ------------------------------------------------------------- extraction

    private static string MakeZip(string path, params (string Name, string Content)[] entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var entry = zip.CreateEntry(name);
            using var w = new StreamWriter(entry.Open());
            w.Write(content);
        }
        return path;
    }

    [Fact]
    public void ExtractVerified_writes_a_normal_zip_tree()
    {
        string zip = MakeZip(Path.Combine(_dir, "a.zip"),
            ("RobloxPlayerBeta.exe", "MZ"),
            ("Sub/thing.txt", "hello"));
        string target = Path.Combine(_dir, "out");

        RobloxInstaller.ExtractVerified(zip, target, "RobloxApp.zip");

        Assert.Equal("MZ", File.ReadAllText(Path.Combine(target, "RobloxPlayerBeta.exe")));
        Assert.Equal("hello", File.ReadAllText(Path.Combine(target, "Sub", "thing.txt")));
    }

    [Fact]
    public void ExtractVerified_handles_posix_absolute_directory_entries()
    {
        // The real content-avatar.zip contains "/", "/abilities/", "/animations/".
        // On Windows Path.Combine(target, "\") is ROOTED and would discard the
        // target — found by the live install test on 2026-10-02.
        string zip = MakeZip(Path.Combine(_dir, "posix.zip"),
            ("/", ""),
            ("/abilities/", ""),
            ("/abilities/Thing.rbxm", "data"));
        string target = Path.Combine(_dir, "posix-out");

        RobloxInstaller.ExtractVerified(zip, target, "content-avatar.zip");

        Assert.Equal("data",
            File.ReadAllText(Path.Combine(target, "abilities", "Thing.rbxm")));
    }

    [Fact]
    public void ExtractVerified_blocks_a_zip_slip_entry()
    {
        // hardening the reference flow does not have: these zips come off the network,
        // so an entry that escapes the target dir must be refused outright
        string zip = MakeZip(Path.Combine(_dir, "evil.zip"),
            ("../../pwned.txt", "nope"));

        var ex = Assert.Throws<InvalidDataException>(() =>
            RobloxInstaller.ExtractVerified(zip, Path.Combine(_dir, "out2"),
                                            "RobloxApp.zip"));

        Assert.Contains("escapes the target directory", ex.Message);
        // the entry would have landed two levels above the target directory
        string escapeTarget = Path.GetFullPath(
            Path.Combine(_dir, "out2", "..", "..", "pwned.txt"));
        Assert.False(File.Exists(escapeTarget));
    }
}