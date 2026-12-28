using Zox.Core.Deployment;
using Zox.Core.Offsets;

namespace Zox.Core.Storage;

/// <summary>
/// User-adjustable settings. Defaults are a direct port of vanta_injector.py
/// DEFAULT_SETTINGS so behavior matches the proven v3.1 engine.
/// </summary>
public sealed class ZoxSettings
{
    // ---- write engine ----
    /// <summary>
    /// Legacy serialized bool width. Zox always writes 4 bytes now; the
    /// property stays so old settings.json files round-trip and Normalize can
    /// force them onto the safe width.
    /// </summary>
    public int BoolSize { get; set; } = 4;

    /// <summary>Strict settle-and-recheck after each write.</summary>
    public bool VerifyWrites { get; set; } = false;

    /// <summary>VirtualProtectEx fallback when a plain write fails.</summary>
    public bool VpexBypass { get; set; } = true;

    /// <summary>Milliseconds between queued write jobs.</summary>
    public int ProxyDelayMs { get; set; } = 3;

    /// <summary>Milliseconds between flag writes in sequential flows.</summary>
    public int WriteDelayMs { get; set; } = 20;

    /// <summary>Log batch size during injection.</summary>
    public int BatchSize { get; set; } = 50;

    // ---- re-assert sweeper ----
    public bool ReassertEnabled { get; set; } = true;

    /// <summary>Re-assert with no 30 s expiry.</summary>
    public bool ReassertForever { get; set; } = false;

    public int ReassertIntervalMs { get; set; } = 1200;

    // ---- offsets / injection ----
    /// <summary>Rescue missing flags via fuzzy offset matching.</summary>
    public bool FuzzyOffsets { get; set; } = true;

    /// <summary>
    /// The Fast Flags browse table lists only the flags the loaded offset table
    /// can place, instead of every flag Roblox ships. Off by default (all of
    /// them); the page's own toggle writes this.
    /// </summary>
    public bool FlagEditorOffsetsOnly { get; set; } = false;

    // ---- offset sources ---------------------------------------------------
    //
    // The 2026-10-04 fetch merged two dumps of DIFFERENT Roblox builds and
    // let HTTP header timestamps pick the winner — 13,733 keys took values
    // from a dump that was not for the running client, and every one of them
    // resolved to a wrong address (UNSAFE / REVERTED). The catalog and the
    // version rule are the fix; these fields put the user in control instead
    // of the old invisible "merge everything" behaviour.

    /// <summary>
    /// Which offset source to fetch from: a single catalog source ("imtheo",
    /// "ntread"…), "all" to fetch every catalog source at once, or "custom"
    /// when <see cref="CustomOffsetUrl"/> is set. Default is "all": the union
    /// is still the best table when no dump names the running build.
    /// </summary>
    public string OffsetSource { get; set; } = "all";

    /// <summary>URL of a user-supplied offset table (JSON or HPP), used when
    /// OffsetSource is "custom".</summary>
    public string CustomOffsetUrl { get; set; } = "";

    /// <summary>
    /// Match the table to the installed Roblox build. On = a dump that names
    /// your client beats any other, whatever the timestamps say — this is what
    /// prevented the 13,733-key mix above from EVER happening. Off restores
    /// the old "freshest dump wins" ordering (kept for when every dump is
    /// stale), which is why it is a switch rather than a hard rule.
    /// </summary>
    public bool PreferClientVersion { get; set; } = true;

    /// <summary>
    /// The Roblox build the current offset table was dumped for, as recorded
    /// by the last successful fetch/import and persisted so a restart knows
    /// what the table is for. Mirrors <see cref="Zox.Core.Offsets.OffsetManager.TableClientVersion"/>.
    /// Empty when the table's origin is unknown (older cache, merged imports).
    /// </summary>
    public string OffsetTableClientVersion { get; set; } = "";

