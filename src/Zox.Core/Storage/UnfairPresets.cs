using System.Reflection;
using System.Text.Json;

namespace Zox.Core.Storage;

/// <summary>A named snapshot of the Unfair page, optionally bound to one place.</summary>
public sealed class UnfairPreset
{
    public string Name { get; set; } = "";
    public long? PlaceId { get; set; }
    public Dictionary<string, JsonElement> Values { get; set; } = new(StringComparer.Ordinal);

    public int Count => Values?.Count ?? 0;

    public string DescribePlace() => PlaceId is > 0 ? $"auto-applies on place {PlaceId}" : "not bound to a place";
}

/// <summary>
/// Which settings belong to an Unfair preset. Explicit list, because a preset
/// must never carry unrelated launcher, appearance or account settings - and
/// auto-applying one on join must not clobber them either.
/// </summary>
public static class UnfairSettingsScope
{
    public static readonly string[] Names =
    [
        // Input
        "SnapTapEnabled", "SnapTapPriority", "SnapTapKeyGroups",
        "AutoClickerEnabled", "AutoClickerHotkey", "AutoClickerMode", "AutoClickerCps",
        "KeyMacroEnabled", "KeyMacroHotkey", "KeyMacroVirtualKey", "KeyMacroTarget",
        "KeyMacroMode", "KeyMacroHoldMs", "KeyMacroIntervalMs",
        "ItemDesyncEnabled", "ItemDesyncHotkey", "ItemDesyncSlot",
        // Combat
        "AimbotEnabled", "AimbotHotkey", "AimbotMode", "AimbotTargetPart", "AimbotFov",
        "AimbotUseFov", "AimbotSmoothing", "AimbotPrediction", "AimbotPredictionFactor",
        "AimbotHardLock", "AimbotAutoSwitch", "TargetIgnoreNames", "TargetMaxDistance",
        "TriggerbotEnabled", "TriggerbotHotkey", "TriggerbotMode", "TriggerbotPart",
        "TriggerbotRadius", "TriggerbotCooldownMs",
        // ESP
        "EspEnabled", "EspBox", "EspName", "EspHealth", "EspDistance", "EspSkeleton",
        "EspTracers", "EspChams", "EspMaxDistance", "EspFps", "EspTracersFromCenter",
        "EspRadar", "EspRadarRange", "EspColorRule", "EspObjects", "EspObjectFilter",
        "EspObjectMaxDistance", "EspPlayerList", "EspHotkey",
        // Camera / movement / world
        "FovEnabled", "FovDegrees", "FovHotkey",
        "WalkSpeedEnabled", "WalkSpeedValue", "WalkSpeedHotkey",
        "JumpPowerEnabled", "JumpPowerValue", "JumpPowerHotkey",
        "FlyEnabled", "FlySpeed", "FlyHotkey",
        "FullbrightEnabled", "FullbrightHotkey",
        "HitboxExpanderEnabled", "HitboxScale", "HitboxHotkey",
        "InfiniteJumpEnabled", "InfJumpHotkey",
        "NoclipEnabled", "NoclipHotkey",
        // Network
        "LagSwitchEnabled", "LagSwitchSeconds", "LagSwitchHotkey",
        "CharacterDesyncEnabled", "CharacterDesyncHotkey", "CharacterDesyncMode",
        "FakeLagEnabled", "FakeLagHotkey", "FakeLagMode", "FakeLagDelayMs",
        // Utility
        "FreezeEnabled", "FreezeHotkey", "FreezeMode", "FreezeAutoUnfreezeSeconds",
        "AutoAfkEnabled", "AutoAfkIntervalSeconds",
        "FlagProxyEnabled",
    ];

    private static readonly HashSet<string> NameSet = new(Names, StringComparer.Ordinal);

