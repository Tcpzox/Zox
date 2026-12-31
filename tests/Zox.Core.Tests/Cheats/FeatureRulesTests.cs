using Zox.Core.Cheats;
using Zox.Core.Input;
using Zox.Core.Memory;
using Zox.Core.Network;
using Zox.Core.Storage;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// Pure rules for the 0.1.15 feature batch: hotkey modes, triggerbot bounds,
/// fake lag delay, ESP colour/radar/object rules and target filters.
/// </summary>
public class FeatureRulesTests
{
    // ---- hotkey modes ----------------------------------------------------

    [Fact]
    public void HotkeyModes_hold_and_toggle_round_trip_and_junk_falls_to_toggle()
    {
        Assert.Equal(HotkeyModes.Hold, HotkeyModes.Normalize("Hold the key"));
        Assert.Equal(HotkeyModes.Toggle, HotkeyModes.Normalize("Press to toggle"));
        Assert.Equal(HotkeyModes.DefaultLabel, HotkeyModes.Normalize("nonsense"));
        Assert.Equal(HotkeyModes.DefaultLabel, HotkeyModes.Normalize(null));
        Assert.True(HotkeyModes.IsHold(HotkeyModes.Hold));
        Assert.False(HotkeyModes.IsHold(HotkeyModes.Toggle));
    }

    // ---- triggerbot / fake lag -------------------------------------------

    [Fact]
    public void Triggerbot_clamps_radius_and_cooldown_and_recovers_from_nan()
    {
        Assert.Equal(Triggerbot.DefaultRadius, Triggerbot.ClampRadius(float.NaN));
        Assert.Equal(Triggerbot.DefaultRadius, Triggerbot.ClampRadius(float.PositiveInfinity));
        Assert.Equal(Triggerbot.MinRadius, Triggerbot.ClampRadius(-5f));
        Assert.Equal(Triggerbot.MaxRadius, Triggerbot.ClampRadius(500f));
        Assert.Equal(12f, Triggerbot.ClampRadius(12f));

        Assert.Equal(Triggerbot.MinCooldownMs, Triggerbot.ClampCooldownMs(1));
        Assert.Equal(Triggerbot.MaxCooldownMs, Triggerbot.ClampCooldownMs(9999));
        Assert.Equal(250, Triggerbot.ClampCooldownMs(250));
    }

    [Fact]
    public void FakeLag_clamps_delay_and_only_delays_while_active()
    {
        Assert.Equal(FakeLag.MinDelayMs, FakeLag.ClampDelayMs(-1));
        Assert.Equal(FakeLag.MaxDelayMs, FakeLag.ClampDelayMs(9999));
        Assert.Equal(275, FakeLag.ClampDelayMs(275));

        Assert.Equal(0, FakeLag.EffectiveDelayMs(active: false, 300));
        Assert.Equal(300, FakeLag.EffectiveDelayMs(active: true, 300));
        Assert.Equal(FakeLag.MaxDelayMs, FakeLag.EffectiveDelayMs(active: true, 9000));
    }

    // ---- ESP colours -----------------------------------------------------

    [Fact]
    public void EspColorRules_normalizes_unknown_rules_to_accent()
    {
        Assert.Equal(EspColorRules.Accent, EspColorRules.Normalize("not-a-rule"));
        Assert.Equal(EspColorRules.Accent, EspColorRules.Normalize(null));
        Assert.Equal(EspColorRules.White, EspColorRules.Normalize(EspColorRules.White));
        Assert.Equal(EspColorRules.DefaultLabel, EspColorRules.DefaultLabel);
        Assert.Equal([EspColorRules.Accent, EspColorRules.White, EspColorRules.Health, EspColorRules.Distance],
            EspColorRules.Labels);
    }

