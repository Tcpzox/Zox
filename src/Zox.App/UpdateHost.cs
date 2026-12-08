using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using Zox.Core.Storage;
using Zox.Core.Updates;

namespace Zox.App;

/// <summary>
/// Automatic updates from github.com/Tcpzox/Zox, checked once per launch.
///
/// The download and the swap happen in the background, without a dialog: being
/// asked to update the launcher before playing is noise. The restart is the one
/// thing the app cannot do on its own behalf, so the new build simply sits
/// installed with a toast and a line on Settings — it is used the next time Zox
/// starts. Nothing here ever interrupts a launch or a game.
///
/// A development build (an exe under a <c>bin</c> folder) never replaces
/// itself: dotnet run would overwrite the developer's own build.
/// </summary>
public static class UpdateHost
{
    private static readonly HttpClient Http = new()
    {
        // GitHub is a single small JSON request; a stalled network must not
        // leave a task hanging for the default 100 seconds.
        Timeout = TimeSpan.FromSeconds(30),
    };

    private static int _checking;

    /// <summary>"0.1.0", from the assembly.</summary>
    public static string CurrentVersion { get; } =
        (Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0)).ToString(3);

    /// <summary>What the last check found, in a sentence for the Updates page.</summary>
    public static string State { get; private set; } =
        "Updates are checked automatically at launch.";

    /// <summary>The newer version the last check found, or null if there is none.</summary>
    public static string? AvailableVersion { get; private set; }

    /// <summary>Raised whenever <see cref="State"/> changes (any thread).</summary>
    public static event Action? Changed;

    /// <summary>Called once from startup.</summary>
    public static void Start()
    {
        GitHubUpdater.CleanupOld(TargetExe, App.Log);

        if (App.Settings.AutoUpdateEnabled)
        {
            _ = CheckAsync();
        }
        else
        {
            SetState("Automatic updates are off — use “Update now” on the Updates page.");
        }
    }

    public static string TargetExe => Path.Combine(AppContext.BaseDirectory, "Zox.exe");

    /// <summary>
    /// Check GitHub for a newer release. <paramref name="install"/> decides
    /// whether finding one is enough to install it (the automatic path) or the
    /// page should offer it first (the manual path). Concurrent calls are
    /// ignored, so a button cannot double-download while the startup check is
    /// still running.
    /// </summary>
    public static Task CheckAsync(bool install = true) => RunAsync(install);

    /// <summary>"Update now": check, then install whatever is newer.</summary>
    public static Task InstallNowAsync() => RunAsync(install: true);

    private static async Task RunAsync(bool install)
    {
        if (Interlocked.Exchange(ref _checking, 1) == 1)
            return;

        try
        {
            SetState("Checking github.com/Tcpzox/Zox…");

            var updater = new GitHubUpdater(Http, App.Log);
            ReleaseInfo? release = await updater.GetLatestAsync();
            if (release is null)
            {
                SetState("Could not read the latest release from GitHub.");
                return;
            }

            string? newer = GitHubUpdater.NewerVersion(CurrentVersion, release);
            AvailableVersion = newer;

            if (newer is null)
            {
                SetState($"Up to date — {CurrentVersion} is the latest release.");
                App.Log.Info($"update: up to date ({CurrentVersion}, latest {release.Tag})");
                return;
            }

            if (!install)
            {
                SetState($"{newer} is available — press “Update to {newer}” to install it.");
                App.Log.Info($"update: {newer} is available");
                return;
            }

            if (!CanReplaceOwnExe(out string why))
            {
                SetState($"{newer} is available, but {why}.");
                App.Log.Info($"update: {newer} available; not installing — {why}");
                return;
            }

            UpdateAsset? asset = GitHubUpdater.PickAsset(release);
            if (asset is null)
            {
                SetState($"{newer} is out, but the release has no Zox executable.");
                App.Log.Warn($"update: release {release.Tag} has no .exe asset");
                return;
            }

            SetState($"Downloading {newer}…");
            string staged = await updater.DownloadAsync(
                asset,
                Path.Combine(AppPaths.Instance.CacheDir, "update"),
                new Progress<double>(fraction =>
                    SetState($"Downloading {newer} — {fraction:P0}")));

            // The swap copies a whole executable, and the awaits above resume
            // on the UI thread, so it runs off it: a 40 MB copy here is a
            // visible freeze in the middle of whatever the user is doing.
            var (installed, failure) = await Task.Run(() =>
            {
                bool ok = GitHubUpdater.Apply(staged, TargetExe, App.Log, out string why);
                return (ok, why);
            });

            if (!installed)
            {
                SetState(failure.Length > 0
                    ? $"Downloaded {newer}, but could not install it — {failure}"
                    : $"Downloaded {newer}, but could not install it. See Logs.");
                return;
            }

            App.Log.Ok($"update: {newer} installed over {CurrentVersion}");
            AvailableVersion = null;
            SetState($"Updated to {newer} — restart Zox to use it.");
            Announce($"Zox {newer} installed — restart Zox to use it.");
        }
        catch (Exception ex)
        {
            App.Log.Warn($"update: check failed — {ex.Message}");
            SetState($"Update check failed — {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _checking, 0);
        }
    }

    /// <summary>
    /// False for a development build or when the running exe is not the file a
    /// release would replace. Says why, so Settings can print the reason.
    /// </summary>
    private static bool CanReplaceOwnExe(out string why)
    {
        string dir = AppContext.BaseDirectory;

        if (dir.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase)
            || dir.Contains("/bin/", StringComparison.OrdinalIgnoreCase))
        {
            why = "this is a development build";
            return false;
        }

        if (!File.Exists(TargetExe))
        {
            why = "this build is not running as Zox.exe";
            return false;
        }

        why = "";
        return true;
    }

    private static void SetState(string state)
    {
        State = state;
        Changed?.Invoke();
    }

    /// <summary>Toast on the UI thread; a silent check has no one to toast.</summary>
    private static void Announce(string message)
    {
        try
        {
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    ToastHost.Show(message, ToastKind.Ok);
                }
                catch (Exception)
                {
                    // Toast is optional; the Settings line still has the news.
                }
            });
        }
        catch (Exception)
        {
            // No dispatcher (tests, shutdown): the log and State carry it.
        }
    }
}