    /// <summary>
    /// Schema of the cached flag offset table. Version 2 means the table was
    /// fetched with duplicate-address filtering (the 2026-12-17 88aa board
    /// table had 4,225 flags on shared wrong addresses). A cache from an older
    /// build is refreshed once even when its build stamp matches the client.
    /// </summary>
    public const int FlagOffsetsSchemaVersion = 3;
    public int FlagOffsetsSchema { get; set; } = 0;

    /// <summary>Inject automatically when Roblox appears.</summary>
    public bool AutoInject { get; set; } = false;

    /// <summary>
    /// Listfix test mode. While on, the automatic paths stay quiet so a crashed-
    /// list bisect can be run by hand: auto-inject, the post-launch inject, the
    /// flag proxy (launch file) and auto mini/close after launch are all paused,
    /// and Zox stays on the Listfix page.
    /// </summary>
    public bool ListFixTestMode { get; set; } = false;

    /// <summary>Auto-inject actually armed: on, and not paused by Listfix test mode.</summary>
    public bool AutoInjectActive => AutoInject && !ListFixTestMode;

    /// <summary>
    /// Which log lines the Logs page shows by default: "all", "injection"
    /// (flag injection, offsets, watcher), "errors", or "debug". One of
    /// <see cref="LogFilterIds"/>; anything else falls back to "all" so a
    /// hand-edited settings.json can never blank the page.
    /// </summary>
    public string LogsFilter { get; set; } = "all";

    /// <summary>The closed vocabulary <see cref="LogsFilter"/> draws from.</summary>
    public static readonly string[] LogFilterIds = ["all", "injection", "errors", "debug"];

    /// <summary>Display labels for <see cref="LogFilterIds"/>, same order.</summary>
    public static readonly string[] LogFilterLabels =
        ["All", "Flag injection", "Errors", "Debug"];

    /// <summary>The label for a filter id, for the settings page.</summary>
    public static string LogFilterLabel(string id)
    {
        int i = Array.IndexOf(LogFilterIds, id);
        return i >= 0 ? LogFilterLabels[i] : LogFilterLabels[0];
    }

    // ---- launcher (populated in later phases) ----
    /// <summary>Selected install id: "roblox", a managed install's folder id, or "custom".</summary>
    public string LaunchSource { get; set; } = "roblox";

    /// <summary>Custom RobloxPlayerBeta.exe path when LaunchSource == "custom".</summary>
    public string CustomRobloxPath { get; set; } = "";

    // ---- appearance/skin ----
    /// <summary>
    /// Which appearance the windows use: "pure" (the default) is the flat pure
    /// black Precision Dark canvas with no artwork; "image" layers the chosen
    /// background image under a scrim at <see cref="BackgroundOpacity"/> and
    /// <see cref="BackgroundBlur"/>. Unknown values normalize to "pure" so a
    /// hand-edited file can never leave a window with no usable appearance.
    /// </summary>
    public string AppearanceMode { get; set; } = AppearanceModes.Pure;

    /// <summary>
    /// User-chosen window background image. Empty (the default) means "use the
    /// background shipped with the app". A relative path is resolved against
    /// <see cref="AppPaths.Root"/>, so a skin picked later survives the original
    /// file being moved or deleted from wherever it was browsed from.
    /// </summary>
    public string BackgroundImagePath { get; set; } = "";

    /// <summary>
    /// How strongly the background shows through, 0..1. The shipped artwork is
    /// bright enough to fight the foreground text, so the default is well under
    /// half. Set to 0 for a flat window.
    /// </summary>
    public double BackgroundOpacity { get; set; } = 0.35;

    /// <summary>
    /// Gaussian blur radius in pixels applied to the background image only
    /// (never to the UI over it). 0 = sharp. Clamped to 0..40.
    /// </summary>
    public double BackgroundBlur { get; set; } = 8;