    [Fact]
    public void EspColorRules_resolves_each_rule_and_health_distance_thresholds()
    {
        Assert.Equal(((byte)0x6A, (byte)0xA6, (byte)0xFF),
            EspColorRules.Resolve(EspColorRules.Accent, 1f, 1f));
        Assert.Equal(((byte)0xF4, (byte)0xF4, (byte)0xF5),
            EspColorRules.Resolve(EspColorRules.White, 0.1f, 0.1f));

        Assert.Equal(((byte)0x34, (byte)0xD3, (byte)0x99),
            EspColorRules.Resolve(EspColorRules.Health, 0.9f, 0f));
        Assert.Equal(((byte)0xF5, (byte)0xC5, (byte)0x42),
            EspColorRules.Resolve(EspColorRules.Health, 0.4f, 0f));
        Assert.Equal(((byte)0xF2, (byte)0x5F, (byte)0x5F),
            EspColorRules.Resolve(EspColorRules.Health, 0.1f, 0f));

        Assert.Equal(((byte)0x34, (byte)0xD3, (byte)0x99),
            EspColorRules.Resolve(EspColorRules.Distance, 0f, 0.9f));
        Assert.Equal(((byte)0xF5, (byte)0xC5, (byte)0x42),
            EspColorRules.Resolve(EspColorRules.Distance, 0f, 0.5f));
        Assert.Equal(((byte)0xF2, (byte)0x5F, (byte)0x5F),
            EspColorRules.Resolve(EspColorRules.Distance, 0f, 0.1f));
    }

    // ---- ESP radar -------------------------------------------------------

    [Fact]
    public void EspRadar_clamps_range_and_returns_forward_as_screen_up()
    {
        Assert.Equal(EspRadar.MinRange, EspRadar.ClampRange(1));
        Assert.Equal(EspRadar.MaxRange, EspRadar.ClampRange(9999));
        Assert.Equal(123, EspRadar.ClampRange(123));

        var camera = new Vec3(0, 0, 0);
        var ahead = EspRadar.Offset(new Vec3(0, 0, -75), camera, 0f, 150f);
        Assert.Equal(0f, ahead.X, 3);
        Assert.Equal(-0.5f, ahead.Y, 3);

        var right = EspRadar.Offset(new Vec3(75, 0, 0), camera, 0f, 150f);
        Assert.Equal(0.5f, right.X, 3);
        Assert.Equal(0f, right.Y, 3);

        var tooFar = EspRadar.Offset(new Vec3(0, 0, -300), camera, 0f, 150f);
        Assert.Equal((0f, 0f), tooFar);
        Assert.Equal((0f, 0f), EspRadar.Offset(new Vec3(10, 0, 0), camera, 0f, 0f));
    }

    [Fact]
    public void EspRadar_rotates_with_camera_yaw_and_clamps_to_the_edge()
    {
        var camera = new Vec3(100, 0, 100);
        // At +90 degrees yaw the camera faces world -X, so a player at -X is
        // straight ahead (screen up) on the radar.
        var ahead = EspRadar.Offset(new Vec3(75, 0, 100), camera, MathF.PI / 2f, 100f);
        Assert.Equal(0f, ahead.X, 3);
        Assert.Equal(-0.25f, ahead.Y, 3);

        // The opposite side sits at the bottom of the radar.
        var behind = EspRadar.Offset(new Vec3(125, 0, 100), camera, MathF.PI / 2f, 100f);
        Assert.Equal(0f, behind.X, 3);
        Assert.Equal(0.25f, behind.Y, 3);

        // A point exactly on the range ring stays there; numerical drift never
        // pushes it outside.
        var edge = EspRadar.Offset(new Vec3(100, 0, 0), camera, 0f, 100f);
        Assert.Equal(0f, edge.X, 3);
        Assert.InRange(edge.Y, -1f, 1f);
    }

    // ---- ESP object filter ----------------------------------------------

    [Fact]
    public void EspObjectFilter_parses_commas_and_semicolons_and_bounds_tokens()
    {
        Assert.Empty(EspObjectFilter.Parse(null));
        Assert.Empty(EspObjectFilter.Parse("   "));
        Assert.Equal(["crate", "Chest", "door"], EspObjectFilter.Parse(" crate, ;Chest; door "));

        string longToken = new('x', 80);
        Assert.Equal(48, EspObjectFilter.Parse(longToken)[0].Length);

        string many = string.Join(",", Enumerable.Range(0, 40).Select(i => $"t{i}"));
        Assert.Equal(EspObjectFilter.MaxTokens, EspObjectFilter.Parse(many).Length);
    }

    [Fact]
    public void EspObjectFilter_matches_case_insensitive_substrings_and_rejects_empty()
    {
        string[] tokens = EspObjectFilter.Parse("crate, chest");
        Assert.True(EspObjectFilter.Matches("WoodenCrate", tokens));
        Assert.True(EspObjectFilter.Matches("chest_large", tokens));
        Assert.False(EspObjectFilter.Matches("SpawnLocation", tokens));
        Assert.False(EspObjectFilter.Matches("crate", []));
        Assert.False(EspObjectFilter.Matches("", tokens));
    }

