using System.IO;
using System.Windows;
using Zox.Core.Logging;
using Zox.Core.Storage;

namespace Zox.App;

public partial class App : Application
{
    public static EventSink Log { get; } = new();
    public static ZoxSettings Settings { get; private set; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var paths = AppPaths.Instance;
        paths.EnsureDirectories();

        // attach the file logger FIRST so the startup line is captured
        Log.Event += (_, evt) => AppendLogFile(evt);

        var store = new SettingsStore();
        bool loadedOk = true;
        Settings = store.Load();
        if (!File.Exists(paths.SettingsFile))
        {
            loadedOk = store.Save(Settings);
        }

        Log.Info($"Zox started — data: {paths.Root}");
        if (!loadedOk)
            Log.Warn("Could not write settings.json (permissions?)");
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
