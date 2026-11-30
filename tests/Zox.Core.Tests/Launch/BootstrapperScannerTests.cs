using Zox.Core.Launch;
using Xunit;

namespace Zox.Core.Tests;

public sealed class BootstrapperScannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(),
        "zox-scan-" + Guid.NewGuid());

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Build &lt;root&gt;/&lt;launcher&gt;/&lt;versionFolder&gt;/&lt;guid&gt;/RobloxPlayerBeta.exe.</summary>
    private void MakeInstall(string launcher, string versionFolder, string guid,
                             DateTime? touched = null)
    {
        string dir = Path.Combine(_root, launcher, versionFolder, guid);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "RobloxPlayerBeta.exe"), "MZ");
        if (touched is not null)
            Directory.SetLastWriteTimeUtc(dir, touched.Value);
    }

    private BootstrapperScanner Scanner(uint runningPid = 0) =>
        new(_root, _ => runningPid);

    [Fact]
    public void Scan_finds_the_official_client()
    {
        MakeInstall("Roblox", "Versions", "version-aaa");

        var found = Scanner().Scan();

        RobloxInstall install = Assert.Single(found);
        Assert.Equal("roblox", install.Id);
        Assert.Equal("version-aaa", install.VersionGuid);
        Assert.EndsWith("RobloxPlayerBeta.exe", install.ExecutablePath);
    }

    [Fact]
    public void Scan_finds_a_managed_install_under_RblxVersions_not_Versions()
    {
        // the layout that caused the earlier "no Roblox on this machine" error
        MakeInstall("OtherLauncher", "RblxVersions", "version-bbb");

        var found = Scanner().Scan();

        RobloxInstall install = Assert.Single(found);
        Assert.Equal("otherlauncher", install.Id);
        Assert.Equal("OtherLauncher (Roblox)", install.DisplayName);
        Assert.Equal("version-bbb", install.VersionGuid);
    }

    [Fact]
    public void Scan_finds_an_install_under_Library_Versions()
    {
        MakeInstall("OtherLauncher", Path.Combine("Library", "Versions"), "version-ccc");

        var found = Scanner().Scan();

        Assert.Equal("otherlauncher", Assert.Single(found).Id);
    }

    [Fact]
    public void Scan_collects_every_install_in_one_pass()
    {
        MakeInstall("Roblox", "Versions", "version-aaa");
        MakeInstall("OtherLauncher", "RblxVersions", "version-bbb");
        MakeInstall("ThirdLauncher", Path.Combine("Library", "Versions"), "version-ccc");

        var found = Scanner().Scan();

        Assert.Equal(3, found.Count);
        Assert.Equal(["roblox", "otherlauncher", "thirdlauncher"], found.Select(f => f.Id));
    }

    [Fact]
    public void Scan_lists_the_most_recently_written_version_first()
    {
        var now = new DateTime(2026, 10, 2, 12, 0, 0, DateTimeKind.Utc);
        MakeInstall("Roblox", "Versions", "version-old",
                    now.AddDays(-10));
        MakeInstall("Roblox", "Versions", "version-new", now);

        var found = Scanner().Scan();

        Assert.Equal(2, found.Count);
        Assert.Equal("version-new", found[0].VersionGuid);
    }

    [Fact]
    public void Scan_ignores_version_folders_without_the_executable()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Roblox", "Versions", "version-empty"));

        Assert.Empty(Scanner().Scan());
    }

    [Fact]
    public void Scan_returns_empty_when_nothing_is_installed()
    {
        Directory.CreateDirectory(_root);      // exists but empty

        Assert.Empty(Scanner().Scan());
    }

    [Fact]
    public void Scan_returns_empty_for_a_nonexistent_root_instead_of_throwing()
    {
        var scanner = new BootstrapperScanner(
            Path.Combine(_root, "does-not-exist"), _ => 0u);

        Assert.Empty(scanner.Scan());
    }

    [Fact]
    public void InstallDirectory_is_the_folder_holding_the_exe()
    {
        MakeInstall("Roblox", "Versions", "version-aaa");

        var install = Scanner().Scan()[0];

        Assert.Equal(Path.GetDirectoryName(install.ExecutablePath), install.InstallDirectory);
        Assert.False(install.IsRunning);
    }

    [Fact]
    public void Resolve_honours_the_selected_source()
    {
        MakeInstall("Roblox", "Versions", "version-aaa");
        MakeInstall("OtherLauncher", "RblxVersions", "version-bbb");

        var chosen = Scanner().Resolve("otherlauncher");

        Assert.NotNull(chosen);
        Assert.Equal("otherlauncher", chosen.Id);
    }

    [Fact]
    public void Resolve_falls_back_to_the_first_install_when_selection_is_stale()
    {
        MakeInstall("Roblox", "Versions", "version-aaa");

        var chosen = Scanner().Resolve("thirdlauncher");   // not installed

        Assert.NotNull(chosen);                        // never leaves Launch dead
        Assert.Equal("roblox", chosen.Id);
    }

    [Fact]
    public void Resolve_returns_null_when_nothing_is_installed()
    {
        Assert.Null(Scanner().Resolve("roblox"));
        Assert.Null(Scanner().Resolve(null));
    }

    [Fact]
    public void Resolve_supports_a_custom_path()
    {
        string dir = Path.Combine(_root, "elsewhere", "version-zzz");
        Directory.CreateDirectory(dir);
        string exe = Path.Combine(dir, "RobloxPlayerBeta.exe");
        File.WriteAllText(exe, "MZ");

        var chosen = Scanner().Resolve("custom", exe);

        Assert.NotNull(chosen);
        Assert.Equal("custom", chosen.Id);
        Assert.Equal("version-zzz", chosen.VersionGuid);
    }

    [Fact]
    public void Resolve_ignores_a_custom_path_that_no_longer_exists()
    {
        MakeInstall("Roblox", "Versions", "version-aaa");

        var chosen = Scanner().Resolve("custom",
            Path.Combine(_root, "gone", "RobloxPlayerBeta.exe"));

        Assert.NotNull(chosen);
        Assert.Equal("roblox", chosen.Id);
    }

    [Fact]
    public void IsRobloxRunning_tracks_the_process_lookup()
    {
        Assert.False(Scanner(runningPid: 0).IsRobloxRunning());
        Assert.True(Scanner(runningPid: 4242).IsRobloxRunning());
    }

    [Fact]
    public void IsRunning_is_false_when_no_process_exists()
    {
        MakeInstall("Roblox", "Versions", "version-aaa");

        Assert.False(Scanner(runningPid: 0).Scan()[0].IsRunning);
    }
}