    /// <summary>
    /// Overlay tint laid over the background image (and under the whole UI),
    /// as a hex colour like <c>#0B0B0D</c>. The UI is transparent, so this is
    /// the only thing that dims the artwork behind text.
    /// </summary>
    public string BackgroundTint { get; set; } = "#0B0B0D";

    /// <summary>How strong the overlay tint is, 0..1. 0 = no tint at all.</summary>
    public double BackgroundTintOpacity { get; set; } = 0.55;

    /// <summary>The closed vocabulary <see cref="AppearanceMode"/> draws from.</summary>
    public static class AppearanceModes
    {
        public const string Pure = "pure";
        public const string Image = "image";

        public static readonly string[] All = [Pure, Image];

        public static bool IsKnown(string? value) =>
            value is Pure or Image;
    }

    // ---- motion ----
    /// <summary>
    /// Master switch for every animation in the app.
    ///
    /// Off means pages swap instantly and windows appear already resolved. It
    /// is a real user need — animation-sickness, and plain preference — so it
    /// has to be a setting rather than a build flag. Turning it off must leave
    /// every element fully visible: see <c>Motion.Enter</c>, which is where
    /// the trap lives.
    /// </summary>
    public bool AnimationsEnabled { get; set; } = true;

    /// <summary>
    /// How long one transition takes, in milliseconds.
    ///
    /// A single knob rather than per-effect timings: the whole point of
    /// <c>Motion</c> is that every window and page speaks the same timing, and
    /// splitting it per effect is how three copies of the same stagger table
    /// drift apart. Clamped to something that still reads as motion.
    /// </summary>
    public int AnimationDurationMs { get; set; } = 560;

    // ---- stream mode (privacy for streaming/casting) ----

    /// <summary>
    /// Hide sensitive file paths and internal details when enabled.
    /// Used when streaming or casting the app to avoid exposing
    /// internal Windows paths like %LOCALAPPDATA%\Zox.
    /// </summary>
    public bool StreamMode { get; set; } = false;

    // ---- notifications ----

    /// <summary>
    /// Show a toast in the corner after an action — an injection result, a
    /// save, an import.
    ///
    /// Off by default and opt-in on purpose: the toast repeats what the page's
    /// status line already says in more detail, and a card that slides over the
    /// Flag Manager table is a matter of taste, not a fix. Every call site stays
    /// wired and <c>ToastHost.Show</c> is the single gate, so turning this on
    /// is all it takes to see them.
    /// </summary>
    public bool ToastsEnabled { get; set; } = false;

    // ---- launch behaviour ----------------------------------------------
    //
    // Launch options. These are
    // stored now and honoured by the launcher as it is wired up; a setting that
    // is persisted but not read yet is still better than one that is not
    // persisted at all, because Normalize() and the settings page then have
    // something real to validate.

    /// <summary>
    /// Write the saved flag list into the install's
    /// ClientSettings\ClientAppSettings.json before launching. The client
    /// reads that file at startup, so the flags are in effect before any
    /// injection — and on a build with a stale offset table, they are the
    /// only path that works.
    /// </summary>
    public bool LaunchFlagsEnabled { get; set; } = false;

    /// <summary>
    /// Close the Zox hub the moment Roblox is launched, instead of leaving it
    /// on screen behind the game while it starts.
    /// </summary>
    public bool DisableBackgroundWindow { get; set; } = false;

    /// <summary>Hand the screen to mini mode after a launch.</summary>
    public bool AutoMiniAfterLaunch { get; set; } = true;

    /// <summary>Hide every window to the tray after a launch, so the game
    /// has the whole screen. The process keeps running (hooks, auto-inject).</summary>
    public bool AutoCloseAfterLaunch { get; set; } = false;

    /// <summary>Show the notification-area icon while Zox runs.</summary>
    public bool TrayIconEnabled { get; set; } = true;

