using Zox.Core.Storage;
using Xunit;

namespace Zox.Core.Tests;

public class SettingsStoreTests : IDisposable
{
    private readonly string _dir;
    private readonly string _path;

    public SettingsStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "zox-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "settings.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void Load_with_no_file_returns_defaults()
    {
        var store = new SettingsStore(_path);
        var s = store.Load();

        Assert.Equal(1, s.BoolSize);
        Assert.False(s.VerifyWrites);
        Assert.True(s.VpexBypass);
        Assert.Equal(3, s.ProxyDelayMs);
        Assert.Equal(20, s.WriteDelayMs);
        Assert.Equal(50, s.BatchSize);
        Assert.True(s.ReassertEnabled);
        Assert.False(s.ReassertForever);
        Assert.Equal(1200, s.ReassertIntervalMs);
        Assert.True(s.FuzzyOffsets);
        Assert.False(s.AutoInject);
        Assert.Equal("roblox", s.LaunchSource);
    }

    [Fact]
    public void Save_then_load_round_trips_all_values()
    {
        var store = new SettingsStore(_path);
        var s = new ZoxSettings
        {
            BoolSize = 4,
            VerifyWrites = true,
            VpexBypass = false,
            ProxyDelayMs = 7,
            WriteDelayMs = 40,
            BatchSize = 10,
            ReassertEnabled = false,
            ReassertForever = true,
            ReassertIntervalMs = 2500,
            FuzzyOffsets = false,
            AutoInject = true,
            LaunchSource = "custom",
            CustomRobloxPath = @"C:\Roblox\RobloxPlayerBeta.exe",
        };
        Assert.True(store.Save(s));

        var loaded = new SettingsStore(_path).Load();
        Assert.Equal(4, loaded.BoolSize);
        Assert.True(loaded.VerifyWrites);
        Assert.False(loaded.VpexBypass);
        Assert.Equal(7, loaded.ProxyDelayMs);
        Assert.Equal(40, loaded.WriteDelayMs);
        Assert.Equal(10, loaded.BatchSize);
        Assert.False(loaded.ReassertEnabled);
        Assert.True(loaded.ReassertForever);
        Assert.Equal(2500, loaded.ReassertIntervalMs);
        Assert.False(loaded.FuzzyOffsets);
        Assert.True(loaded.AutoInject);
        Assert.Equal("custom", loaded.LaunchSource);
        Assert.Equal(@"C:\Roblox\RobloxPlayerBeta.exe", loaded.CustomRobloxPath);
    }

    [Fact]
    public void Load_with_corrupt_json_returns_defaults()
    {
        File.WriteAllText(_path, "{ this is not json !!!");
        var s = new SettingsStore(_path).Load();

        // must not throw, and must be defaults
        Assert.Equal(1, s.BoolSize);
        Assert.Equal(3, s.ProxyDelayMs);
        Assert.True(s.VpexBypass);
    }

    [Fact]
    public void Load_with_partial_json_fills_missing_keys_from_defaults()
    {
        File.WriteAllText(_path, """{ "BoolSize": 4, "AutoInject": true }""");
        var s = new SettingsStore(_path).Load();

        Assert.Equal(4, s.BoolSize);
        Assert.True(s.AutoInject);
        // everything absent falls back to defaults
        Assert.Equal(1200, s.ReassertIntervalMs);
        Assert.Equal("roblox", s.LaunchSource);
    }

    [Fact]
    public void Save_normalizes_out_of_range_values()
    {
        var store = new SettingsStore(_path);
        var s = new ZoxSettings
        {
            BoolSize = 7,                 // clamps to 4? no — anything != 4 is 1
            ProxyDelayMs = -50,           // clamps to 0
            ReassertIntervalMs = 1,       // clamps to 200
            BatchSize = 0,                // clamps to 1
        };
        Assert.True(store.Save(s));

        var loaded = store.Load();
        Assert.Equal(1, loaded.BoolSize);
        Assert.Equal(0, loaded.ProxyDelayMs);
        Assert.Equal(200, loaded.ReassertIntervalMs);
        Assert.Equal(1, loaded.BatchSize);
    }

    [Fact]
    public void Save_creates_missing_directory()
    {
        var deep = Path.Combine(_dir, "a", "b", "settings.json");
        var store = new SettingsStore(deep);
        Assert.True(store.Save(new ZoxSettings()));
        Assert.True(File.Exists(deep));
    }

    [Fact]
    public void Save_is_atomic_no_tmp_leftover()
    {
        var store = new SettingsStore(_path);
        store.Save(new ZoxSettings());
        Assert.False(File.Exists(_path + ".tmp"));
    }
}
