using Zox.Core.Deployment;
using Zox.Core.Offsets;

namespace Zox.Core.Storage;

public sealed partial class ZoxSettings
{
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

    // ---- multi account --------------------------------------------------
    /// <summary>
    /// Hold ROBLOX_singletonMutex while Zox runs and release every client's
    /// ROBLOX_singletonEvent before a Multi launch, so several clients can
    /// run at once. On by default: the Multi tab's launches depend on it.
    /// </summary>
    public bool MultiInstanceEnabled { get; set; } = true;

    /// <summary>Seconds between account launches on the Multi tab (0..60).</summary>
    public int MultiLaunchDelaySeconds { get; set; } = 8;

    /// <summary>Last Place ID or game link typed on the Multi tab.</summary>
    public string MultiLastTarget { get; set; } = "";

    /// <summary>Last Job ID typed or copied from a running client on the Multi tab.</summary>
    public string MultiLastJobId { get; set; } = "";

    /// <summary>
    /// Soft working-set target in MiB for clients launched from the Multi tab
    /// (0 = off). A background trimmer pages idle memory out when the client
    /// sits above the number; it is not a hard commit cap.
    /// </summary>
    public int MultiRamTargetMb { get; set; } = 0;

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

    // ---- item desync -----------------------------------------------------

    /// <summary>ARMED: hold the hotkey with Roblox focused to rapidly tap the
    /// selected hotbar slot so the client and server disagree about the held
    /// item. A pure input macro - no memory or network writes.</summary>
    public bool ItemDesyncEnabled { get; set; } = false;

    /// <summary>Virtual-key code of the item desync hotkey. F5 unless changed;
    /// 0 means no hotkey is bound.</summary>
    public int ItemDesyncHotkey { get; set; } = Input.ItemDesync.DefaultHotkey;

    /// <summary>Hotbar slot whose number key is tapped while held, 0-9. 5 by default.</summary>
    public int ItemDesyncSlot { get; set; } = Input.ItemDesync.DefaultSlot;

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

    // ---- target filters ----------------------------------------------------

    /// <summary>Comma-separated player name fragments the aimbot and triggerbot
    /// never pick (case-insensitive). Empty means no name filter.</summary>
    public string TargetIgnoreNames { get; set; } = "";

    /// <summary>Studs from the camera; 0 means no distance limit. Applies to
    /// both the aimbot and the triggerbot.</summary>
    public int TargetMaxDistance { get; set; } = 0;

    // ---- triggerbot -------------------------------------------------------

    /// <summary>Click the left mouse button while a player is under the
    /// crosshair (inside <see cref="TriggerbotRadius"/>). External input only:
    /// same player read as the aimbot, then SendInput.</summary>
    public bool TriggerbotEnabled { get; set; } = false;

    /// <summary>F2 unless changed; 0 means no hotkey.</summary>
    public int TriggerbotHotkey { get; set; } = Cheats.Triggerbot.DefaultHotkey;

    /// <summary>"Hold the key" or "Press to toggle" - <see cref="Input.HotkeyModes"/>.</summary>
    public string TriggerbotMode { get; set; } = Input.HotkeyModes.Hold;

    /// <summary>Which part of the target is checked against the cursor.</summary>
    public string TriggerbotPart { get; set; } = Cheats.AimParts.Head;

    /// <summary>Pixel radius around the cursor, 0-100.</summary>
    public float TriggerbotRadius { get; set; } = Cheats.Triggerbot.DefaultRadius;

    /// <summary>Minimum time between clicks, 50-1000 ms.</summary>
    public int TriggerbotCooldownMs { get; set; } = Cheats.Triggerbot.DefaultCooldownMs;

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

    /// <summary>Draw tracers from the centre of the client instead of the bottom edge.</summary>
    public bool EspTracersFromCenter { get; set; } = false;

    /// <summary>Small corner radar of nearby players rotated with the camera.</summary>
    public bool EspRadar { get; set; } = false;
    public int EspRadarRange { get; set; } = Cheats.EspRadar.DefaultRange;