    // ---- performance ---------------------------------------------------
    //
    // FPS cap via GlobalBasicSettings_13.xml (the file Roblox actually reads).
    /// The FastFlag DFIntTaskSchedulerTargetFps is deprecated — Roblox now
    /// reads the cap from this XML file on startup and when it changes.
    /// When OFF, no file edit is made and Roblox uses its built-in default.
    /// </summary>
    public bool FpsUncapEnabled { get; set; } = false;

    /// <summary>
    /// Target FPS to write to GlobalBasicSettings_13.xml when enabled.
    /// 0 or >= 1000 = uncapped. 60 is the Roblox default.
    /// Only used when <see cref="FpsUncapEnabled"/> is true.
    /// </summary>
    public int FpsUncapTarget { get; set; } = 9999;

    /// <summary>
    /// Kill RobloxCrashHandler.exe once Roblox is up. It sits there holding a
    /// report open if the client ever does crash; most people never want it.
    /// </summary>
    public bool DisableRobloxCrashHandler { get; set; } = false;

    /// <summary>
    /// Windows scheduling priority for the Roblox process. Higher gets the
    /// client more CPU when something else is competing.
    ///
    /// REALTIME IS DELIBERATELY ABSENT. A realtime Roblox starves the compositor
    /// and can make the whole desktop stutter — including the game you are
    /// trying to play — so the list stops at High.
    /// </summary>
    public string RobloxPriority { get; set; } = "High";

    /// <summary>
    /// Which Roblox deployment channel the installed client tracks:
    /// "production" (default) or a beta channel such as "zlive". Changing it is
    /// an install, not a toggle — see Settings → Launch → Roblox channel.
    /// </summary>
    public string RobloxChannel { get; set; } = DeploymentChannel.Production;

    /// <summary>
    /// Check github.com/Tcpzox/Zox at launch and install a newer release in
    /// place. On by default; the Updates page can turn it off and update by
    /// hand instead.
    /// </summary>
    public bool AutoUpdateEnabled { get; set; } = true;

    // ---- activity / Discord --------------------------------------------

    /// <summary>
    /// Push Discord Rich Presence. Off by default: it needs a Discord
    /// application id the user owns, so it cannot work out of the box.
    /// </summary>
    public bool DiscordPresenceEnabled { get; set; } = false;

    /// <summary>
    /// The Discord application whose name appears on the profile. Digits only;
    /// empty disables presence. Not a secret — a client id is public.
    /// </summary>
    public string DiscordClientId { get; set; } = "";

    // ---- cleaner ---------------------------------------------------------
    //
    // Disk cleaning. The age is a single knob the three
    // "delete older than" toggles share, rather than a per-category number.

    /// <summary>
    /// How old a file must be before the cleaner will delete it:
    /// "After 1 Hour", "After 1 Day", "After 1 Week", "After 1 Month", or
    /// "Never". Shared by cache, logs and Zox's own logs.
    /// </summary>
    public string CleanerMaxAge { get; set; } = "After 1 Day";

    /// <summary>Let the cleaner delete Roblox's cache.</summary>
    public bool CleanerCache { get; set; } = true;

    /// <summary>Let the cleaner delete Roblox's log files.</summary>
    public bool CleanerLogs { get; set; } = true;

    /// <summary>Let the cleaner delete Zox's own log files.</summary>
    public bool CleanerZoxLogs { get; set; } = true;

    // ---- snap tap --------------------------------------------------------

    /// <summary>
    /// The opposite-direction pair of keys cancels: holding A and D together
    /// moves you nowhere instead of strafing. Which keys pair up is below.
    /// </summary>
    public bool SnapTapEnabled { get; set; } = false;

    /// <summary>
    /// What happens while two keys from one group are held. "Last key wins" is
    /// the standard snaptap behaviour — releasing either releases the pair.
    /// </summary>
    public string SnapTapPriority { get; set; } = "Last key wins (Snap Tap)";

