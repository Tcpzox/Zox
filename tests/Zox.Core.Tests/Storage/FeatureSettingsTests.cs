using System.Text.Json;
using Zox.Core.Cheats;
using Zox.Core.Input;
using Zox.Core.Network;
using Zox.Core.Storage;
using Xunit;

namespace Zox.Core.Tests;

public class FeatureSettingsTests : IDisposable
{
    private readonly string _dir;
    private readonly string _settingsPath;

    public FeatureSettingsTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "zox-feature-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _settingsPath = Path.Combine(_dir, "settings.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void New_feature_defaults_are_the_documented_values()
    {
        var s = new ZoxSettings();

        Assert.False(s.TriggerbotEnabled);
        Assert.Equal(0x71, s.TriggerbotHotkey);            // F2
        Assert.Equal(HotkeyModes.Hold, s.TriggerbotMode);
        Assert.Equal(AimParts.Head, s.TriggerbotPart);
        Assert.Equal(Triggerbot.DefaultRadius, s.TriggerbotRadius);
        Assert.Equal(Triggerbot.DefaultCooldownMs, s.TriggerbotCooldownMs);

        Assert.False(s.FakeLagEnabled);
        Assert.Equal(FakeLag.DefaultHotkey, s.FakeLagHotkey);
        Assert.Equal(HotkeyModes.Toggle, s.FakeLagMode);
        Assert.Equal(FakeLag.DefaultDelayMs, s.FakeLagDelayMs);

        Assert.Equal(0x73, s.CharacterDesyncHotkey);        // F4
        Assert.Equal(HotkeyModes.Toggle, s.CharacterDesyncMode);

        Assert.False(s.AutoAfkEnabled);
        Assert.Equal(300, s.AutoAfkIntervalSeconds);
        Assert.False(s.AutoRejoinEnabled);
        Assert.Equal(3, s.AutoRejoinDelaySeconds);
        Assert.False(s.UnfairPresetAutoApply);

        Assert.Equal("", s.TargetIgnoreNames);
        Assert.Equal(0, s.TargetMaxDistance);

        Assert.False(s.EspTracersFromCenter);
        Assert.False(s.EspRadar);
        Assert.Equal(EspRadar.DefaultRange, s.EspRadarRange);
        Assert.Equal(EspColorRules.Accent, s.EspColorRule);
        Assert.False(s.EspObjects);
        Assert.Equal("", s.EspObjectFilter);
        Assert.Equal(500, s.EspObjectMaxDistance);
        Assert.False(s.EspPlayerList);

        foreach (int key in new[]
                 {
                     s.EspHotkey, s.FovHotkey, s.NoclipHotkey, s.FlyHotkey, s.WalkSpeedHotkey,
                     s.JumpPowerHotkey, s.FullbrightHotkey, s.HitboxHotkey, s.InfJumpHotkey,
                 })
            Assert.Equal(0, key);
    }

