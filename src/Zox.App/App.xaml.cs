using System.IO;
using System.Windows;
using System.Windows.Threading;
using Zox.Core.Logging;
using Zox.Core.Storage;

namespace Zox.App;

public partial class App : Application
{
    public static EventSink Log { get; } = new();
    public static ZoxSettings Settings { get; private set; } = new();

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

        // ORDER MATTERS. base.OnStartup() is what processes StartupUri and
        // SHOWS the launcher window, which fires its Loaded handler. Calling it
        // first meant the window's log lines were published before the file
        // logger was subscribed, so they went nowhere. Do our init first, then
        // let the window appear last.
        var paths = AppPaths.Instance;
        paths.EnsureDirectories();

        Log.Event += (_, evt) => AppendLogFile(evt);

        var store = new SettingsStore();
        bool loadedOk = true;
        Settings = store.Load();
        if (!File.Exists(paths.SettingsFile))
            loadedOk = store.Save(Settings);

        Log.Info($"Zox started — data: {paths.Root}");
        if (!loadedOk)
            Log.Warn("Could not write settings.json (permissions?)");

        // Before base.OnStartup, because that shows the first window and the
        // windows read the skin as they load.
        Skin.Load(Settings);

        // One watcher for the process, and one injection engine behind it.
        // Until this existed, *Inject automatically* had no watcher to fire
        // it and every page built its own engine.
        InjectionHost.Start();

        base.OnStartup(e);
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

    /// <summary>
    /// Tell the user something went wrong and where to look. Never throws — a
    /// reporting path that can itself fail is worse than no reporting.
    /// </summary>
    private void ReportToUser(Exception? ex, bool handled)
    {
        try
        {
            string logPath = Path.Combine(AppPaths.Instance.LogsDir,
                $"{DateTime.Now:yyyy-MM-dd}.log");

            MessageBox.Show(
                $"Something went wrong.\n\n{ex?.GetType().Name}: {ex?.Message}\n\n" +
                (handled ? "Zox will keep running.\n\n" : "Zox has to close.\n\n") +
                $"Details: {logPath}",
                "Zox", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch
        {
            // reporting must never take the app down
        }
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
}