    // ---- target filters --------------------------------------------------

    [Fact]
    public void TargetFilters_parses_and_matches_like_the_object_filter()
    {
        Assert.Empty(TargetFilters.Parse(null));
        Assert.Empty(TargetFilters.Parse(" , ; "));
        Assert.Equal(["Friend", "Alt"], TargetFilters.Parse(" Friend , ; Alt "));
        Assert.True(TargetFilters.Matches("MyFriend123", TargetFilters.Parse("friend")));
        Assert.False(TargetFilters.Matches("Enemy", TargetFilters.Parse("friend")));
        Assert.False(TargetFilters.Matches("Friend", []));
    }

    private static PlayerSnapshot Player(string name, long address, float x, float y, params (string Name, float X, float Y)[] parts) =>
        new()
        {
            Address = address,
            Name = name,
            Root = new Vec3(x, y, 0),
            Parts = parts.Select(p => new PartInfo(p.Name, 0, 0, new Vec3(p.X, p.Y, 0),
                new Vec3(1, 1, 1), Vec3.Zero)).ToList(),
        };

    [Fact]
    public void AimRules_ignore_names_are_skipped_for_aimbot_and_triggerbot_selection()
    {
        var players = new[]
        {
            Player("Friendly", 1, 20, 0, ("Head", 20, 0)),
            Player("Enemy", 2, 80, 0, ("Head", 80, 0)),
        };

        var options = new AimOptions(AimParts.Head, 200f, true,
            IgnoreNames: TargetFilters.Parse("friend"));

        var target = AimRules.PickBest(players, options, new Vec2(0, 0),
            world => new Vec2(world.X, world.Y));

        Assert.NotNull(target);
        Assert.Equal("Enemy", target!.PlayerName);
    }

    [Fact]
    public void AimRules_max_distance_is_measured_from_the_supplied_origin()
    {
        var players = new[]
        {
            Player("close", 1, 10, 1, ("Head", 20, 0)),
            Player("far", 2, 10, 1, ("Head", 90, 0)),
        };

        var options = new AimOptions(AimParts.Head, 200f, true, MaxDistance: 50f);
        var target = AimRules.PickBest(players, options, new Vec2(0, 0),
            world => new Vec2(world.X, world.Y), origin: new Vec3(10, 0, 0));

        Assert.NotNull(target);
        Assert.Equal("close", target!.PlayerName);

        // A head 290 studs from the origin is outside the same 50-stud limit.
        Assert.Null(AimRules.PickBest([Player("far", 2, 10, 1, ("Head", 300, 0))],
            new AimOptions(AimParts.Head, 500f, true, MaxDistance: 50f),
            new Vec2(0, 0), world => new Vec2(world.X, world.Y),
            origin: new Vec3(10, 0, 0)));
    }

    [Fact]
    public void AimRules_preferred_target_wins_when_visible_and_is_ignored_when_filtered()
    {
        var players = new[]
        {
            Player("near", 1, 10, 0, ("Head", 10, 0)),
            Player("picked", 2, 100, 0, ("Head", 100, 0)),
        };

        var picked = AimRules.PickBest(players, new AimOptions(AimParts.Head, 200f, true),
            new Vec2(0, 0), world => new Vec2(world.X, world.Y), preferPlayer: 2);
        Assert.Equal("picked", picked!.PlayerName);

        var filtered = AimRules.PickBest(players,
            new AimOptions(AimParts.Head, 200f, true, IgnoreNames: ["picked"]),
            new Vec2(0, 0), world => new Vec2(world.X, world.Y), preferPlayer: 2);
        Assert.Equal("near", filtered!.PlayerName);
    }

    [Fact]
    public void AimRules_max_distance_ignores_non_finite_values_and_zero_origin_is_still_an_origin()
    {
        var players = new[] { Player("far", 2, 10, 1, ("Head", 90, 0)) };
        var options = new AimOptions(AimParts.Head, 500f, true, MaxDistance: 50f);

        // Default origin (0,0,0) participates: the target is 90 studs away.
        Assert.Null(AimRules.PickBest(players, options, new Vec2(0, 0),
            world => new Vec2(world.X, world.Y)));

        // A non-finite limit behaves as "no limit".
        var unlimited = options with { MaxDistance = float.NaN };
        Assert.NotNull(AimRules.PickBest(players, unlimited, new Vec2(0, 0),
            world => new Vec2(world.X, world.Y)));
    }
}

