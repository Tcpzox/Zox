using System.Collections.Generic;
using System.IO;
using Zox.Core.Flags;
using Zox.Core.Injection;
using Zox.Core.Launch;
using Zox.Core.Memory;
using Zox.Core.Offsets;
using Zox.Core.Storage;

namespace Zox.App;

/// <summary>
/// The one place that owns an <see cref="InjectionService"/> and a
/// <see cref="RobloxWatcher"/> for the whole process.
///
/// Both existed in Zox.Core the entire time, fully unit-tested, and NEITHER
/// was ever constructed by the app \u2014 the only references were in tests. That
/// is why *Inject automatically* did nothing at all: there was no watcher to
/// notice Roblox starting, so nothing could ever fire. The setting was honest
/// about nothing.
///
/// It also fixes a second bug of the same shape. <c>FastFlagsPage</c> created
/// its own <see cref="InjectionService"/> and disposed it in <c>Unloaded</c>:
/// leave the page for Settings and come back, and the engine underneath you is
/// already disposed \u2014 injection silently did nothing on every visit after the
/// first. One shared service, owned by the process, cannot be disposed out from
/// under a page that is merely off-screen.
///
/// Everything that touches a process is serialised through <see cref="Gate"/>,
/// so an auto-inject firing while the user is clicking Inject on FastFlags
/// queues instead of racing: <see cref="InjectionService"/> is explicitly not
/// thread-safe and two workers would interleave writes.
/// </summary>
public static class InjectionHost
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly object Sync = new();

    private static OffsetManager? _offsets;
    private static InjectionService? _service;
    private static RobloxWatcher? _watcher;
    private static bool _applying;
    private static string? _cachedClientVersion;

    /// <summary>
    /// Raised when Roblox starts or stops, or the client is replaced. Fires on
    /// the watcher's background thread \u2014 marshal before touching UI.
    /// </summary>
    public static event Action<bool, uint>? RobloxStatusChanged;

    /// <summary>
    /// Raised after an automatic refresh replaced the offset table, so an open
    /// page can re-resolve its rows instead of showing "no offset" for flags
    /// that now resolve. Fires on a background thread.
    /// </summary>
    public static event Action? OffsetsUpdated;

    /// <summary>Tell listeners the offset table was replaced locally.</summary>
    public static void NotifyOffsetsUpdated() => OffsetsUpdated?.Invoke();

    /// <summary>The shared engine. Created on first use, never disposed.</summary>
    public static InjectionService Service
    {
        get
        {
            lock (Sync)
            {
                return _service ??= new InjectionService(Offsets, App.Log)
                {
                    // Live view of the user's skip list: adding a name on the
                    // Blacklist tab takes effect on the very next run, including
                    // auto-inject, without rebuilding the service.
                    IsBlacklisted = BlacklistStore.Shared.Contains,
                };
            }
        }
    }

    /// <summary>
    /// The shared offset table. Fetching into it is what "Update Offsets" does,
    /// and it has to be the same instance the engine resolves against or a
    /// refresh would land nowhere.
    /// </summary>
    public static OffsetManager Offsets
    {
        get
        {
            // Same lock as Service, and for the same reason. `??=` reads null,
            // constructs, then assigns; two threads (the watcher's background
            // thread and a page) could each build a manager, and a refresh that
            // landed in the loser would never reach the engine resolving against
            // the winner — the split this class exists to prevent. Monitor is
            // reentrant, so Service's getter calling this while holding Sync is
            // fine.
            lock (Sync)
            {
                if (_offsets is null)
                {
                    var localPaths = GetLocalOffsetPaths();
                    _offsets = new OffsetManager(log: App.Log, localSourcePaths: localPaths);
                }
                return _offsets;
            }
        }
    }

    /// <summary>
    /// Get paths to local offset files. Looks in the app's bundled resources
    /// and the user's local folder for offset JSON files.
    /// </summary>
    private static string[] GetLocalOffsetPaths()
    {
        var paths = new List<string>();

        // Check for local offsets in the user's local folder
        string localOffsetsPath = Path.Combine(AppPaths.Instance.Root, "local_offsets.json");
        if (File.Exists(localOffsetsPath))
            paths.Add(localOffsetsPath);

        return [..paths];
    }

    /// <summary>True when the engine is attached to a live client right now.</summary>
    public static bool IsAttached => _service is { } s && s.IsAttached;

    /// <summary>Roblox's pid, or 0 when it is not running.</summary>
    public static uint Pid => _service?.Pid ?? 0;

    /// <summary>
    /// The Roblox build GUID currently running, or empty if none.
    /// Cache is cleared when the launch source changes.
    /// </summary>
    public static string ClientVersion
    {
        get
        {
            if (_cachedClientVersion is not null)
                return _cachedClientVersion;

            var scanner = new BootstrapperScanner();
            var install = scanner.Resolve(App.Settings.LaunchSource,
                App.Settings.CustomRobloxPath);
            _cachedClientVersion = install?.VersionGuid ?? "";
            return _cachedClientVersion;
        }
    }

    /// <summary>
    /// Clear the cached client version so it can be re-detected.
    /// Needed when the user changes the launch source.
    /// </summary>
    public static void InvalidateClientVersion()
    {
        lock (Sync)
        {
            _cachedClientVersion = null;
        }
    }

    /// <summary>
    /// The URLs to fetch for the currently selected offset source.
    /// Returns the custom URL when source is "custom", otherwise the
    /// catalog URLs for the selected source.
    /// </summary>
    public static string[] ChosenOffsetUrls =>
        OffsetCatalog.UrlsFor(App.Settings.OffsetSource, App.Settings.CustomOffsetUrl);

    /// <summary>
    /// The fetch list for a build: the community flag table shared from another
    /// user's local dump comes FIRST, then the source chosen in Settings. After
    /// a Roblox update this is what lets one user's dump serve everyone else
    /// while the normal mirrors are still stale.
    /// </summary>
    public static string[] OffsetUrlsFor(string clientVersion)
    {
        var urls = CommunityFlagOffsets.UrlsFor(
            ChosenOffsetUrls, clientVersion, App.Settings.OffsetSource);
        if (urls.Length > ChosenOffsetUrls.Length)
            App.Log.Info($"offsets: trying the community flag table first for {clientVersion}");
        return urls;
    }

    /// <summary>
    /// Whether the client is up. Prefers the watcher's answer and falls back
    /// to a direct probe before the watcher has ever run.
    /// </summary>
    public static bool IsRunning
    {
        get
        {
            if (_watcher is { } w)
                return w.IsRunning;
            return ProcessLocator.FindPid() != 0;
        }
    }

    /// <summary>
    /// Start watching for Roblox and keep the engine's settings in step with
    /// the user's. Idempotent; safe to call from every window that opens.
    /// </summary>
    public static void Start()
    {
        lock (Sync)
        {
            if (_watcher is not null)
            {
                ApplySettings(App.Settings);
                return;
            }

            var watcher = new RobloxWatcher(App.Log);
            watcher.StatusChanged += OnStatusChanged;
            watcher.RobloxAppeared += AutoInjectAsync;

            _watcher = watcher;
            ApplySettings(App.Settings);

            // Every later save re-pushes, so toggling auto-inject takes effect
            // on the spot instead of at the next launch.
            App.SettingsChanged += OnSettingsChanged;

            // Initialize FPS cap manager if the setting is enabled
            if (App.Settings.FpsUncapEnabled)
                FpsCapManager.Start(App.Log);

            watcher.Start();
            App.Log.Info("injection: watcher started");
        }

        // Fire and forget: this is network work and the hub must not wait for
        // it. It only runs when the table is for another client build (or there
        // is none), so a normal launch makes no request at all.
        _ = Task.Run(() => EnsureOffsetsFreshAsync(TimeSpan.FromSeconds(30)));
    }

    /// <summary>
    /// The build that is installed RIGHT NOW, read fresh rather than from
    /// <see cref="ClientVersion"/>'s session cache: a Roblox update can land
    /// while Zox is open, and the cached GUID would then say the old build and
    /// hide the very staleness this check exists to find.
    /// </summary>
    private static string InstalledClientVersion()
    {
        try
        {
            var install = new BootstrapperScanner().Resolve(App.Settings.LaunchSource,
                App.Settings.CustomRobloxPath);
            return install?.VersionGuid ?? "";
        }
        catch (Exception ex)
        {
            App.Log.Warn($"offsets: could not resolve the install — {ex.Message}");
            return "";
        }
    }

    private static int _offsetsRefresh;

    /// <summary>
    /// Fetch the offset table when it was not dumped for the installed client,
    /// instead of waiting for someone to press Update Offsets.
    ///
    /// WHY THIS EXISTS. Roblox moves every RVA in an update, and the table is
    /// stamped with the build it came from. Before this, an updated client met a
    /// stale table and every flag resolved to nothing — the user's job was to
    /// know that and press a button on another page first. Now importing flags
    /// and pressing Inject is enough: startup and the watcher's rising edge both
    /// check, and Inject waits for the check before writing.
    ///
    /// A failed or timed-out fetch changes nothing: <see cref="OffsetManager"/>" +
    /// " never clears a good table, so the last-good one keeps working and the log
    /// says why. Single-flight because startup, the watcher and Inject can all ask
    /// at the same moment.
    ///
    /// Returns true only when a fetch actually replaced the table.
    /// </summary>
    public static async Task<bool> EnsureOffsetsFreshAsync(TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        string client = InstalledClientVersion();
        bool schemaOld = App.Settings.FlagOffsetsSchema < ZoxSettings.FlagOffsetsSchemaVersion;

        if (!schemaOld &&
            !OffsetManager.NeedsRefreshFor(Offsets.TableClientVersion, client, Offsets.Count))
            return false;

        if (Interlocked.Exchange(ref _offsetsRefresh, 1) == 1)
            return false;                       // a check is already running

        try
        {
            App.Log.Info($"offsets: table is for " +
                         $"{(Offsets.TableClientVersion.Length > 0 ? Offsets.TableClientVersion : "no build")}, " +
                         $"client is {(client.Length > 0 ? client : "no build")} — updating automatically");

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(30));

            var (ok, message) = await Offsets.FetchAsync(force: true,
                urls: OffsetUrlsFor(client),
                clientVersion: App.Settings.PreferClientVersion ? client : null,
                ct: cts.Token).ConfigureAwait(false);

            if (!ok)
            {
                App.Log.Warn($"offsets: automatic update failed ({message}) — keeping the current table");
                return false;
            }

            string table = Offsets.TableClientVersion;
            if (!string.Equals(App.Settings.OffsetTableClientVersion, table,
                    StringComparison.Ordinal) || schemaOld)
            {
                App.Settings.OffsetTableClientVersion = table;
                App.Settings.FlagOffsetsSchema = ZoxSettings.FlagOffsetsSchemaVersion;
                new SettingsStore().Save(App.Settings);
            }

            App.Log.Ok($"offsets: auto-updated · {message}" +
                       (table.Length > 0 ? $" · for {table}" : ""));
            OffsetsUpdated?.Invoke();
            return true;
        }
        catch (OperationCanceledException)
        {
            App.Log.Warn("offsets: automatic update timed out — keeping the current table");
            return false;
        }
        catch (Exception ex)
        {
            App.Log.Warn($"offsets: automatic update failed — {ex.Message}");
            return false;
        }
        finally
        {
            Interlocked.Exchange(ref _offsetsRefresh, 0);
        }
    }

    /// <summary>
    /// Push the user's settings into the engine and the watcher. Called on
    /// every settings save, so ticking *Inject automatically* takes effect
    /// immediately instead of at the next launch.
    /// </summary>
    public static void ApplySettings(ZoxSettings settings)
    {
        if (settings is null || _applying)
            return;

        _applying = true;
        try
        {
            _service?.ApplySettings(settings);
            if (_watcher is { } w)
                w.AutoInjectEnabled = settings.AutoInjectActive;

            // Apply FPS cap setting if enabled
            if (settings.FpsUncapEnabled)
            {
                FpsCapManager.Start(App.Log);
                FpsCapManager.ApplyIfEnabled(settings);
            }
        }
        finally
        {
            _applying = false;
        }
    }

    /// <summary>
    /// Inject through the shared gate. This is what every caller \u2014 page or
    /// watcher \u2014 must use, so two runs can never overlap.
    /// </summary>
    public static async Task<InjectionProgress> InjectAsync(
        IReadOnlyList<FlagEntry> flags,
        IProgress<InjectionProgress>? progress = null,
        CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ApplySettings(App.Settings);

            // A Roblox update invalidates every RVA in the table, and the table
            // says which build it came from. Waiting here is what makes "import
            // flags, inject" work after an update without touching Update
            // Offsets — the first run gets the new table instead of writing
            // every flag into the old build's addresses. Bounded so a dead
            // network cannot hold the Inject button; the table we already have
            // is kept on failure.
            await EnsureOffsetsFreshAsync(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);

            var result = await Service.InjectAsync(flags, progress, App.Settings.BoolSize, ct)
                .ConfigureAwait(false);

            // Roblox spawns helper processes during start-up, so the tuning runs
            // again here rather than only on the watcher's edge.
            ApplyLaunchTuning();
            return result;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Undo through the same gate, for the same reason.</summary>
    public static async Task<int> UndoAsync(IProgress<InjectionProgress>? progress = null)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Service.UndoAsync(progress).ConfigureAwait(false);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Read-only preflight through the gate; writes nothing.</summary>
    public static async Task<InjectionPreflight> PreflightAsync(
        IReadOnlyList<FlagEntry> flags)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ApplySettings(App.Settings);
            return Service.Inspect(flags, App.Settings.BoolSize);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Read-only pre-inject diff preview through the gate; writes nothing.</summary>
    public static async Task<InjectionDiffReport> DiffAsync(IReadOnlyList<FlagEntry> flags)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ApplySettings(App.Settings);
            return Service.InspectDiff(flags, App.Settings.BoolSize);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Read-only diagnosis for one flag through the gate.</summary>
    public static async Task<InjectionDiagnosis> DiagnoseAsync(FlagEntry flag)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ApplySettings(App.Settings);
            return Service.Diagnose(flag, App.Settings.BoolSize, ClientVersion);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Attach through the gate and report the result for health checks.</summary>
    public static async Task<(bool Ok, string Message)> TryAttachAsync()
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ApplySettings(App.Settings);
            return Service.Attach()
                ? (true, $"Attached to Roblox (pid {Service.Pid}, base 0x{Service.ModuleBase:X})")
                : (false, "Roblox is not running.");
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Panic restore: stop re-asserting, drop queued writes, and put every
    /// captured flag baseline back. Runs under the same gate as Inject/Undo.
    /// </summary>
    public static async Task<int> RestoreEverythingAsync()
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            int restored = await Service.RestoreEverythingAsync().ConfigureAwait(false);
            App.Log.Ok($"panic: restored {restored} flag value(s), re-assert paused");
            return restored;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Test every selectable write method against one flag address with a
    /// separate handle. Writes the exact bytes already present back, so the
    /// value never changes; returns rows plus a target description.
    /// </summary>
    public static async Task<(IReadOnlyList<MethodTestRow> Rows, string Message)>
        TestWriteMethodsAsync(FlagEntry flag)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            uint pid = ProcessLocator.FindPid();
            if (pid == 0)
                return ([], "Roblox is not running - start the client to test live writes.");

            ulong? offset = App.Settings.FuzzyOffsets
                ? Offsets.ResolveFuzzy(flag.Name)
                : Offsets.Resolve(flag.Name);
            if (offset is null || offset.Value == 0)
                return ([], $"No offset for {flag.Name} - update the flag offsets first.");

            using var mem = new ProcessMemory(App.Log)
            {
                Method = InjectionMethod.Auto,
            };
            if (!mem.Attach(pid, retries: 2))
                return ([], $"Could not attach to Roblox (pid {pid}).");

            if (offset.Value >= mem.ModuleSize)
                return ([], $"Offset 0x{offset.Value:x} for {flag.Name} is outside Roblox - the table looks stale.");

            nuint address = mem.BaseAddress + (nuint)offset.Value;
            byte[]? original = mem.Read(address, 4);
            if (original is null)
                return ([], $"Address 0x{address:X} is not readable.");

            var rows = LiveMethodTester.Test(mem, address, original);
            App.Log.Ok($"method test: {flag.Name} @ 0x{address:X}, " +
                       $"{rows.Count(r => r.DirectOk)}/{rows.Count} direct ok, " +
                       $"{rows.Count(r => r.WithFallbackOk)}/{rows.Count} with fallback ok");
            return (rows,
                $"Tested {rows.Count} methods on {flag.Name} at 0x{address:X}. " +
                "The same 4 bytes were written back each time, so the value never changed.");
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Read one flag's live value through the gate.</summary>
    public static async Task<string?> ReadCurrentAsync(FlagEntry flag)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return Service.ReadCurrent(flag, App.Settings.BoolSize);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Restore one flag through the gate.</summary>
    public static async Task<bool> UndoOneAsync(FlagEntry flag)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Service.UndoOneAsync(flag).ConfigureAwait(false);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Attach if needed, reporting where we ended up. Never throws.</summary>
    public static string AttachAndDescribe()
    {
        try
        {
            ApplySettings(App.Settings);
            return Service.Attach()
                ? $"Attached to Roblox (pid {Service.Pid}, base 0x{Service.ModuleBase:X})"
                : "Roblox is not running.";
        }
        catch (Exception ex)
        {
            App.Log.Error($"injection: attach failed \u2014 {ex.Message}");
            return $"Could not attach to Roblox: {ex.Message}";
        }
    }

    // ------------------------------------------------------- launch tuning

    /// <summary>
    /// Apply the settings that describe how Roblox should behave while it runs:
    /// process priority, and whether the crash reporter and the untitled
    /// start-up window are dealt with.
    ///
    /// All three were switches on the Settings page with NOTHING reading them —
    /// <see cref="RobloxPriorityApplier"/> and <see cref="RobloxHousekeeper"/>
    /// existed in Core (and the priority one had tests) but no caller ever
    /// constructed them, so flipping a toggle wrote settings.json and changed
    /// nothing. Doing it on the watcher's rising edge covers every launch path —
    /// hub, manager, mini mode, or Roblox started by hand — in one place instead
    /// of four.
    ///
    /// Best effort by design: never throws, and a process that exits mid-pass is
    /// normal during a Roblox restart rather than a failure.
    /// </summary>
    private static void ApplyLaunchTuning()
    {
        var settings = App.Settings;

        try
        {
            if (settings.DisableRobloxCrashHandler || settings.DisableBackgroundWindow)
            {
                var report = new RobloxHousekeeper().Apply(
                    settings.DisableRobloxCrashHandler,
                    settings.DisableBackgroundWindow);

                if (report.DidAnything)
                    App.Log.Info($"launch: {report.Summary}");
            }

            var priority = new RobloxPriorityApplier().Apply(settings.RobloxPriority);
            if (priority.Changed > 0)
                App.Log.Info($"launch: {priority.Summary}");
        }
        catch (Exception ex)
        {
            App.Log.Warn($"launch: tuning failed — {ex.Message}");
        }
    }

    // ------------------------------------------------------------- watcher

    private static void OnSettingsChanged(ZoxSettings settings) => ApplySettings(settings);

    private static void OnStatusChanged(bool running, uint pid)
    {
        App.Log.Info(running
            ? $"injection: Roblox up (pid {pid})"
            : "injection: Roblox exited");

        // Re-attach on the rising edge so undo history and the engine's handle
        // follow the client rather than pointing at a dead process.
        if (running)
        {
            try
            {
                _ = Task.Run(() => Service.Attach());
                _ = Task.Run(ApplyLaunchTuning);

                // A client that appeared after a Roblox update is on a new
                // build; the offsets have to follow it, not the table we had.
                _ = Task.Run(() => EnsureOffsetsFreshAsync(TimeSpan.FromSeconds(30)));
            }
            catch (Exception ex)
            {
                App.Log.Error($"injection: attach on start failed \u2014 {ex.Message}");
            }
        }

        RobloxStatusChanged?.Invoke(running, pid);
    }

    /// <summary>
    /// What *Inject automatically* actually does: writes the saved list into
    /// the client that just appeared. The service resets stale per-client
    /// statuses when the PID changes, so a second launch in the same Zox
    /// session is not mistaken for "every flag was already written".
    /// </summary>
    private static async Task AutoInjectAsync()
    {
        if (!App.Settings.AutoInject)
            return;

        // Listfix test mode: Roblox restarts must NOT auto-inject the whole list,
        // or a bisect can never test one part in isolation.
        if (App.Settings.ListFixTestMode)
        {
            App.Log.Info("auto-inject: Listfix test mode is on — skipped");
            return;
        }

        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var store = FlagStore.Shared;

            if (store.Flags.Count == 0)
            {
                App.Log.Info("auto-inject: flag list is empty, nothing to do");
                return;
            }

            if (!Service.Attach())
            {
                App.Log.Warn("auto-inject: Roblox appeared but attach failed");
                return;
            }

            // Entries may still say OK from the previous Roblox process;
            // InjectAsync resets them when the PID differs from the last run.
            var result = await Service.InjectAsync(store.Flags, null, App.Settings.BoolSize)
                .ConfigureAwait(false);

            int ok = store.Flags.Count(f => f.Status == FlagStatus.Ok);
            App.Log.Ok($"auto-inject: {result.Completed}/{store.Flags.Count} attempted, {ok} OK");
        }
        catch (Exception ex)
        {
            // The watcher calls this fire-and-forget; an escaping exception
            // would be swallowed by a TaskScheduler and never logged.
            App.Log.Error($"auto-inject failed: {ex}");
        }
        finally
        {
            Gate.Release();
        }
    }


    /// <summary>
    /// Stop all background services and release resources. Call when the app exits.
    /// This is critical to prevent background threads from keeping the process alive.
    /// </summary>
    public static void Stop()
    {
        lock (Sync)
        {
            // Stop the Roblox watcher (background thread)
            if (_watcher is { } w)
            {
                try
                {
                    w.StatusChanged -= OnStatusChanged;
                    w.RobloxAppeared -= AutoInjectAsync;
                    w.Dispose();
                    App.Log.Info("injection: watcher stopped");
                }
                catch (Exception ex)
                {
                    App.Log.Warn($"injection: watcher stop failed — {ex.Message}");
                }
                _watcher = null;
            }

            // Unsubscribe from settings changes
            App.SettingsChanged -= OnSettingsChanged;

            // Stop FPS cap manager (file watcher + timer)
            try
            {
                FpsCapManager.Shutdown();
                App.Log.Info("injection: FPS cap manager shut down");
            }
            catch (Exception ex)
            {
                App.Log.Warn($"injection: FPS cap manager shutdown failed — {ex.Message}");
            }
        }
    }
}