    /// <summary>
    /// Which keys are paired, comma-separated groups with space-separated keys
    /// inside, e.g. <c>"A D, W S"</c>. Parsed by <see cref="SnapTapGroups"/>.
    /// </summary>
    public string SnapTapKeyGroups { get; set; } = "A D, W S";

    // ---- auto clicker ----------------------------------------------------

    /// <summary>
    /// Send left clicks until the hotkey is pressed again, or only while it is
    /// held. Off by default: a clicker that woke up because a game binding
    /// collided with the hotkey would be worse than no clicker.
    /// </summary>
    public bool AutoClickerEnabled { get; set; } = false;

    /// <summary>Virtual-key code of the on/off hotkey. F6 unless changed.</summary>
    public int AutoClickerHotkey { get; set; } = Input.AutoClicker.DefaultHotkey;

    /// <summary>
    /// "Press to start and stop" or "Click while held" — see
    /// <see cref="Input.AutoClickerModes"/>.
    /// </summary>
    public string AutoClickerMode { get; set; } = Input.AutoClickerModes.Toggle;

    /// <summary>Clicks per second, 1-100.</summary>
    public int AutoClickerCps { get; set; } = Input.AutoClicker.DefaultCps;

    // ---- key macro -------------------------------------------------------

    /// <summary>One hotkey turns the key macro on and off. Off by default: a
    /// macro that wakes up on a game binding is worse than no macro.</summary>
    public bool KeyMacroEnabled { get; set; } = false;

    /// <summary>Virtual-key code of the on/off hotkey. F7 unless changed.</summary>
    public int KeyMacroHotkey { get; set; } = Input.KeyMacro.DefaultHotkey;

    /// <summary>The key the macro presses. E unless changed.</summary>
    public int KeyMacroVirtualKey { get; set; } = Input.KeyMacro.DefaultKey;

    /// <summary>"Keyboard key", "Left mouse" or "Right mouse" — see
    /// <see cref="Input.KeyMacroTargets"/>.</summary>
    public string KeyMacroTarget { get; set; } = Input.KeyMacroTargets.DefaultLabel;

    /// <summary>"Hold, then release" or "Spam (tap)" — see
    /// <see cref="Input.KeyMacroModes"/>.</summary>
    public string KeyMacroMode { get; set; } = Input.KeyMacroModes.DefaultLabel;

    /// <summary>How long one hold stays down, in milliseconds.</summary>
    public int KeyMacroHoldMs { get; set; } = Input.KeyMacro.DefaultHoldMs;

    /// <summary>How often one press starts, in milliseconds.</summary>
    public int KeyMacroIntervalMs { get; set; } = Input.KeyMacro.DefaultIntervalMs;

    // ---- freeze -----------------------------------------------------------

    /// <summary>ARMED: the hotkey freezes and unfreezes the client. Nothing is
    /// suspended just because this is saved on.</summary>
    public bool FreezeEnabled { get; set; } = false;

    /// <summary>Virtual-key code of the freeze hotkey. F9 unless changed.</summary>
    public int FreezeHotkey { get; set; } = 0x78;

    /// <summary>Hold the hotkey or press it to toggle, per <see cref="Input.FreezeModes"/>.</summary>
    public string FreezeMode { get; set; } = Input.FreezeModes.DefaultLabel;

    /// <summary>Resume automatically after this many seconds. 0 = never.
    /// A client left frozen cannot time out or answer the server, so a
    /// deadline is the default and the switch says so.</summary>
    public int FreezeAutoUnfreezeSeconds { get; set; } = 9;

    // ---- noclip ----------------------------------------------------------

    /// <summary>Let the local character walk through walls. Needs a
    /// BasePart.CanCollide entry in the loaded offset table; without one the
    /// switch reports that instead of pretending.</summary>
    public bool NoclipEnabled { get; set; } = false;

    // ---- aimbot ----------------------------------------------------------

