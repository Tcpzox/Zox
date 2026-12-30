using Zox.Core.Deployment;
using Zox.Core.Memory;
using Zox.Core.Offsets;

namespace Zox.Core.Storage;

/// <summary>
/// User-adjustable settings. Defaults are a direct port of vanta_injector.py
/// DEFAULT_SETTINGS so behavior matches the proven v3.1 engine.
/// </summary>
public sealed partial class ZoxSettings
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

    /// <summary>VirtualProtectEx / NtProtect fallback when a plain write fails.</summary>
    public bool VpexBypass { get; set; } = true;

    /// <summary>
    /// Memory-write method id (see <see cref="InjectionMethods"/>): "auto",
    /// "ntwrite", "win32", "vpex", "ntprotect", or "syscall". Stored as an
    /// id so settings.json stays human-readable and Normalize can reject junk.
    /// </summary>
    public string InjectionMethod { get; set; } = InjectionMethods.DefaultId;

    /// <summary>Show the read-only diff preview before every Inject run.
    /// Off by default; the Preview button on Flag Manager is always available.</summary>
    public bool PreviewBeforeInject { get; set; } = false;

    /// <summary>Virtual-key code of the global panic key (Restore Everything).
    /// F10 by default; 0 disables the key.</summary>
    public int PanicHotkey { get; set; } = DefaultPanicHotkey;
    public const int DefaultPanicHotkey = 0x79;

    /// <summary>True once the first-run health check on the Test page has been
    /// run at least once; clears the first-run banner.</summary>
    public bool HealthCheckDone { get; set; } = false;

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

}
