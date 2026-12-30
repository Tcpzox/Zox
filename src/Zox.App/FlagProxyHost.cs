using System.Diagnostics;
using System.IO;
using Zox.Core.Flags;
using Zox.Core.Launch;
using Zox.Core.Memory;
using Zox.Core.Proxy;
using Zox.Core.Storage;

namespace Zox.App;

/// <summary>
/// The Unfair page's "flags without memory" switch.
///
/// IT NO LONGER TOUCHES THE NETWORK, AND THAT IS THE FIX. The previous version
/// ran an HTTPS MITM on 127.0.0.1:443 and pointed the client's settings host at
/// it. The handshake succeeded and the client then rejected our certificate —
/// its own log says <c>HttpError: TlsVerificationFail</c> — so it never fetched
/// or applied its settings, showed "Failed to download or apply critical
/// settings, please check your internet connection.", and Roblox did not start.
///
/// That was reproduced with everything a local CA can offer: a chain that is
/// fully valid AND revocation-checked (crypt32: "Leaf certificate revocation
/// check passed"), the CA trusted in BOTH the user and machine root stores, the
/// client's own ssl\cacert.pem patched in every version folder, and the modern
/// zstd-dictionary (<c>.dcz</c>) settings body rewritten. The client still
/// refused, so it pins or otherwise ignores local trust — no proxy on this
/// machine can be accepted by it, and continuing to hijack the host only
/// guarantees the game never launches.
///
/// What the client does read, before it starts and without trusting anything:
/// its own <c>ClientSettings\ClientAppSettings.json</c> and its flag cache. Both
/// are plain files, need no administrator, change nothing machine-wide, and
/// cannot fail a launch.
/// </summary>
public static class FlagProxyHost
{
    private static readonly object Sync = new();

    private static Timer? _watchdog;
    private static string _status = "Off";
    private static bool _applied;

    /// <summary>Fired when the status line changes; marshal before touching UI.</summary>
    public static event Action? Changed;

    public static string Status
    {
        get
        {
            lock (Sync)
                return _status;
        }
    }

    public static bool IsRunning
    {
        get
        {
            lock (Sync)
                return _applied;
        }
    }

    public static void Start()
    {
        // Heal what an older build left behind: hosts lines and a patched
        // cacert.pem from the MITM version. Both belong to the machine, and
        // leaving either is what would keep Roblox broken after upgrading.
        CleanupLeftovers();

        App.SettingsChanged += OnSettingsChanged;
        Apply(App.Settings);
    }

    public static void Stop()
    {
        App.SettingsChanged -= OnSettingsChanged;
        Disable();
    }

    /// <summary>Push the current setting. Called on every settings save, so the
    /// switch acts immediately rather than at the next launch.</summary>
    public static void Apply(ZoxSettings settings)
    {
        // Listfix test mode turns the launch-file path off: leaving every flag
        // in ClientAppSettings.json would inject the whole list on the next
        // Roblox start, which is exactly what the bisect is trying to avoid.
        if (settings.FlagProxyEnabled && !settings.ListFixTestMode)
            Enable();
        else
            Disable();
    }

    public static (bool Ok, string Message) Enable()
    {
        try
        {
            RobloxInstall? install = FindInstall();
            if (install is null)
            {
                SetStatus("No Roblox installation found — pick one in Settings.");
                return (false, Status);
            }

            var store = new FlagStore();
            store.Load();

            if (store.Flags.Count == 0)
            {
                SetStatus("The flag list is empty — nothing to apply.");
                return (false, Status);
            }

            // Blacklisted flags are never injected through memory; they must
            // not reach the launch file either.
            var active = store.Flags.Where(f => !BlacklistStore.Shared.Contains(f.Name)).ToList();
            if (active.Count == 0)
            {
                SetStatus("Every flag is blacklisted — nothing to apply.");
                return (false, Status);
            }

            if (!ClientAppSettings.Write(install, active, out string writeMessage))
            {
                App.Log.Warn($"flags: {writeMessage}");
                SetStatus(writeMessage);
                return (false, writeMessage);
            }

            int primed = RobloxFlagCache.TryRewrite(RobloxFlagCache.DefaultPath,
                NameValue(active));

            lock (Sync)
                _applied = true;

            StartWatchdog();

            string status = $"Applied · {active.Count} flag(s) · " +
                            $"{ClientAppSettings.FileName} in {install.VersionGuid}" +
                            (primed > 0 ? $" · cache primed ({primed})" : "");

            App.Log.Ok($"flags: {status}");
            SetStatus(status);
            return (true, status);
        }
        catch (Exception ex)
        {
            App.Log.Warn($"flags: enable failed — {ex.Message}");
            SetStatus("Could not apply flags: " + ex.Message);
            return (false, Status);
        }
    }