    /// <summary>
    /// Aim at other players while the hotkey is down. Off by default: this is
    /// the one switch in Zox that cannot be undone by turning it off, because
    /// of what it does to the other players in the game.
    /// </summary>
    public bool AimbotEnabled { get; set; } = false;

    /// <summary>Virtual-key code. VK 2 is the right mouse button — the
    /// conventional aim key, and one the game already uses for camera zoom.</summary>
    public int AimbotHotkey { get; set; } = 0x02;

    /// <summary>"Hold" or "Press to toggle" — see <see cref="Cheats.AimModes"/>.</summary>
    public string AimbotMode { get; set; } = Cheats.AimModes.Hold;

    /// <summary>Which bone to aim at — see <see cref="Cheats.AimParts"/>.</summary>
    public string AimbotTargetPart { get; set; } = Cheats.AimParts.Head;

    /// <summary>Pixel radius around the cursor a target must be inside.</summary>
    public float AimbotFov { get; set; } = 150f;

    /// <summary>Off means "aim at whatever is nearest, anywhere on screen".</summary>
    public bool AimbotUseFov { get; set; } = true;

    /// <summary>1 = instant snap, higher = slower approach.</summary>
    public float AimbotSmoothing { get; set; } = 1f;

    public bool AimbotPrediction { get; set; } = false;

    /// <summary>Multiplier on one 60 Hz frame of lead time.</summary>
    public float AimbotPredictionFactor { get; set; } = 1f;

    /// <summary>Keep the locked bone until the key is pressed again, instead of
    /// re-picking the nearest target every tick.</summary>
    public bool AimbotHardLock { get; set; } = true;

    /// <summary>Follow whoever is nearest the cursor as they move, even while
    /// hard lock is on: the lock is dropped the moment a closer player enters
    /// the circle. Off keeps the lock's "same player until the key is pressed
    /// again" behaviour, and does nothing when hard lock itself is off.</summary>
    public bool AimbotAutoSwitch { get; set; } = false;

    // ---- esp -------------------------------------------------------------

    public bool EspEnabled { get; set; } = false;
    public bool EspBox { get; set; } = true;
    public bool EspName { get; set; } = true;
    public bool EspHealth { get; set; } = true;
    public bool EspDistance { get; set; } = true;
    public bool EspSkeleton { get; set; } = true;
    public bool EspTracers { get; set; } = false;
    public bool EspChams { get; set; } = false;

    /// <summary>Studs. Past 70 % of this the boxes fade, and they stop at the value.</summary>
    public int EspMaxDistance { get; set; } = 2000;

    /// <summary>Overlay redraw rate. 60 is plenty; higher only costs CPU.</summary>
    public int EspFps { get; set; } = 60;

    // ---- camera ----------------------------------------------------------

    /// <summary>Override the game's field of view, in degrees.</summary>
    public bool FovEnabled { get; set; } = false;
    public float FovDegrees { get; set; } = 90f;

    // ---- movement --------------------------------------------------------

    /// <summary>Write the local Humanoid's WalkSpeed. The game's own value is
    /// put back when this is switched off.</summary>
    public bool WalkSpeedEnabled { get; set; } = false;

    /// <summary>Studs per second, 8-64. Roblox walks at 16 by default, so this
    /// is a nudge and not a teleport — which also matters because a client-side
    /// speed change is exactly what server-side movement checks look for.</summary>
    public float WalkSpeedValue { get; set; } = 20f;

    /// <summary>Write the local Humanoid's JumpPower. Games that set a jump
    /// HEIGHT instead of a jump power ignore it, which is why the toggle says
    /// nothing happened rather than pretending.</summary>
    public bool JumpPowerEnabled { get; set; } = false;

    /// <summary>40-120. Roblox jumps at 50 by default, and a jump tall enough
    /// to skip geometry is the most obvious kind of divergence to detect.</summary>
    public float JumpPowerValue { get; set; } = 60f;

