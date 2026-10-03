using Zox.Core.Flags;
using Zox.Core.Injection;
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
/// so an auto-inject firing while the owner is clicking Inject on FastFlags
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

    /// <summary>
    /// Raised when Roblox starts or stops, or the client is replaced. Fires on
    /// the watcher's background thread \u2014 marshal before touching UI.
    /// </summary>
    public static event Action<bool, uint>? RobloxStatusChanged;

    /// <summary>The shared engine. Created on first use, never disposed.</summary>
    public static InjectionService Service
    {
        get
        {
            lock (Sync)
            {
                return _service ??= new InjectionService(Offsets, App.Log);
            }
        }
    }

    /// <summary>
    /// The shared offset table. Fetching into it is what "Update Offsets" does,
    /// and it has to be the same instance the engine resolves against or a
    /// refresh would land nowhere.
    /// </summary>
    public static OffsetManager Offsets => _offsets ??= new OffsetManager(log: App.Log);

    /// <summary>True when the engine is attached to a live client right now.</summary>
    public static bool IsAttached => _service is { } s && s.IsAttached;

    /// <summary>Roblox's pid, or 0 when it is not running.</summary>
    public static uint Pid => _service?.Pid ?? 0;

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

            watcher.Start();
            App.Log.Info("injection: watcher started");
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
                w.AutoInjectEnabled = settings.AutoInject;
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
            return await Service.InjectAsync(flags, progress, App.Settings.BoolSize, ct)
                .ConfigureAwait(false);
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
            }
            catch (Exception ex)
            {
                App.Log.Error($"injection: attach on start failed \u2014 {ex.Message}");
            }
        }

        RobloxStatusChanged?.Invoke(running, pid);
    }

    /// <summary>
    /// What *Inject automatically* actually does. Loads the saved flag list
    /// fresh \u2014 the one on disk, not whatever a page happens to be holding \u2014
    /// and writes every pending flag.
    /// </summary>
    private static async Task AutoInjectAsync()
    {
        if (!App.Settings.AutoInject)
            return;

        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var store = new FlagStore();
            store.Load();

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

            // Freshly loaded entries are all Pending, which is exactly what
            // InjectAsync filters on.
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
}