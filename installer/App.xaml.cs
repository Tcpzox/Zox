using System.IO;
using System.Windows;

namespace Zox.Setup;

/// <summary>
/// Setup host. Everything interesting lives in <see cref="MainWindow"/>; this
/// class only installs the crash-to-log safety net the main app has, because
/// an installer that dies mid-run without saying why is worse than one that
/// never started.
///
/// NO DEFAULT DIALOGS. This used to pop the stock Windows MessageBox on an
/// unhandled exception, which looked like a different program than the one
/// the design shipped — grey system chrome over a black Fluent window. Failures
/// are now reported inside the window, in the same ink ladder as everything
/// else, and always land in setup.log.
/// </summary>
public partial class App : Application
{
    /// <summary>
    /// Runs before any instance member, which is what makes the embedded
    /// WPF-UI copy loadable: the loader asks AssemblyResolve the first time a
    /// WPF-UI type is touched during XAML parsing, and that happens inside
    /// <see cref="Application"/>'s own start-up below.
    /// </summary>
    static App()
    {
        Payload.InstallResolver();
    }

    /// <summary>Best-effort log beside the installer. An installer log cannot
    /// go to %LOCALAPPDATA%\Zox\logs like the app's: until the install runs
    /// that folder may not exist, and after a wipe it is about to be deleted.</summary>
    public static void LogLine(string message)
    {
        try
        {
            File.AppendAllText(
                Path.Combine(Payload.BaseDirectory, "setup.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch
        {
            // logging must never take the installer down
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            LogLine("unhandled: " + args.Exception);

            // Say it in the window when there is one; otherwise there is no
            // surface to say it on and the log is the record.
            //
            // The cast is needed because Application.MainWindow is typed as
            // the base Window, and the type has to be named in full: inside
            // this class, a bare MainWindow is the property, not the class.
            if (MainWindow is Zox.Setup.MainWindow window && window.IsLoaded)
                window.ShowFailure(args.Exception);
            else
                LogLine("unhandled before the window existed - nothing to show");

            args.Handled = true;
        };

        base.OnStartup(e);

        // --selftest: construct the window OFF-SCREEN, run both render paths
        // and the runtime probe, write the result beside the exe and exit.
        // The shipped Zox-Setup.exe can be verified on any machine without a
        // window flashing up — the same reason NavProbe exists for the app.
        if (e.Args.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            var window = new MainWindow();          // never shown
            string result = window.SelfTest();
            File.WriteAllText(
                Path.Combine(Payload.BaseDirectory, "setup-selftest.txt"),
                result + Environment.NewLine);
            Shutdown();
            return;
        }

        // --install / --uninstall: do the thing with no window at all.
        //
        // The SAME window and the same methods the buttons call — one
        // implementation, so a headless install cannot drift from a click.
        // They exist so a release can be verified on a real machine without a
        // human ("clicking Install did nothing" is exactly the kind of bug a
        // green build does not catch), and so a script can install Zox.
        //
        // --uninstall KEEPS the user's data, like the sheet's default answer;
        // pass --uninstall-everything to wipe it as well.
        //
        // DOUBLE DASH ONLY, deliberately. `/uninstall` is what the
        // Add/Remove Programs entry and the Start Menu shortcut run, and that
        // one has to SHOW the window and ask its question — accepting a single
        // slash here would turn "Uninstall Zox" into a silent uninstall that
        // answers "keep my data" on the user's behalf and never says a word.
        bool HasFlag(string name) => e.Args.Any(a => a.StartsWith("--", StringComparison.Ordinal)
            && a.TrimStart('-').Equals(name, StringComparison.OrdinalIgnoreCase));

        bool headless = HasFlag("install") || HasFlag("uninstall")
                        || HasFlag("uninstall-everything");
        bool keepData = !HasFlag("uninstall-everything");

        if (headless)
        {
            var window = new MainWindow();          // never shown
            string result = HasFlag("install")
                ? window.SelfInstall()
                : window.SelfUninstall(keepData);

            File.WriteAllText(
                Path.Combine(Payload.BaseDirectory, "setup-result.txt"),
                result + Environment.NewLine);
            LogLine("headless: " + result);
            Shutdown();
            return;
        }

        // StartupUri used to do this; it is gone from App.xaml because the
        // selftest path must construct the window WITHOUT showing it.
        new MainWindow().Show();
    }
}