    private static readonly Dictionary<string, PropertyInfo> Props = typeof(ZoxSettings)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => NameSet.Contains(p.Name) && p.CanRead && p.CanWrite)
        .ToDictionary(p => p.Name, StringComparer.Ordinal);

    public static bool Contains(string name) => NameSet.Contains(name);

    /// <summary>Names in scope that do not exist on ZoxSettings (should be empty; tested).</summary>
    public static IReadOnlyList<string> MissingProperties() =>
        Names.Where(n => !Props.ContainsKey(n)).ToList();

    /// <summary>Copy the in-scope settings into a fresh values map.</summary>
    public static Dictionary<string, JsonElement> Capture(ZoxSettings settings)
    {
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (string name in Names)
        {
            if (!Props.TryGetValue(name, out PropertyInfo? prop))
                continue;
            object? current = prop.GetValue(settings);
            values[name] = JsonSerializer.SerializeToElement(current, prop.PropertyType);
        }
        return values;
    }

    /// <summary>Write the preset's values into settings and normalize. Returns how many applied.</summary>
    public static int Apply(ZoxSettings settings, UnfairPreset preset)
    {
        int applied = 0;
        foreach (string name in Names)
        {
            if (!preset.Values.TryGetValue(name, out JsonElement element))
                continue;
            if (!Props.TryGetValue(name, out PropertyInfo? prop))
                continue;

            try
            {
                object? value = element.Deserialize(prop.PropertyType);
                if (value is null && prop.PropertyType.IsValueType)
                    continue;
                prop.SetValue(settings, value);
                applied++;
            }
            catch
            {
                // A preset saved by an older build with a changed type skips
                // that field rather than failing the whole apply.
            }
        }

        settings.Normalize();
        return applied;
    }
}

/// <summary>
/// Unfair presets on disk (<c>%LOCALAPPDATA%\Zox\unfair-presets.json</c>):
/// load, save atomically, find the preset bound to a place.
/// </summary>
public sealed class UnfairPresetStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly string _path;
    private readonly object _ioLock = new();

    public UnfairPresetStore() : this(AppPaths.Instance.UnfairPresetsFile) { }

    public UnfairPresetStore(string path) => _path = path;

    public List<UnfairPreset> Load()
    {
        try
        {
            lock (_ioLock)
            {
                if (!File.Exists(_path))
                    return [];
                var file = JsonSerializer.Deserialize<PresetFile>(File.ReadAllText(_path), JsonOpts);
                return Clean(file?.Presets);
            }
        }
        catch
        {
            return [];
        }
    }

    public bool Save(IEnumerable<UnfairPreset> presets)
    {
        try
        {
            var clean = Clean(presets?.ToList());
            string json = JsonSerializer.Serialize(new PresetFile { Presets = clean }, JsonOpts);

            lock (_ioLock)
            {
                string target = Path.GetFullPath(_path);
                string dir = Path.GetDirectoryName(target)!;
                Directory.CreateDirectory(dir);
                string tmp = Path.Combine(dir, Path.GetRandomFileName());
                File.WriteAllText(tmp, json);
                File.Move(tmp, target, overwrite: true);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static UnfairPreset? FindForPlace(IEnumerable<UnfairPreset> presets, long placeId)
    {
        if (placeId <= 0)
            return null;
        foreach (var preset in presets)
        {
            if (preset.PlaceId == placeId)
                return preset;
        }
        return null;
    }

    private static List<UnfairPreset> Clean(List<UnfairPreset>? presets)
    {
        var result = new List<UnfairPreset>();
        if (presets is null)
            return result;

        foreach (var preset in presets)
        {
            if (preset is null)
                continue;
            string name = (preset.Name ?? "").Trim();
            if (name.Length == 0)
                continue;
            var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            if (preset.Values is not null)
            {
                foreach (var (key, value) in preset.Values)
                {
                    if (UnfairSettingsScope.Contains(key))
                        values[key] = value;
                }
            }
            result.Add(new UnfairPreset
            {
                Name = name,
                PlaceId = preset.PlaceId is > 0 ? preset.PlaceId : null,
                Values = values,
            });
        }
        return result;
    }

    private sealed class PresetFile
    {
        public List<UnfairPreset> Presets { get; set; } = [];
    }
}
