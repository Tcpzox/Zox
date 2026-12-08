using System.IO;
using System.Windows;
using System.Windows.Threading;
using Zox.App.Windows;
using Zox.Core.Flags;
using Zox.Core.Logging;
using Zox.Core.Storage;

namespace Zox.App;

public partial class App : Application
{
    public static EventSink Log { get; } = new();
    public static ZoxSettings Settings { get; private set; } = new();

    /// <summary>
    /// Set once the last real window has closed and shutdown has been asked for
    /// explicitly, so the handler below cannot run twice.
    /// </summary>
    private static bool _closingForGood;

    public App()
    {
        // A CLASS handler on Window.Loaded, registered before any window
        // exists: every window in the process is covered without each one
        // opting in. (Window.Closed is a plain CLR event, not a routed one, so
        // it cannot be caught this way — Loaded can, and it is where each
        // window gets its Closed subscription.)
        //
        // WHY THIS EXISTS. The ESP overlay is a WPF Window that is never closed
        // — it hides, and its OnClosing cancels a real close. That is correct
        // for the feature and fatal for the process: WPF's default
        // ShutdownMode is OnLastWindowClose, and a hidden overlay still counts
        // as an open window. So closing the hub left an invisible window alive
        // and Zox kept running in Task Manager forever (the owner's report), and
        // every relaunch stacked another process on top of the previous one.
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnWindowLoaded));
    }

    private static void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window || window is EspOverlayWindow)
            return;

        window.Closed -= OnWindowClosed;
        window.Closed += OnWindowClosed;
    }

    /// <summary>
    /// Shut the process down when the last window a person can see is gone.
    /// The overlay never counts: it is an implementation detail of the ESP.
    /// </summary>
    private static void OnWindowClosed(object? sender, EventArgs e)
    {
        if (_closingForGood || sender is EspOverlayWindow)
            return;

        var app = Current;
        if (app is null)
            return;

        foreach (Window window in app.Windows)
        {
            if (window is EspOverlayWindow)
                continue;
            if (window.IsVisible)
                return;                 // a real window is still on screen
        }

        _closingForGood = true;

        // Close the overlay for good first: it is the one window that would
        // otherwise refuse to close and keep the dispatcher alive.
        CheatHost.Stop();
        app.Shutdown();
    }

    /// <summary>
    /// Raised after settings are successfully written.
    ///
    /// The engine reads App.Settings live, but some settings only mean
    /// anything if something PUSHES them: the write engine's delay and verify
    /// flags are copied in rather than polled, and *Inject automatically* has
    /// to reach the watcher. Without a signal, turning either one on did
    /// nothing until the app was restarted — the change looked saved and was
    /// not in effect.
    /// </summary>
    public static event Action<ZoxSettings>? SettingsChanged;

    /// <summary>Fire <see cref="SettingsChanged"/>. Kept on this type because
    /// an event can only be raised from inside its declaring type.</summary>
    public static void RaiseSettingsChanged(ZoxSettings settings) =>
        SettingsChanged?.Invoke(settings);

    protected override void OnStartup(StartupEventArgs e)
    {
        InstallCrashHandlers();

        // ONE GUARD around all startup work. InstallCrashHandlers exists to keep
        // a RUNNING app alive; raised during startup it did the opposite of its
        // job — the hub window failed to load, the exception was swallowed, no
        // window was ever shown, and the process stayed in Task Manager forever
        // with nothing on screen. A startup failure must be visible and exit.
        try
        {
            StartupCore(e);
        }
        catch (Exception ex)
        {
            Log.Error($"startup: {ex}");
            ShowStartupFailure(ex);
            Shutdown(1);
        }
    }

    private void StartupCore(StartupEventArgs e)
    {
        // ORDER MATTERS. The file logger is subscribed and settings are loaded
        // BEFORE the hub is constructed, because the hub reads both as it
        // loads. (Before the startup window moved here, the window was created
        // by base.OnStartup via StartupUri; doing that first meant its log
        // lines were published before the file logger existed.) Do our init
        // first, then let the window appear last.
        var paths = AppPaths.Instance;
        paths.EnsureDirectories();

        Log.Event += (_, evt) => AppendLogFile(evt);

        var store = new SettingsStore();
        bool loadedOk = true;
        Settings = store.Load();
        if (!File.Exists(paths.SettingsFile))
            loadedOk = store.Save(Settings);

        Log.Info($"Zox started — data: {paths.Root}");
        // Which file the shared list actually bound to, and what it found. The
        // "my flags vanished" reports are only diagnosable if the log says which
        // path the store read — a shared store that bound to the wrong place
        // looks exactly like an empty list in every page.
        Log.Info($"flags: {FlagStore.Shared.Flags.Count} from {FlagStore.Shared.Path}"
                 + (FlagStore.Shared.LoadError is { } why ? $" ({why})" : ""));
        if (!loadedOk)
            Log.Warn("Could not write settings.json (permissions?)");

        // Before base.OnStartup, because that shows the first window and the
        // windows read the skin as they load.
        Skin.Load(Settings);

        // Snap Tap installs a keyboard hook, and a hook does not survive the
        // process that set it — so if the setting is on it has to be installed
        // again on every launch. SnapTapService.Apply is idempotent, so the
        // Settings toggle can call it too and the two never fight.
        SnapTapService.Apply(Settings);

        // Same story for the auto clicker's hotkey hook — rebind it every
        // launch, since a hook cannot outlive the process that set it.
        AutoClickerService.Apply(Settings);

        // One watcher for the process, and one injection engine behind it.
        // Until this existed, *Inject automatically* had no watcher to fire
        // it and every page built its own engine.
        InjectionHost.Start();

        // The external memory features (aimbot, ESP, camera FOV) and the flag
        // proxy. Both are off by default; starting the host only starts the
        // worker that watches for a client and for the settings to change.
        CheatHost.Start();
        FlagProxyHost.Start();

        // The lag switch is a firewall rule, and one left by a killed session
        // would look like "Roblox cannot connect". Clear it every launch: the
        // saved switch only ARMS the hotkey now — a burst ends by itself, so
        // nothing may be blocked just because Zox started.
        LagSwitch.Remove();

        // The hotkey works with every memory feature off — it is not part of the
        // cheat worker's loop.
        LagSwitchHost.Start();

        // Discord presence + play time ride on the same watcher, but on their
        // own thread: a stalled Discord pipe must never delay auto-inject.
        PresenceHost.Start();

        // One GitHub release check per launch, in the background. It never
        // blocks startup and never restarts the app under the user.
        UpdateHost.Start();

        // The cleaner's automatic half. The age combo and the cache/logs/zox
        // logs switches on Settings were saved, reloaded, and read by nothing:
        // the only code that touched them was the manual "Clean now" button,
        // so "After 1 Day" cleaned nothing on any day. That is the same shape
        // of bug as a priority box nothing applies.
        RunCleanerOnce();

        base.OnStartup(e);

        // StartupUri is deliberately NOT set in App.xaml. A XAML fault while
        // the hub loads would be raised from inside Application.DoStartup,
        // before any window exists — unreportable and unexitable. Creating and
        // showing the hub here makes a broken screen an error the user can see.
        var hub = new LauncherWindow();
        MainWindow = hub;
        hub.Show();
    }

    /// <summary>
    /// Say why startup failed and where the log is, then let OnStartup exit
    /// non-zero. A stock MessageBox is right here: the themed dialogs live in
    /// the very resource dictionary that may have failed to load.
    /// </summary>
    private static void ShowStartupFailure(Exception ex)
    {
        try
        {
            string log = Path.Combine(AppPaths.Instance.LogsDir,
                $"{DateTime.Now:yyyy-MM-dd}.log");
            MessageBox.Show(
                $"Zox could not open its launcher window.\n\n" +
                $"{ex.GetType().Name}: {ex.Message}\n\nDetails: {log}",
                "Zox could not start",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch
        {
            // No surface left to report on; the log line already has it.
        }
    }

    /// <summary>
    /// Last line of defence. A WPF UI fault kills the whole process by default,
    /// which is how a single bad page navigation took the app down three times
    /// with nothing in our own log — the exception only ever reached the Windows
    /// Event Log. Now every unhandled fault is written to our log first, shown
    /// to the user with the log path, and (for UI faults) swallowed so the rest
    /// of the app stays usable.
    /// </summary>
    private void InstallCrashHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error($"crash (UI): {args.Exception}");
            ReportToUser(args.Exception, handled: true);
            args.Handled = true;      // keep running; a launcher must not vanish
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Log.Error($"crash (background): {args.ExceptionObject}");
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error($"crash (unobserved task): {args.Exception}");
            args.SetObserved();       // do NOT escalate: a dead task is survivable
        };
    }

    /// <summary>Set while the crash reporter is up, so a fault raised by the
    /// dialog itself cannot bring it back round.</summary>
    private bool _reporting;

    /// <summary>
    /// Tell the user something went wrong and where to look. Never throws — a
    /// reporting path that can itself fail is worse than no reporting.
    ///
    /// Themed, not MessageBox. This is the last screen somebody may see of
    /// Zox, and a stock Win32 popup with its own grey chrome, its own title bar
    /// and OK in the system font does not look like Zox — it looks like a
    /// different program that interrupted. It is the only default dialog the
    /// app still had.
    /// </summary>
    private void ReportToUser(Exception? ex, bool handled)
    {
        try
        {
            string logPath = Path.Combine(AppPaths.Instance.LogsDir,
                $"{DateTime.Now:yyyy-MM-dd}.log");

            // No window yet, or already reporting: the log file is the record
            // and there is no surface to say it on.
            if (_reporting || MainWindow is not { IsLoaded: true } owner)
                return;

            _reporting = true;
            try
            {
                ConfirmDialog.Ask(
                    owner,
                    $"{ex?.GetType().Name}: {ex?.Message}\n\n" +
                    (handled ? "Zox will keep running." : "Zox has to close.") +
                    $"\n\nDetails: {logPath}",
                    "Zox hit a problem",
                    ConfirmDialog.Danger.Warning);
            }
            finally
            {
                _reporting = false;
            }
        }
        catch
        {
            // reporting must never take the app down
        }
    }

    /// <summary>
    /// Run the age-based cleaner once per launch, in the background.
    ///
    /// "Never" means never — the retention value is what decides, and a null
    /// cutoff asks for no deleting at all. Only files OLDER than the retention
    /// are touched, so a launch every day is not a launch that wipes the cache
    /// every day, and the offset table is protected inside the cleaner itself
    /// (see CacheCleaner.PruneZoxData).
    /// </summary>
    private static void RunCleanerOnce()
    {
        var settings = Settings;
        if (CleanerRetention.ToAge(settings.CleanerMaxAge) is null)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                var report = new CacheCleaner().PruneZoxData(settings);
                if (report.Files > 0 || report.Failed.Count > 0)
                    Log.Info($"cleaner: {report.Summary}");
            }
            catch (Exception ex)
            {
                // Best effort: a cleaner that cannot clean must never be a
                // reason the launcher does not start.
                Log.Warn($"cleaner: {ex.Message}");
            }
        });
    }

    /// <summary>Fire-and-forget file log; failures must never crash the app.</summary>
    private static void AppendLogFile(LogEvent evt)
    {
        try
        {
            var p = AppPaths.Instance;
            string file = Path.Combine(p.LogsDir,
                $"{DateTime.Now:yyyy-MM-dd}.log");
            File.AppendAllText(file,
                $"{evt.Timestamp:HH:mm:ss.fff} [{evt.Level}] {evt.Message}{Environment.NewLine}");
        }
        catch
        {
            // logging must never take the app down
        }
    }

    /// <summary>
    /// Called when the application is shutting down. Stop all background services
    /// so the process can exit cleanly.
    /// </summary>
    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            // Last-chance write-through for a value still focused in the Flag
            // Manager: losing focus is not guaranteed on shutdown. Only a
            // non-empty store is written — an empty one means the file did not
            // load, and saving that over a real list would be data loss.
            var flags = FlagStore.Shared;
            if (flags.Flags.Count > 0)
            {
                bool saved = flags.Save();
                Log.Info(saved
                    ? $"app: final flags save ({flags.Flags.Count})"
                    : "app: final flags save FAILED");
            }

            // Credit the open Roblox session before the watcher goes away.
            PresenceHost.Stop();

            // Stop the injection watcher (background thread)
            InjectionHost.Stop();

            // Stop the cheat worker and the ESP overlay, and put back the
            // hosts file / trust store the flag proxy changed.
            CheatHost.Stop();
            FlagProxyHost.Stop();

            // Never leave the client blocked after Zox is gone.
            LagSwitchHost.Stop();
            LagSwitch.Remove();
            Log.Info("app: cleanup complete, shutting down");
        }
        catch (Exception ex)
        {
            // The whole exception, not just its Message: this catch runs after
            // the proxy and the cheat worker are stopped, and a bare message
            // ("Object reference not set…") names neither the failing step nor the
            // line that failed, which is exactly what was needed and missing.
            Log.Error($"app: cleanup failed — {ex}");
        }
        finally
        {
            base.OnExit(e);
        }
    }
}