    public static void Disable()
    {
        StopWatchdog();

        lock (Sync)
            _applied = false;

        try
        {
            RobloxInstall? install = FindInstall();
            if (install is not null)
                ClientAppSettings.Restore(install, out _);
        }
        catch (Exception ex)
        {
            App.Log.Warn($"flags: restore failed — {ex.Message}");
        }

        SetStatus("Off");
    }

    /// <summary>The flags as name → text value, the shape the cache uses.</summary>
    private static Dictionary<string, string> NameValue(IEnumerable<FlagEntry> entries)
    {
        var flags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Name))
                continue;

            flags[entry.Name.Trim()] = entry.Value ?? "";
        }

        return flags;
    }

    /// <summary>
    /// The client rewrites its cache when it shuts down, and the flag list can
    /// be edited while this is on, so both are re-checked on a slow timer rather
    /// than only when the switch flips.
    /// </summary>
    private static void StartWatchdog()
    {
        lock (Sync)
        {
            // 15 s, not 3 s: each pass resolves the install and reads the flag
            // list, and nothing here needs three-second freshness for the two
            // drift cases (client shutdown cache rewrite, edited flag list).
            _watchdog ??= new Timer(_ => Refresh(), null,
                TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
        }
    }

    private static void StopWatchdog()
    {
        lock (Sync)
        {
            _watchdog?.Dispose();
            _watchdog = null;
        }
    }

    private static void Refresh()
    {
        try
        {
            if (App.Settings.ListFixTestMode)
            {
                Disable();
                return;
            }

            RobloxInstall? install = FindInstall();
            if (install is null)
                return;

            var store = new FlagStore();
            store.Load();
            var active = store.Flags.Where(f => !BlacklistStore.Shared.Contains(f.Name)).ToList();
            if (active.Count == 0)
                return;

            // Only rewrite the launch file when it actually drifted: a moving
            // file while the client starts is worse than a stale one.
            string path = ClientAppSettings.PathFor(install);
            string json = ClientAppSettings.ToJson(active);

            if (!File.Exists(path) || File.ReadAllText(path) != json)
                ClientAppSettings.Write(install, active, out _);

            // The client rewrites its flag cache on exit and during an update; a
            // 3-second timer rewriting it underneath a running/updating client is
            // needless risk. Only prime it while no client is running.
            if (ProcessLocator.FindPid() == 0)
                RobloxFlagCache.TryRewrite(RobloxFlagCache.DefaultPath, NameValue(active));
        }
        catch (Exception ex)
        {
            App.Log.Warn($"flags: refresh failed — {ex.Message}");
        }
    }

    private static RobloxInstall? FindInstall()
    {
        try
        {
            return new BootstrapperScanner().Resolve(
                App.Settings.LaunchSource, App.Settings.CustomRobloxPath);
        }
        catch (Exception ex)
        {
            App.Log.Warn($"flags: could not resolve the install — {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Undo the MITM build's machine changes. Runs once at startup, before the
    /// switch could apply anything this session, so a leftover is always stale.
    /// </summary>
    private static void CleanupLeftovers()
    {
        try
        {
            string hostsPath = HostsFile.DefaultPath;
            if (HostsFile.IsApplied(hostsPath))
            {
                if (HostsFile.TryRemove(hostsPath, out string error))
                {
                    FlushDns();
                    App.Log.Info("flags: removed leftover settings-host entries");
                }
                else
                {
                    App.Log.Warn($"flags: {error}");
                }
            }

            foreach (string path in CacertPatcher.FindInstalled())
            {
                if (!CacertPatcher.IsPatched(path))
                    continue;

                if (CacertPatcher.TryUnpatch(path, out string error))
                    App.Log.Info($"flags: restored {path}");
                else
                    App.Log.Warn($"flags: {error}");
            }
        }
        catch (Exception ex)
        {
            App.Log.Warn($"flags: leftover cleanup failed — {ex.Message}");
        }
    }

    private static void FlushDns()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("ipconfig", "/flushdns")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
            });

            process?.WaitForExit(3000);
        }
        catch (Exception ex)
        {
            App.Log.Warn($"flags: flushdns failed — {ex.Message}");
        }
    }

    private static void OnSettingsChanged(ZoxSettings settings) =>
        _ = Task.Run(() => Apply(settings));

    private static void SetStatus(string status)
    {
        bool changed;
        lock (Sync)
        {
            changed = !string.Equals(_status, status, StringComparison.Ordinal);
            _status = status;
        }

        if (changed)
            Changed?.Invoke();
    }
}
