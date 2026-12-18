using System.Windows;
using Zox.App.Windows;

namespace Zox.App;

/// <summary>
/// What Zox does to its own windows after Roblox has been started.
///
/// Three answers, in this order, so the settings cannot fight each other:
/// auto close wins (the process goes to the tray), then auto mini, then the
/// previous default — mini mode — because a launch already means "get out of
/// the way of the game".
/// </summary>
public static class WindowFlow
{
    /// <summary>Call AFTER the client process has started.</summary>
    public static void AfterLaunch()
    {
        var settings = App.Settings;

        // Listfix test mode keeps Zox where it is: no mini mode and no tray
        // hand-off after a launch, so the Listfix page stays in front while the
        // user restarts Roblox between parts.
        if (settings.ListFixTestMode)
        {
            App.Log.Info("launch: Listfix test mode — staying open");
            return;
        }

        if (settings.AutoCloseAfterLaunch)
        {
            App.Log.Info("launch: auto close — hiding to the tray");
            TrayIcon.HideWindows();
            return;
        }

        if (settings.AutoMiniAfterLaunch)
        {
            App.Log.Info("launch: auto mini mode");
            TrayIcon.HandOffToMini();
            return;
        }

        // No rule matched: stay where we are. The hub and the manager are
        // both valid places to wait for the client to finish loading.
        App.Log.Info("launch: staying open (auto mini and auto close are off)");
    }
}