    [Fact]
    public void Normalize_clamps_junk_and_repairs_unknown_hotkeys()
    {
        var s = new ZoxSettings
        {
            TriggerbotHotkey = 999,
            TriggerbotMode = "junk",
            TriggerbotPart = "junk",
            TriggerbotRadius = float.NaN,
            TriggerbotCooldownMs = 5,
            CharacterDesyncHotkey = -4,
            CharacterDesyncMode = "junk",
            FakeLagHotkey = 999,
            FakeLagMode = "junk",
            FakeLagDelayMs = 9000,
            AutoAfkIntervalSeconds = 1,
            AutoRejoinDelaySeconds = 99,
            TargetIgnoreNames = "  friend, alt  ",
            TargetMaxDistance = 99999,
            EspRadarRange = 5,
            EspColorRule = "junk",
            EspHotkey = 999,
            FovHotkey = -1,
            NoclipHotkey = 256,
            FlyHotkey = 0x72,
            EspObjectFilter = "  " + new string('x', 400) + "  ",
            EspObjectMaxDistance = 1,
            EspRadar = true,
        };

        s.Normalize();

        Assert.Equal(Triggerbot.DefaultHotkey, s.TriggerbotHotkey);
        Assert.Equal(HotkeyModes.DefaultLabel, s.TriggerbotMode);
        Assert.Equal(AimParts.DefaultLabel, s.TriggerbotPart);
        Assert.Equal(Triggerbot.DefaultRadius, s.TriggerbotRadius);
        Assert.Equal(Triggerbot.MinCooldownMs, s.TriggerbotCooldownMs);

        Assert.Equal(0x73, s.CharacterDesyncHotkey);
        Assert.Equal(HotkeyModes.DefaultLabel, s.CharacterDesyncMode);
        Assert.Equal(FakeLag.DefaultHotkey, s.FakeLagHotkey);
        Assert.Equal(HotkeyModes.DefaultLabel, s.FakeLagMode);
        Assert.Equal(FakeLag.MaxDelayMs, s.FakeLagDelayMs);

        Assert.Equal(30, s.AutoAfkIntervalSeconds);
        Assert.Equal(30, s.AutoRejoinDelaySeconds);
        Assert.Equal("friend, alt", s.TargetIgnoreNames);
        Assert.Equal(5000, s.TargetMaxDistance);
        Assert.Equal(EspRadar.MinRange, s.EspRadarRange);
        Assert.Equal(EspColorRules.DefaultLabel, s.EspColorRule);
        Assert.Equal(0, s.EspHotkey);
        Assert.Equal(0, s.FovHotkey);
        Assert.Equal(0, s.NoclipHotkey);
        Assert.Equal(0x72, s.FlyHotkey);
        Assert.Equal(256, s.EspObjectFilter.Length);
        Assert.Equal(50, s.EspObjectMaxDistance);
        Assert.True(s.EspRadar);
    }

    [Fact]
    public void Normalize_repairs_negative_fake_lag_and_target_distance()
    {
        var s = new ZoxSettings
        {
            FakeLagDelayMs = -50,
            TargetMaxDistance = -22,
            AutoAfkIntervalSeconds = 99999,
            EspColorRule = EspColorRules.Distance,
            TriggerbotRadius = 500f,
            TriggerbotCooldownMs = 5000,
        };

        s.Normalize();

        Assert.Equal(FakeLag.MinDelayMs, s.FakeLagDelayMs);
        Assert.Equal(0, s.TargetMaxDistance);
        Assert.Equal(3600, s.AutoAfkIntervalSeconds);
        Assert.Equal(EspColorRules.Distance, s.EspColorRule);
        Assert.Equal(Triggerbot.MaxRadius, s.TriggerbotRadius);
        Assert.Equal(Triggerbot.MaxCooldownMs, s.TriggerbotCooldownMs);
    }

    [Fact]
    public void New_settings_round_trip_through_the_settings_store()
    {
        var store = new SettingsStore(_settingsPath);
        var s = new ZoxSettings
        {
            TriggerbotEnabled = true,
            TriggerbotHotkey = 0x72,
            TriggerbotMode = HotkeyModes.Toggle,
            TriggerbotPart = AimParts.RightUpperArm,
            TriggerbotRadius = 14.5f,
            TriggerbotCooldownMs = 250,
            TargetIgnoreNames = "friend, alt",
            TargetMaxDistance = 420,
            EspTracersFromCenter = true,
            EspRadar = true,
            EspRadarRange = 320,
            EspColorRule = EspColorRules.Health,
            EspObjects = true,
            EspObjectFilter = "crate, chest",
            EspObjectMaxDistance = 750,
            EspPlayerList = true,
            EspHotkey = 0x74,
            FakeLagEnabled = true,
            FakeLagHotkey = 0x75,
            FakeLagMode = HotkeyModes.Hold,
            FakeLagDelayMs = 375,
            CharacterDesyncHotkey = 0x76,
            CharacterDesyncMode = HotkeyModes.Hold,
            AutoAfkEnabled = true,
            AutoAfkIntervalSeconds = 120,
            AutoRejoinEnabled = true,
            AutoRejoinDelaySeconds = 12,
            UnfairPresetAutoApply = true,
        };

        Assert.True(store.Save(s));
        var loaded = store.Load();

        Assert.True(loaded.TriggerbotEnabled);
        Assert.Equal(0x72, loaded.TriggerbotHotkey);
        Assert.Equal(HotkeyModes.Toggle, loaded.TriggerbotMode);
        Assert.Equal(AimParts.RightUpperArm, loaded.TriggerbotPart);
        Assert.Equal(14.5f, loaded.TriggerbotRadius);
        Assert.Equal(250, loaded.TriggerbotCooldownMs);
        Assert.Equal("friend, alt", loaded.TargetIgnoreNames);
        Assert.Equal(420, loaded.TargetMaxDistance);
        Assert.True(loaded.EspTracersFromCenter);
        Assert.True(loaded.EspRadar);
        Assert.Equal(320, loaded.EspRadarRange);
        Assert.Equal(EspColorRules.Health, loaded.EspColorRule);
        Assert.True(loaded.EspObjects);
        Assert.Equal("crate, chest", loaded.EspObjectFilter);
        Assert.Equal(750, loaded.EspObjectMaxDistance);
        Assert.True(loaded.EspPlayerList);
        Assert.Equal(0x74, loaded.EspHotkey);
        Assert.True(loaded.FakeLagEnabled);
        Assert.Equal(0x75, loaded.FakeLagHotkey);
        Assert.Equal(HotkeyModes.Hold, loaded.FakeLagMode);
        Assert.Equal(375, loaded.FakeLagDelayMs);
        Assert.Equal(0x76, loaded.CharacterDesyncHotkey);
        Assert.Equal(HotkeyModes.Hold, loaded.CharacterDesyncMode);
        Assert.True(loaded.AutoAfkEnabled);
        Assert.Equal(120, loaded.AutoAfkIntervalSeconds);
        Assert.True(loaded.AutoRejoinEnabled);
        Assert.Equal(12, loaded.AutoRejoinDelaySeconds);
        Assert.True(loaded.UnfairPresetAutoApply);
    }
}