    /// <summary>Colour rule for player boxes: see <see cref="Cheats.EspColorRules"/>.</summary>
    public string EspColorRule { get; set; } = Cheats.EspColorRules.DefaultLabel;

    /// <summary>Name/distance labels for matching BaseParts in Workspace.</summary>
    public bool EspObjects { get; set; } = false;

    /// <summary>Comma-separated name fragments the object scan looks for. Empty = scan skipped.</summary>
    public string EspObjectFilter { get; set; } = "";
    public int EspObjectMaxDistance { get; set; } = 500;

    /// <summary>Compact clickable list of other players (name, distance, health).</summary>
    public bool EspPlayerList { get; set; } = false;

    // Optional per-feature toggle hotkeys (0 = none). Pressed with Roblox
    // focused they flip the feature's own switch; FeatureHotkeyHost owns them.
    public int EspHotkey { get; set; } = 0;
    public int FovHotkey { get; set; } = 0;
    public int NoclipHotkey { get; set; } = 0;
    public int FlyHotkey { get; set; } = 0;
    public int WalkSpeedHotkey { get; set; } = 0;
    public int JumpPowerHotkey { get; set; } = 0;
    public int FullbrightHotkey { get; set; } = 0;
    public int HitboxHotkey { get; set; } = 0;
    public int InfJumpHotkey { get; set; } = 0;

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

    /// <summary>
    /// Holds the local player's server position while the character keeps
    /// moving locally. Implemented with the bundled WinDivert driver: outbound
    /// movement payloads are dropped while small keep-alive packets pass, with
    /// a brief all-pass pulse on an interval so the session survives. The
    /// handle is closed when this goes off, the panic key fires, Roblox exits
    /// or Zox shuts down - no Windows Firewall rule is involved.
    /// </summary>
    public bool CharacterDesyncEnabled { get; set; } = false;

    /// <summary>F4 by default; 0 means no hotkey. Hold or toggle per
    /// <see cref="CharacterDesyncMode"/>.</summary>
    public int CharacterDesyncHotkey { get; set; } = 0x73;
    public string CharacterDesyncMode { get; set; } = Input.HotkeyModes.Toggle;

    /// <summary>Fake lag / ping spike: while active, every outbound Roblox UDP
    /// packet is held for <see cref="FakeLagDelayMs"/> ms and then sent in
    /// order through the same WinDivert engine as character desync. Needs
    /// administrator, like character desync.</summary>
    public bool FakeLagEnabled { get; set; } = false;
    public int FakeLagHotkey { get; set; } = Zox.Core.Network.FakeLag.DefaultHotkey;
    public string FakeLagMode { get; set; } = Input.HotkeyModes.Toggle;
    /// <summary>50-500 ms.</summary>
    public int FakeLagDelayMs { get; set; } = Zox.Core.Network.FakeLag.DefaultDelayMs;

    // ---- idle / auto-afk ---------------------------------------------------

    /// <summary>Nudge the mouse a couple of pixels every interval while Roblox
    /// is focused so AFK kickers do not drop the session. Pure input.</summary>
    public bool AutoAfkEnabled { get; set; } = false;
    /// <summary>Seconds between nudges, 30-3600.</summary>
    public int AutoAfkIntervalSeconds { get; set; } = 300;

    // ---- unfair presets ------------------------------------------------------

    /// <summary>Apply a saved Unfair preset automatically when a place it is
    /// bound to is joined. Off by default.</summary>
    public bool UnfairPresetAutoApply { get; set; } = false;

    // ---- quick launch / rejoin ------------------------------------------------

    /// <summary>Relaunch the last place and server when Roblox's log reports a
    /// disconnect, if the client is still running at the menu.</summary>
    public bool AutoRejoinEnabled { get; set; } = false;
    /// <summary>Seconds to wait after the disconnect before relaunching, 1-30.</summary>
    public int AutoRejoinDelaySeconds { get; set; } = 3;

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

}
