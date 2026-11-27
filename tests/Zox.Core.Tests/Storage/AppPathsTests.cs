using Zox.Core.Storage;
using Xunit;

namespace Zox.Core.Tests;

public class AppPathsTests : IDisposable
{
    private readonly string _scratch =
        Path.Combine(Path.GetTempPath(), "zox-paths-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Default_root_is_localappdata_zox()
    {
        var expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Zox");
        Assert.EndsWith(Path.Combine("Zox"), AppPaths.Instance.Root);
        Assert.Equal(expected, AppPaths.Instance.Root);
    }

    [Fact]
    public void Paths_nest_under_root()
    {
        var p = new AppPaths();
        p.SetRootForTests(_scratch);

        Assert.StartsWith(p.Root, p.SettingsFile);
        Assert.StartsWith(p.Root, p.OffsetCacheFile);
        Assert.StartsWith(p.PresetsDir, Path.GetDirectoryName(p.PresetsDir + "/x.json")!);
        Assert.Equal(
            Path.Combine(p.CacheDir, "offset_cache.json"),
            p.OffsetCacheFile);
        Assert.Equal(
            Path.Combine(p.CacheDir, "official_flags.json"),
            p.OfficialFlagsFile);
    }

    [Fact]
    public void EnsureDirectories_creates_full_layout()
    {
        var p = new AppPaths();
        p.SetRootForTests(_scratch);
        p.EnsureDirectories();

        Assert.True(Directory.Exists(p.Root));
        Assert.True(Directory.Exists(p.PresetsDir));
        Assert.True(Directory.Exists(p.CacheDir));
        Assert.True(Directory.Exists(p.LogsDir));
    }

    public void Dispose()
    {
        try { Directory.Delete(_scratch, recursive: true); } catch { }
    }
}
