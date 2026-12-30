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

        Assert.Equal(4, s.BoolSize);
        Assert.False(s.VerifyWrites);
        Assert.True(s.VpexBypass);
        Assert.Equal("auto", s.InjectionMethod);
        Assert.False(s.PreviewBeforeInject);
        Assert.Equal(ZoxSettings.DefaultPanicHotkey, s.PanicHotkey);
        Assert.False(s.HealthCheckDone);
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
            InjectionMethod = "syscall",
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
            AnimationsEnabled = false,
            AnimationDurationMs = 1200,
        };
        Assert.True(store.Save(s));

        var loaded = new SettingsStore(_path).Load();
        Assert.Equal(4, loaded.BoolSize);
        Assert.True(loaded.VerifyWrites);
        Assert.False(loaded.VpexBypass);
        Assert.Equal("syscall", loaded.InjectionMethod);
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
        Assert.False(loaded.AnimationsEnabled);
        Assert.Equal(1200, loaded.AnimationDurationMs);
    }

    [Fact]
    public void Animation_settings_have_sane_defaults()
    {
        // The Settings page binds straight to these and Motion reads them on
        // every call, so a zero or missing duration would either freeze the
        // app into a single frame or make every transition instant.
        var s = new ZoxSettings();

        Assert.True(s.AnimationsEnabled);
        Assert.InRange(s.AnimationDurationMs, 80, 3000);
    }

    [Fact]
    public void Toasts_are_off_until_the_user_asks_for_them()
    {
        // The toast only repeats what the status line says, so it ships silent
        // and Settings → Notifications is the one way to see one.
        Assert.False(new ZoxSettings().ToastsEnabled);
    }

    [Fact]
    public void Save_normalizes_animation_duration()
    {
        var store = new SettingsStore(_path);

        // Typing 0 or 99999 into the transition box must not reach Motion: a
        // zero duration is a hard cut and ten seconds is a hang.
        Assert.True(store.Save(new ZoxSettings { AnimationDurationMs = 0 }));
        Assert.Equal(80, store.Load().AnimationDurationMs);

        Assert.True(store.Save(new ZoxSettings { AnimationDurationMs = 999_999 }));
        Assert.Equal(3000, store.Load().AnimationDurationMs);

        Assert.True(store.Save(new ZoxSettings { AnimationDurationMs = -250 }));
        Assert.Equal(80, store.Load().AnimationDurationMs);
    }

    [Fact]
    public void Load_without_motion_keys_keeps_animations_on()
    {
        // A settings.json written before motion existed must not silently
        // switch animation off for everyone who upgrades.
        File.WriteAllText(_path, "{ \"BoolSize\": 1 }");

        var s = new SettingsStore(_path).Load();

        // Old files may still say 1 byte; loading forces the safe width.
        Assert.Equal(4, s.BoolSize);
        Assert.True(s.AnimationsEnabled);
        Assert.InRange(s.AnimationDurationMs, 80, 3000);
    }

    [Fact]
    public void Injection_method_is_normalized_to_a_known_id()
    {
        var store = new SettingsStore(_path);

        Assert.True(store.Save(new ZoxSettings { InjectionMethod = "not-a-method" }));
        Assert.Equal("auto", store.Load().InjectionMethod);

        Assert.True(store.Save(new ZoxSettings { InjectionMethod = " SYSCALL " }));
        Assert.Equal("syscall", store.Load().InjectionMethod);

        Assert.True(store.Save(new ZoxSettings { InjectionMethod = " INDIRECT " }));
        Assert.Equal("indirect", store.Load().InjectionMethod);
    }

    [Fact]
    public void New_panic_preview_and_health_settings_round_trip_and_normalize()
    {
        var store = new SettingsStore(_path);
        Assert.True(store.Save(new ZoxSettings
        {
            PanicHotkey = 0x7B,          // F12
            PreviewBeforeInject = true,
            HealthCheckDone = true,
        }));

        var loaded = store.Load();
        Assert.Equal(0x7B, loaded.PanicHotkey);
        Assert.True(loaded.PreviewBeforeInject);
        Assert.True(loaded.HealthCheckDone);

        // Out-of-range panic keys snap back to F10 so a corrupt file cannot
        // leave the global restore key unbound.
        Assert.True(store.Save(new ZoxSettings { PanicHotkey = 9999 }));
        Assert.Equal(ZoxSettings.DefaultPanicHotkey, store.Load().PanicHotkey);
        Assert.True(store.Save(new ZoxSettings { PanicHotkey = -3 }));
        Assert.Equal(ZoxSettings.DefaultPanicHotkey, store.Load().PanicHotkey);
    }

    [Fact]
    public void Load_with_corrupt_json_returns_defaults()
    {
        File.WriteAllText(_path, "{ this is not json !!!");
        var s = new SettingsStore(_path).Load();

        // must not throw, and must be defaults
        Assert.Equal(4, s.BoolSize);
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
            BoolSize = 7,                 // forced to 4 (the only supported width)
            ProxyDelayMs = -50,           // clamps to 0
            ReassertIntervalMs = 1,       // clamps to 200
            BatchSize = 0,                // clamps to 1
        };
        Assert.True(store.Save(s));

        var loaded = store.Load();
        Assert.Equal(4, loaded.BoolSize);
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
    public void Save_accepts_a_filename_without_a_directory()
    {
        string name = $"zox-{Guid.NewGuid():N}.json";
        try
        {
            var store = new SettingsStore(name);
            Assert.True(store.Save(new ZoxSettings { AnimationsEnabled = false }));
            Assert.False(store.Load().AnimationsEnabled);
        }
        finally
        {
            File.Delete(name);
        }
    }

    [Fact]
    public void Failed_replacement_leaves_no_settings_copy()
    {
        Directory.CreateDirectory(_path);
        Assert.False(new SettingsStore(_path).Save(new ZoxSettings()));
        Assert.True(Directory.Exists(_path));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Save_preserves_an_existing_temporary_file()
    {
        File.WriteAllText(_path + ".tmp", "other writer");
        Assert.True(new SettingsStore(_path).Save(new ZoxSettings()));
        Assert.Equal("other writer", File.ReadAllText(_path + ".tmp"));
    }

    [Fact]
    public void Save_is_atomic_no_tmp_leftover()
    {
        var store = new SettingsStore(_path);
        store.Save(new ZoxSettings());
        Assert.Equal(_path, Assert.Single(Directory.GetFiles(_dir)));
    }
}
