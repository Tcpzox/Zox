using Zox.Core.Deployment;
using Zox.Core.Memory;
using Zox.Core.Offsets;

namespace Zox.Core.Storage;

public sealed partial class ZoxSettings
{
    /// <summary>Clamp out-of-range values back into safe bounds.</summary>
    public void Normalize()
    {
        BoolSize = 4;
        ProxyDelayMs = Math.Clamp(ProxyDelayMs, 0, 1000);
        InjectionMethod = InjectionMethods.Normalize(InjectionMethod);

        // A hand-edited or NaN number must not become a memory write of NaN.
        if (!float.IsFinite(WalkSpeedValue))
            WalkSpeedValue = 20f;
        if (!float.IsFinite(JumpPowerValue))
            JumpPowerValue = 60f;
        if (!float.IsFinite(FlySpeed))
            FlySpeed = 50f;
        if (!float.IsFinite(HitboxScale))
            HitboxScale = 4f;

        // Ceilings exist for kick-risk, not for the engine: a value far from the
        // game's own is what server-side movement checks notice first.
        WalkSpeedValue = Math.Clamp(WalkSpeedValue, 8f, 64f);
        JumpPowerValue = Math.Clamp(JumpPowerValue, 40f, 120f);
        FlySpeed = Math.Clamp(FlySpeed, 10f, 200f);
        HitboxScale = Math.Clamp(HitboxScale, 1f, 500f);
        if (LagSwitchHotkey < 0)
            LagSwitchHotkey = 0;

        // 1 s is the shortest burst Windows Firewall answers measurably; 20 s is
        // already long enough for the client to drop the session.
        LagSwitchSeconds = Math.Clamp(LagSwitchSeconds, 1, 20);
        WriteDelayMs = Math.Clamp(WriteDelayMs, 0, 10_000);
        BatchSize = Math.Clamp(BatchSize, 1, 1000);
        ReassertIntervalMs = Math.Clamp(ReassertIntervalMs, 200, 60_000);
        LaunchSource = string.IsNullOrWhiteSpace(LaunchSource) ? "roblox" : LaunchSource;
        CustomRobloxPath ??= "";
        BackgroundImagePath ??= "";
        AppearanceMode = AppearanceModes.IsKnown(AppearanceMode)
            ? AppearanceMode
            : AppearanceModes.Pure;
        // NaN would survive Math.Clamp's comparisons and reach Opacity, which
        // throws on a non-finite value — guard it explicitly.
        if (double.IsNaN(BackgroundOpacity))
            BackgroundOpacity = 0.35;
        BackgroundOpacity = Math.Clamp(BackgroundOpacity, 0.0, 1.0);
        if (double.IsNaN(BackgroundBlur) || double.IsInfinity(BackgroundBlur))
            BackgroundBlur = 8;
        BackgroundBlur = Math.Clamp(BackgroundBlur, 0.0, 40.0);
        BackgroundTint = BackgroundResolver.ResolveTint(this);
        if (double.IsNaN(BackgroundTintOpacity) || double.IsInfinity(BackgroundTintOpacity))
            BackgroundTintOpacity = BackgroundResolver.FallbackTintOpacity;
        BackgroundTintOpacity = Math.Clamp(BackgroundTintOpacity, 0.0, 1.0);
        AnimationDurationMs = Math.Clamp(AnimationDurationMs, 80, 3000);

        // FPS uncap target: 0 = uncapped (Roblox treats as unlimited), or a high
        // value like 9999. Clamp to something sensible; 0 is allowed.
        FpsUncapTarget = Math.Clamp(FpsUncapTarget, 0, 20000);

        // Enum-ish settings come off disk as free text, and settings.json is
        // hand-editable. An unrecognized value is worse than no value: it
        // silently does nothing forever. Fall back to the documented default
        // instead so a typo is visible in the UI as "back to default" rather
        // than as a setting that refuses to change.
        CleanerMaxAge = CleanerRetention.IsKnown(CleanerMaxAge)
            ? CleanerMaxAge
            : CleanerRetention.DefaultLabel;
        RobloxPriority = RobloxPriorityScale.IsKnown(RobloxPriority)
            ? RobloxPriority
            : RobloxPriorityScale.DefaultLabel;
        SnapTapPriority = SnapTapPriorityMode.IsKnown(SnapTapPriority)
            ? SnapTapPriority
            : SnapTapPriorityMode.DefaultLabel;
        RobloxChannel = DeploymentChannel.Normalize(RobloxChannel);
        DiscordClientId = NormalizeClientId(DiscordClientId);

        SnapTapKeyGroups ??= "A D, W S";

        AutoClickerMode = Input.AutoClickerModes.IsKnown(AutoClickerMode)
            ? AutoClickerMode
            : Input.AutoClickerModes.DefaultLabel;
        AutoClickerCps = Input.AutoClicker.ClampCps(AutoClickerCps);

        // 0 and out-of-range codes are not keys at all; a hook bound to one
        // would never fire, which looks exactly like a broken toggle.
        if (AutoClickerHotkey is < 1 or > 0xFF)
            AutoClickerHotkey = Input.AutoClicker.DefaultHotkey;

        KeyMacroTarget = Input.KeyMacroTargets.IsKnown(KeyMacroTarget)
            ? KeyMacroTarget
            : Input.KeyMacroTargets.DefaultLabel;
        KeyMacroMode = Input.KeyMacroModes.IsKnown(KeyMacroMode)
            ? KeyMacroMode
            : Input.KeyMacroModes.DefaultLabel;
        KeyMacroHoldMs = Input.KeyMacro.ClampHoldMs(KeyMacroHoldMs);
        KeyMacroIntervalMs = Input.KeyMacro.ClampIntervalMs(KeyMacroIntervalMs);
        if (KeyMacroHotkey is < 1 or > 0xFF)
            KeyMacroHotkey = Input.KeyMacro.DefaultHotkey;
        if (KeyMacroVirtualKey is < 1 or > 0xFF)
            KeyMacroVirtualKey = Input.KeyMacro.DefaultKey;

        // 0 is a deliberate "no hotkey" for the item desync; anything outside
        // the byte range is a bad file and falls back to F5.
        if (ItemDesyncHotkey is < 0 or > 0xFF)
            ItemDesyncHotkey = Input.ItemDesync.DefaultHotkey;
        ItemDesyncSlot = Input.ItemDesync.ClampSlot(ItemDesyncSlot);

        if (FreezeHotkey is < 0 or > 0xFF)
            FreezeHotkey = 0x78;
        if (PanicHotkey is < 0 or > 0xFF)
            PanicHotkey = DefaultPanicHotkey;
        FreezeMode = Input.FreezeModes.Normalize(FreezeMode);
        FreezeAutoUnfreezeSeconds = Math.Clamp(FreezeAutoUnfreezeSeconds, 0, 120);

        // ---- aimbot / ESP / camera / proxy -------------------------------
        if (AimbotHotkey is < 1 or > 0xFF)
            AimbotHotkey = 0x02;
        AimbotMode = Cheats.AimModes.IsKnown(AimbotMode)
            ? AimbotMode
            : Cheats.AimModes.DefaultLabel;
        AimbotTargetPart = Cheats.AimParts.IsKnown(AimbotTargetPart)
            ? AimbotTargetPart
            : Cheats.AimParts.DefaultLabel;
        if (!float.IsFinite(AimbotFov))
            AimbotFov = 150f;
        AimbotFov = Math.Clamp(AimbotFov, 0f, 1000f);
        if (!float.IsFinite(AimbotSmoothing))
            AimbotSmoothing = 1f;
        AimbotSmoothing = Math.Clamp(AimbotSmoothing, 1f, 20f);
        if (!float.IsFinite(AimbotPredictionFactor) || AimbotPredictionFactor <= 0f)
            AimbotPredictionFactor = 1f;
        AimbotPredictionFactor = Math.Clamp(AimbotPredictionFactor, 0.1f, 10f);

        EspMaxDistance = Math.Clamp(EspMaxDistance, 50, 5000);
        EspFps = Math.Clamp(EspFps, 5, 144);
        EspRadarRange = Cheats.EspRadar.ClampRange(EspRadarRange);
        EspColorRule = Cheats.EspColorRules.Normalize(EspColorRule);
        EspObjectMaxDistance = Math.Clamp(EspObjectMaxDistance, 50, 5000);
        EspObjectFilter = (EspObjectFilter ?? "").Trim();
        if (EspObjectFilter.Length > 256)
            EspObjectFilter = EspObjectFilter[..256];

        // Optional feature toggle hotkeys: 0 means unbound; anything outside a
        // virtual-key byte is a bad file and disables the binding.
        EspHotkey = NormalizeOptionalHotkey(EspHotkey);
        FovHotkey = NormalizeOptionalHotkey(FovHotkey);
        NoclipHotkey = NormalizeOptionalHotkey(NoclipHotkey);
        FlyHotkey = NormalizeOptionalHotkey(FlyHotkey);
        WalkSpeedHotkey = NormalizeOptionalHotkey(WalkSpeedHotkey);
        JumpPowerHotkey = NormalizeOptionalHotkey(JumpPowerHotkey);
        FullbrightHotkey = NormalizeOptionalHotkey(FullbrightHotkey);
        HitboxHotkey = NormalizeOptionalHotkey(HitboxHotkey);
        InfJumpHotkey = NormalizeOptionalHotkey(InfJumpHotkey);

        // Target filters.
        TargetIgnoreNames = (TargetIgnoreNames ?? "").Trim();
        if (TargetIgnoreNames.Length > 256)
            TargetIgnoreNames = TargetIgnoreNames[..256];
        TargetMaxDistance = Math.Clamp(TargetMaxDistance, 0, 5000);

        // Triggerbot.
        if (TriggerbotHotkey is < 0 or > 0xFF)
            TriggerbotHotkey = Cheats.Triggerbot.DefaultHotkey;
        TriggerbotMode = Input.HotkeyModes.Normalize(TriggerbotMode);
        TriggerbotPart = Cheats.AimParts.IsKnown(TriggerbotPart)
            ? TriggerbotPart
            : Cheats.AimParts.DefaultLabel;
        TriggerbotRadius = Cheats.Triggerbot.ClampRadius(TriggerbotRadius);
        TriggerbotCooldownMs = Cheats.Triggerbot.ClampCooldownMs(TriggerbotCooldownMs);

        // Character desync hotkey / fake lag.
        if (CharacterDesyncHotkey is < 0 or > 0xFF)
            CharacterDesyncHotkey = 0x73;
        CharacterDesyncMode = Input.HotkeyModes.Normalize(CharacterDesyncMode);
        if (FakeLagHotkey is < 0 or > 0xFF)
            FakeLagHotkey = Zox.Core.Network.FakeLag.DefaultHotkey;
        FakeLagMode = Input.HotkeyModes.Normalize(FakeLagMode);
        FakeLagDelayMs = Zox.Core.Network.FakeLag.ClampDelayMs(FakeLagDelayMs);

        AutoAfkIntervalSeconds = Math.Clamp(AutoAfkIntervalSeconds, 30, 3600);
        AutoRejoinDelaySeconds = Math.Clamp(AutoRejoinDelaySeconds, 1, 30);

        if (!float.IsFinite(FovDegrees))
            FovDegrees = 90f;
        FovDegrees = Math.Clamp(FovDegrees, 10f, 120f);

        // An unknown logs filter would leave the Logs page showing nothing
        // with no way to tell why. Fall back to the default instead.
        LogsFilter = Array.IndexOf(LogFilterIds, LogsFilter) >= 0
            ? LogsFilter
            : "all";

        // A source id that names no catalog entry (or a hand-edited settings
        // file) would silently disable fetching custom URLs at every launch.
        // Fall back to the default so the UI always offers something real.
        OffsetSource = OffsetCatalog.IsKnownSource(OffsetSource)
            ? OffsetSource
            : OffsetCatalog.DefaultSourceId;
        CustomOffsetUrl ??= "";
        CustomOffsetUrl = CustomOffsetUrl.Trim();
        OffsetTableClientVersion ??= "";
        CommunityBoardUrl = Community.CommunityClient.NormalizeBaseUrl(CommunityBoardUrl);
        CommunityAdminKey = (CommunityAdminKey ?? "").Trim();
        MultiLaunchDelaySeconds = Math.Clamp(MultiLaunchDelaySeconds, 0, 60);
        MultiLastTarget = (MultiLastTarget ?? "").Trim();
        MultiLastJobId = (MultiLastJobId ?? "").Trim();
        MultiRamTargetMb = Math.Clamp(MultiRamTargetMb, 0, 4096);
        // StreamMode is a simple bool with no normalization needed.
    }

    private static int NormalizeOptionalHotkey(int key) =>
        key is >= 0 and <= 0xFF ? key : 0;

    /// <summary>Digits only, at most 32 - a Discord application id, or nothing.</summary>
    private static string NormalizeClientId(string? value)
    {
        string id = value ?? "";
        var digits = new System.Text.StringBuilder(id.Length);
        foreach (char c in id)
        {
            if (char.IsAsciiDigit(c))
                digits.Append(c);
        }

        return digits.Length is > 0 and <= 32 ? digits.ToString() : "";
    }
}