public class HotkeyCatalogTests
{
    [Fact]
    public void Catalog_ids_are_unique_and_every_switch_toggle_flips_its_own_setting()
    {
        var ids = HotkeyCatalog.All.Select(e => e.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains(HotkeyCatalog.All, e => e.Id == "triggerbot");
        Assert.Contains(HotkeyCatalog.All, e => e.Id == "characterdesync");
        Assert.Contains(HotkeyCatalog.All, e => e.Id == "fakelag");
        Assert.Contains(HotkeyCatalog.All, e => e.Id == "panic");

        var switches = HotkeyCatalog.Switches.ToList();
        Assert.Equal(9, switches.Count);
        foreach (var entry in switches)
        {
            Assert.True(entry.IsSwitch);
            Assert.NotNull(entry.Toggle);
            Assert.False(string.IsNullOrWhiteSpace(entry.Label));
            Assert.False(string.IsNullOrWhiteSpace(entry.Group));

            var s = new ZoxSettings();
            entry.Set(s, 0x7A);
            Assert.Equal(0x7A, entry.Get(s));
            Assert.True(entry.Live(s));

            bool before = entry.Get(s) > 0 && ToggleFlag(s, entry.Id);
            entry.Toggle!(s);
            Assert.NotEqual(before, ToggleFlag(s, entry.Id));
            entry.Toggle!(s);
            Assert.Equal(before, ToggleFlag(s, entry.Id));
        }
    }

    private static bool ToggleFlag(ZoxSettings s, string id) => id switch
    {
        "esp" => s.EspEnabled,
        "fov" => s.FovEnabled,
        "fullbright" => s.FullbrightEnabled,
        "noclip" => s.NoclipEnabled,
        "fly" => s.FlyEnabled,
        "walkspeed" => s.WalkSpeedEnabled,
        "jumppower" => s.JumpPowerEnabled,
        "infjump" => s.InfiniteJumpEnabled,
        "hitbox" => s.HitboxExpanderEnabled,
        _ => throw new Xunit.Sdk.XunitException($"unexpected switch id {id}"),
    };

    [Fact]
    public void Defaults_have_no_duplicate_hotkeys_but_warn_about_rmb_aimbot()
    {
        var s = new ZoxSettings();

        Assert.Empty(HotkeyCatalog.FindConflicts(s));

        var warnings = HotkeyCatalog.FindGameKeyWarnings(s);
        var rmb = Assert.Single(warnings, w => w.Key == 0x02);
        Assert.Equal("RMB", rmb.KeyName);
        Assert.Equal(["Aimbot"], rmb.Labels);
    }

    [Fact]
    public void Two_entries_on_one_key_are_reported_as_a_conflict()
    {
        var s = new ZoxSettings
        {
            TriggerbotHotkey = 0x73, // F4, also Character desync by default
        };

        var conflict = Assert.Single(HotkeyCatalog.FindConflicts(s));
        Assert.Equal(0x73, conflict.Key);
        Assert.Equal("F4", conflict.KeyName);
        Assert.Equal(["Triggerbot", "Character desync"], conflict.Labels);

        // The binding key itself is removed from both entries.
        s.TriggerbotHotkey = 0;
        s.CharacterDesyncHotkey = 0;
        Assert.Empty(HotkeyCatalog.FindConflicts(s));
    }

    [Fact]
    public void Common_game_keys_are_flagged_when_bound_to_any_feature()
    {
        var s = new ZoxSettings
        {
            FlyHotkey = 0x57,      // W
            NoclipHotkey = 0x20,   // Space
            EspHotkey = 0x70,      // F1 - not a game key
        };

        var warnings = HotkeyCatalog.FindGameKeyWarnings(s);
        Assert.Contains(warnings, w => w.Key == 0x57 && w.Labels.SequenceEqual(["Fly"]));
        Assert.Contains(warnings, w => w.Key == 0x20 && w.Labels.SequenceEqual(["Noclip"]));
        Assert.DoesNotContain(warnings, w => w.Key == 0x70);

        Assert.True(HotkeyCatalog.IsCommonGameKey(0x20));
        Assert.True(HotkeyCatalog.IsCommonGameKey(0x01));
        Assert.True(HotkeyCatalog.IsCommonGameKey(0x09));
        Assert.False(HotkeyCatalog.IsCommonGameKey(0x70));
        Assert.False(HotkeyCatalog.IsCommonGameKey(0));
    }
}
