using Zox.Core.Storage;

namespace Zox.Core.Input;

/// <summary>One bindable key in the hub's single hotkey list.</summary>
public sealed record HotkeyEntry(
    string Id,
    string Label,
    string Group,
    bool IsSwitch,
    bool AllowNone,
    Func<ZoxSettings, int> Get,
    Action<ZoxSettings, int> Set,
    Func<ZoxSettings, bool> Live,
    Action<ZoxSettings>? Toggle)
{
    /// <summary>What the row says about how the key acts.</summary>
    public string Kind => IsSwitch ? "toggles the feature" : "feature hotkey";
}

public sealed record HotkeyConflict(int Key, string KeyName, IReadOnlyList<string> Labels);

public sealed record HotkeyGameWarning(int Key, string KeyName, IReadOnlyList<string> Labels);

/// <summary>
/// Every hotkey Zox owns in one list: the features that already had keys and
/// the optional per-feature toggle keys. The Unfair page renders this list,
/// FeatureHotkeyHost polls the switch entries, and the conflict checker reads
/// the same definitions so the three can never disagree.
/// </summary>
public static class HotkeyCatalog
{
    private static readonly HotkeyEntry[] Entries = Build();

    public static IReadOnlyList<HotkeyEntry> All => Entries;

    public static HotkeyEntry? Find(string id)
    {
        foreach (var entry in Entries)
        {
            if (string.Equals(entry.Id, id, StringComparison.Ordinal))
                return entry;
        }
        return null;
    }

    /// <summary>Every feature whose switch can be flipped by its own key.</summary>
    public static IEnumerable<HotkeyEntry> Switches => Entries.Where(e => e.IsSwitch);

    /// <summary>Keys bound to more than one entry, sorted by key code.</summary>
    public static List<HotkeyConflict> FindConflicts(ZoxSettings settings)
    {
        var byKey = new Dictionary<int, List<string>>();
        foreach (var entry in Entries)
        {
            int key = entry.Get(settings);
            if (key is <= 0 or > 0xFF)
                continue;
            if (!byKey.TryGetValue(key, out var labels))
                byKey[key] = labels = [];
            labels.Add(entry.Label);
        }

        var conflicts = new List<HotkeyConflict>();
        foreach (var (key, labels) in byKey.OrderBy(pair => pair.Key))
        {
            if (labels.Count > 1)
                conflicts.Add(new HotkeyConflict(key, AutoClicker.KeyName(key), labels));
        }
        return conflicts;
    }

    /// <summary>Bound keys that a game also uses as movement or action keys.</summary>
    public static List<HotkeyGameWarning> FindGameKeyWarnings(ZoxSettings settings)
    {
        var byKey = new Dictionary<int, List<string>>();
        foreach (var entry in Entries)
        {
            int key = entry.Get(settings);
            if (!IsCommonGameKey(key))
                continue;
            if (!byKey.TryGetValue(key, out var labels))
                byKey[key] = labels = [];
            labels.Add(entry.Label);
        }

        return byKey
            .OrderBy(pair => pair.Key)
            .Select(pair => new HotkeyGameWarning(pair.Key, AutoClicker.KeyName(pair.Key), pair.Value))
            .ToList();
    }

    /// <summary>
    /// Keys a Roblox game will almost always bind itself: WASD, Space, Shift,
    /// Ctrl, Tab, E, Q, R, F, G, V, B, C, M and the two mouse buttons.
    /// </summary>
    public static bool IsCommonGameKey(int virtualKey) => virtualKey switch
    {
        0x01 or 0x02 => true,                                  // LMB / RMB
        0x20 or 0x09 or 0xA0 or 0xA1 or 0xA2 or 0xA3 => true,  // Space, Tab, Shift, Ctrl
        0x57 or 0x41 or 0x53 or 0x44 => true,                  // WASD
        0x45 or 0x51 or 0x52 or 0x46 or 0x47 => true,          // E Q R F G
        0x56 or 0x42 or 0x43 or 0x4D => true,                  // V B C M
        _ => false,
    };