public class UnfairPresetTests : IDisposable
{
    private readonly string _dir;
    private readonly string _path;

    public UnfairPresetTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "zox-unfair-presets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "unfair-presets.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void Scope_lists_only_real_settings_properties()
    {
        Assert.Empty(UnfairSettingsScope.MissingProperties());
        Assert.True(UnfairSettingsScope.Contains("TriggerbotEnabled"));
        Assert.True(UnfairSettingsScope.Contains("FakeLagDelayMs"));
        Assert.True(UnfairSettingsScope.Contains("TargetIgnoreNames"));
        Assert.True(UnfairSettingsScope.Contains("AutoAfkIntervalSeconds"));
        Assert.False(UnfairSettingsScope.Contains("AppearanceMode"));
        Assert.False(UnfairSettingsScope.Contains("AutoRejoinEnabled"));
    }

    [Fact]
    public void Capture_and_apply_round_trip_only_unfair_settings()
    {
        var source = new ZoxSettings
        {
            TriggerbotEnabled = true,
            TriggerbotRadius = 18f,
            TargetIgnoreNames = "friend",
            TargetMaxDistance = 350,
            EspRadar = true,
            EspRadarRange = 275,
            EspColorRule = EspColorRules.Distance,
            EspPlayerList = true,
            FakeLagEnabled = true,
            FakeLagDelayMs = 420,
            CharacterDesyncMode = HotkeyModes.Hold,
            AutoAfkEnabled = true,
            AutoAfkIntervalSeconds = 90,
            AppearanceMode = ZoxSettings.AppearanceModes.Image,
            AutoRejoinEnabled = true,
            AutoRejoinDelaySeconds = 20,
        };

        var preset = new UnfairPreset
        {
            Name = "PvP",
            PlaceId = 1818,
            Values = UnfairSettingsScope.Capture(source),
        };
        Assert.True(preset.Count > 80);
        Assert.True(preset.Values.ContainsKey("TriggerbotEnabled"));
        Assert.False(preset.Values.ContainsKey("AutoRejoinEnabled"));
        Assert.False(preset.Values.ContainsKey("AppearanceMode"));

        var target = new ZoxSettings
        {
            AppearanceMode = ZoxSettings.AppearanceModes.Pure,
            AutoRejoinEnabled = false,
            AutoRejoinDelaySeconds = 4,
        };
        int applied = UnfairSettingsScope.Apply(target, preset);

        Assert.Equal(preset.Count, applied);
        Assert.True(target.TriggerbotEnabled);
        Assert.Equal(18f, target.TriggerbotRadius);
        Assert.Equal("friend", target.TargetIgnoreNames);
        Assert.Equal(350, target.TargetMaxDistance);
        Assert.True(target.EspRadar);
        Assert.Equal(275, target.EspRadarRange);
        Assert.Equal(EspColorRules.Distance, target.EspColorRule);
        Assert.True(target.EspPlayerList);
        Assert.True(target.FakeLagEnabled);
        Assert.Equal(420, target.FakeLagDelayMs);
        Assert.Equal(HotkeyModes.Hold, target.CharacterDesyncMode);
        Assert.True(target.AutoAfkEnabled);
        Assert.Equal(90, target.AutoAfkIntervalSeconds);

        // Out-of-scope settings stay untouched.
        Assert.Equal(ZoxSettings.AppearanceModes.Pure, target.AppearanceMode);
        Assert.False(target.AutoRejoinEnabled);
        Assert.Equal(4, target.AutoRejoinDelaySeconds);
    }