    /// <summary>Hold the local character in the air and move it with WASD,
    /// Space up and Ctrl down. Writes the root part's Primitive.Position and
    /// zeroes its velocity each tick; needs Primitive.Position in the loaded
    /// offset table.</summary>
    public bool FlyEnabled { get; set; } = false;

    /// <summary>Studs per second while flying. 10-200; 50 is a moderate hover.</summary>
    public float FlySpeed { get; set; } = 50f;

    /// <summary>Brighten the world and remove fog and shadows by writing the
    /// Lighting service's brightness, ambient colours, fog end and shadow flag.
    /// The originals are put back when this is switched off.</summary>
    public bool FullbrightEnabled { get; set; } = false;

    /// <summary>Scale every other player's parts by <see cref="HitboxScale"/>.
    /// Originals are saved per part and restored when this is switched off.</summary>
    public bool HitboxExpanderEnabled { get; set; } = false;

    /// <summary>1-500. The rival default is 4; 1 writes the game's own sizes.</summary>
    public float HitboxScale { get; set; } = 4f;

    /// <summary>Request the local Humanoid's jump every tick so the character
    /// keeps jumping while in the air. Needs Humanoid.Jump in the loaded table.</summary>
    public bool InfiniteJumpEnabled { get; set; } = false;

    // ---- network ---------------------------------------------------------

    /// <summary>ARMED, not "currently blocked": the switch blocks traffic for a
    /// burst of <see cref="LagSwitchSeconds"/> each time the hotkey is pressed,
    /// then turns itself off. Blocking on a saved toggle meant a launch after a
    /// crash could come up firewalled.
    /// Implemented as a per-program Windows Firewall rule, so nothing is injected
    /// and every transport is covered.</summary>
    public bool LagSwitchEnabled { get; set; } = false;

    /// <summary>How long one press blocks traffic, in seconds. The whole point is
    /// that it ends by itself: a switch left on is "the game broke".</summary>
    public int LagSwitchSeconds { get; set; } = 3;

    /// <summary>Virtual-key code that starts (or ends early) a lag burst while
    /// playing. F8 by default; 0 means no hotkey.</summary>
    public int LagSwitchHotkey { get; set; } = 0x77;

    // ---- community board ------------------------------------------------

    /// <summary>
    /// Address of the community board API
    /// (services/community-board). An empty or invalid value falls back to the
    /// live board in Normalize so a hand-edited settings.json cannot leave
    /// every page call talking to nowhere.
    /// </summary>
    public string CommunityBoardUrl { get; set; } = Community.CommunityClient.DefaultBaseUrl;

    /// <summary>
    /// Owner admin key. Empty (default) hides the owner tools. Stored in
    /// settings.json on this machine only; never sent to the board except in
    /// admin requests.
    /// </summary>
    public string CommunityAdminKey { get; set; } = "";

    // ---- flag proxy ------------------------------------------------------

    /// <summary>
    /// Set flags without touching process memory: the client's own
    /// ClientAppSettings.json and its flag cache are kept in step while this is
    /// on, and the previous launch file is put back when it is switched off.
    ///
    /// The name is historical — this used to be an HTTPS proxy. The client
    /// rejects a locally signed certificate (its log: TlsVerificationFail), so
    /// the network path could only stop Roblox from starting; the file path is
    /// what the client actually honours. See FlagProxyHost.
    /// </summary>
    public bool FlagProxyEnabled { get; set; } = false;

    /// <summary>Clamp out-of-range values back into safe bounds.</summary>
    public void Normalize()
    {
        BoolSize = 4;
        ProxyDelayMs = Math.Clamp(ProxyDelayMs, 0, 1000);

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

        if (FreezeHotkey is < 0 or > 0xFF)
            FreezeHotkey = 0x78;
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
        // StreamMode is a simple bool with no normalization needed.
    }

    /// <summary>Digits only, at most 32 — a Discord application id, or nothing.</summary>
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