    private static HotkeyEntry[] Build() =>
    [
        // ---- feature hotkeys (the cards' own boxes) ----------------------
        new("aimbot", "Aimbot", "Combat", false, false,
            s => s.AimbotHotkey, (s, k) => s.AimbotHotkey = k,
            s => s.AimbotEnabled, null),
        new("triggerbot", "Triggerbot", "Combat", false, true,
            s => s.TriggerbotHotkey, (s, k) => s.TriggerbotHotkey = k,
            s => s.TriggerbotEnabled, null),

        // ---- optional per-feature toggle keys -----------------------------
        new("esp", "ESP", "Visuals", true, true,
            s => s.EspHotkey, (s, k) => s.EspHotkey = k,
            s => s.EspHotkey is > 0 and <= 0xFF, s => s.EspEnabled = !s.EspEnabled),
        new("fov", "Field of view", "Visuals", true, true,
            s => s.FovHotkey, (s, k) => s.FovHotkey = k,
            s => s.FovHotkey is > 0 and <= 0xFF, s => s.FovEnabled = !s.FovEnabled),
        new("fullbright", "Fullbright", "Visuals", true, true,
            s => s.FullbrightHotkey, (s, k) => s.FullbrightHotkey = k,
            s => s.FullbrightHotkey is > 0 and <= 0xFF, s => s.FullbrightEnabled = !s.FullbrightEnabled),

        new("noclip", "Noclip", "Movement", true, true,
            s => s.NoclipHotkey, (s, k) => s.NoclipHotkey = k,
            s => s.NoclipHotkey is > 0 and <= 0xFF, s => s.NoclipEnabled = !s.NoclipEnabled),
        new("fly", "Fly", "Movement", true, true,
            s => s.FlyHotkey, (s, k) => s.FlyHotkey = k,
            s => s.FlyHotkey is > 0 and <= 0xFF, s => s.FlyEnabled = !s.FlyEnabled),
        new("walkspeed", "Walk speed", "Movement", true, true,
            s => s.WalkSpeedHotkey, (s, k) => s.WalkSpeedHotkey = k,
            s => s.WalkSpeedHotkey is > 0 and <= 0xFF, s => s.WalkSpeedEnabled = !s.WalkSpeedEnabled),
        new("jumppower", "Jump power", "Movement", true, true,
            s => s.JumpPowerHotkey, (s, k) => s.JumpPowerHotkey = k,
            s => s.JumpPowerHotkey is > 0 and <= 0xFF, s => s.JumpPowerEnabled = !s.JumpPowerEnabled),
        new("infjump", "Infinite jump", "Movement", true, true,
            s => s.InfJumpHotkey, (s, k) => s.InfJumpHotkey = k,
            s => s.InfJumpHotkey is > 0 and <= 0xFF, s => s.InfiniteJumpEnabled = !s.InfiniteJumpEnabled),
        new("hitbox", "Hitbox expander", "World", true, true,
            s => s.HitboxHotkey, (s, k) => s.HitboxHotkey = k,
            s => s.HitboxHotkey is > 0 and <= 0xFF, s => s.HitboxExpanderEnabled = !s.HitboxExpanderEnabled),

        new("characterdesync", "Character desync", "Network", false, true,
            s => s.CharacterDesyncHotkey, (s, k) => s.CharacterDesyncHotkey = k,
            s => s.CharacterDesyncEnabled, null),
        new("fakelag", "Fake lag", "Network", false, true,
            s => s.FakeLagHotkey, (s, k) => s.FakeLagHotkey = k,
            s => s.FakeLagEnabled, null),
        new("lagswitch", "Lag switch", "Network", false, true,
            s => s.LagSwitchHotkey, (s, k) => s.LagSwitchHotkey = k,
            s => s.LagSwitchEnabled, null),

        new("itemdesync", "Item desync", "Input", false, true,
            s => s.ItemDesyncHotkey, (s, k) => s.ItemDesyncHotkey = k,
            s => s.ItemDesyncEnabled, null),
        new("clicker", "Auto clicker", "Input", false, false,
            s => s.AutoClickerHotkey, (s, k) => s.AutoClickerHotkey = k,
            s => s.AutoClickerEnabled, null),
        new("macro", "Key macro", "Input", false, false,
            s => s.KeyMacroHotkey, (s, k) => s.KeyMacroHotkey = k,
            s => s.KeyMacroEnabled, null),
        new("freeze", "Freeze Roblox", "Utility", false, false,
            s => s.FreezeHotkey, (s, k) => s.FreezeHotkey = k,
            s => s.FreezeEnabled, null),
        new("panic", "Panic key (Restore Everything)", "System", false, true,
            s => s.PanicHotkey, (s, k) => s.PanicHotkey = k,
            s => true, null),
    ];
}