    [Fact]
    public void Apply_ignores_unknown_and_mistyped_values_without_failing_the_rest()
    {
        var preset = new UnfairPreset
        {
            Name = "mixed",
            Values = new Dictionary<string, JsonElement>
            {
                ["TriggerbotEnabled"] = JsonSerializer.SerializeToElement(true),
                ["TriggerbotRadius"] = JsonSerializer.SerializeToElement("not-a-number"),
                ["NotASetting"] = JsonSerializer.SerializeToElement(123),
            },
        };

        var target = new ZoxSettings();
        int applied = UnfairSettingsScope.Apply(target, preset);

        Assert.Equal(1, applied);
        Assert.True(target.TriggerbotEnabled);
        Assert.Equal(Triggerbot.DefaultRadius, target.TriggerbotRadius);
    }

    [Fact]
    public void Store_round_trips_sanitizes_and_finds_by_place()
    {
        var store = new UnfairPresetStore(_path);
        Assert.Empty(store.Load());

        var values = UnfairSettingsScope.Capture(new ZoxSettings { TriggerbotEnabled = true });
        bool saved = store.Save(
        [
            new UnfairPreset { Name = "  PvP  ", PlaceId = 1818, Values = values },
            new UnfairPreset { Name = "", PlaceId = 1, Values = values },
            new UnfairPreset { Name = "No place", PlaceId = 0, Values = values },
            new UnfairPreset
            {
                Name = "Dirty",
                PlaceId = 99,
                Values = new Dictionary<string, JsonElement>
                {
                    ["TriggerbotEnabled"] = JsonSerializer.SerializeToElement(false),
                    ["AppearanceMode"] = JsonSerializer.SerializeToElement("Image"),
                },
            },
        ]);

        Assert.True(saved);
        var loaded = store.Load();
        Assert.Equal(["PvP", "No place", "Dirty"], loaded.Select(p => p.Name));
        Assert.Equal(1818, loaded[0].PlaceId);
        Assert.Null(loaded[1].PlaceId);
        Assert.True(loaded[0].Values.ContainsKey("TriggerbotEnabled"));

        var dirty = loaded.Single(p => p.Name == "Dirty");
        Assert.Equal(1, dirty.Count);
        Assert.False(dirty.Values.ContainsKey("AppearanceMode"));

        Assert.Equal("PvP", UnfairPresetStore.FindForPlace(loaded, 1818)!.Name);
        Assert.Null(UnfairPresetStore.FindForPlace(loaded, 1234));
        Assert.Null(UnfairPresetStore.FindForPlace(loaded, 0));
    }

    [Fact]
    public void Store_corrupt_file_loads_empty_and_save_replaces_atomically()
    {
        File.WriteAllText(_path, "{ not json");
        var store = new UnfairPresetStore(_path);
        Assert.Empty(store.Load());

        var preset = new UnfairPreset
        {
            Name = "One",
            Values = UnfairSettingsScope.Capture(new ZoxSettings()),
        };
        Assert.True(store.Save([preset]));
        Assert.Single(store.Load());

        var replacement = new UnfairPreset
        {
            Name = "Two",
            PlaceId = 42,
            Values = UnfairSettingsScope.Capture(new ZoxSettings { EspRadar = true }),
        };
        Assert.True(store.Save([replacement]));
        var loaded = store.Load();
        Assert.Single(loaded);
        Assert.Equal("Two", loaded[0].Name);
        Assert.Equal(42, loaded[0].PlaceId);
        Assert.True(loaded[0].Values.ContainsKey("EspRadar"));
    }
}
