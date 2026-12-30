using Zox.Core.Presence;
using Zox.Core.Storage;

namespace Zox.App;

/// <summary>
/// Discord Rich Presence and Roblox play-time tracking, for the whole process.
///
/// Play time is measured the only way Zox can honestly measure it: how long
/// RobloxPlayerBeta was up while Zox was running, from the same watcher that
/// drives auto-inject. A client started with Zox closed is not counted, and the
/// Settings card says so instead of implying a complete history.
///
/// Presence is pushed from ONE background thread on a 15-second clock, not from
/// the watcher: a Discord pipe can stall, and blocking the watcher's status
/// callback would delay auto-inject. The thread also reconnects, because Discord
/// is routinely started after the game.
/// </summary>
public static class PresenceHost
{
    private static readonly object Sync = new();

    // One store, created once: the watcher thread and the Settings card both
    // read it, and two instances would each load the file and clobber the other.
    private static readonly PlayTimeStore PlayTimeStoreInstance = new();
    private static DiscordIpcClient? _discord;
    private static string _discordClientId = "";
    private static Thread? _thread;
    private static CancellationTokenSource? _cts;

    private static bool _running;
    private static DateTime _sessionStartedAt;
    private static DateTimeOffset _sessionStart;

    private static bool _enabled;
    private static string _clientId = "";
    private static string _signature = "";

    /// <summary>Play time store shared by the tracker and the Settings card.</summary>
    public static PlayTimeStore PlayTime => PlayTimeStoreInstance;

    /// <summary>Start tracking. Idempotent; called once from startup.</summary>
    public static void Start()
    {
        lock (Sync)
        {
            if (_thread is not null)
                return;

            InjectionHost.RobloxStatusChanged += OnRobloxStatusChanged;
            App.SettingsChanged += OnSettingsChanged;

            ApplySettingsLocked(App.Settings);

            // Adopt a client that is already running when Zox starts.
            _running = InjectionHost.IsRunning;
            if (_running)
                BeginSessionLocked();

            _cts = new CancellationTokenSource();
            _thread = new Thread(() => Loop(_cts.Token))
            {
                IsBackground = true,
                Name = "Zox.Presence",
            };
            _thread.Start();

            App.Log.Info("presence: tracking started");
        }
    }

    /// <summary>Stop tracking, credit the open session, and drop the Discord pipe.</summary>
    public static void Stop()
    {
        lock (Sync)
        {
            InjectionHost.RobloxStatusChanged -= OnRobloxStatusChanged;
            App.SettingsChanged -= OnSettingsChanged;

            if (_running)
            {
                PlayTime.Add(DateTime.Now - _sessionStartedAt);
                _running = false;
            }

            _cts?.Cancel();
            _cts = null;
            _thread = null;
            DisposeDiscordLocked();
        }
    }

    private static void OnSettingsChanged(ZoxSettings settings)
    {
        lock (Sync)
            ApplySettingsLocked(settings);
    }

    private static void ApplySettingsLocked(ZoxSettings settings)
    {
        _enabled = settings.DiscordPresenceEnabled;
        _clientId = (settings.DiscordClientId ?? "").Trim();

        if (!string.Equals(_clientId, _discordClientId, StringComparison.Ordinal))
        {
            // A different application id needs a new handshake.
            DisposeDiscordLocked();
            _signature = "";
        }
    }

    private static void OnRobloxStatusChanged(bool running, uint pid)
    {
        lock (Sync)
        {
            if (running == _running)
                return;

            if (running)
            {
                BeginSessionLocked();
            }
            else
            {
                _running = false;
                PlayTime.Add(DateTime.Now - _sessionStartedAt);
            }

            // Push the new state on the next tick instead of waiting for a
            // minute of play time to change the signature.
            _signature = "";
        }
    }

    private static void BeginSessionLocked()
    {
        _running = true;
        _sessionStartedAt = DateTime.Now;
        _sessionStart = DateTimeOffset.Now;
    }

    private static void Loop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                Tick();
            }
            catch (Exception ex)
            {
                // A presence failure must never reach the UI or the watcher.
                App.Log.Debug($"presence: {ex.Message}");
            }

            // Discord presence is the only thing this thread drives. When it is
            // switched off or has no application id there is nothing to push,
            // so the clock stretches from 15 s to 60 s.
            int waitMs;
            lock (Sync)
                waitMs = _enabled && _clientId.Length > 0 ? 15_000 : 60_000;
            if (ct.WaitHandle.WaitOne(waitMs))
                return;
        }
    }

    private static void Tick()
    {
        string clientId;
        bool enabled;

        lock (Sync)
        {
            clientId = _clientId;
            enabled = _enabled;
        }

        if (!enabled || clientId.Length == 0)
        {
            DisposeDiscord();
            return;
        }

        if (_discord is null || !_discord.IsConnected || _discordClientId != clientId)
        {
            DisposeDiscord();

            var client = new DiscordIpcClient(clientId);
            if (!client.Connect())
            {
                client.Dispose();
                return;                 // Discord is not up yet — retry next tick
            }

            lock (Sync)
            {
                _discord = client;
                _discordClientId = clientId;
                _signature = "";
            }

            App.Log.Info("presence: Discord connected");
        }

        DiscordActivity activity = CurrentActivity();
        string signature = activity.Details + "|" + activity.State + "|" + activity.StartedUnix;

        lock (Sync)
        {
            if (signature == _signature)
                return;
        }

        if (_discord!.SetActivity(activity))
        {
            lock (Sync)
                _signature = signature;
        }
        else
        {
            DisposeDiscord();
        }
    }

    private static DiscordActivity CurrentActivity()
    {
        bool running;
        DateTimeOffset start;
        DateTime sessionStartedAt;

        lock (Sync)
        {
            running = _running;
            start = _sessionStart;
            sessionStartedAt = _sessionStartedAt;
        }

        // Include the open session: PlayTime only knows finished ones.
        TimeSpan today = PlayTime.Today
            + (running ? DateTime.Now - sessionStartedAt : TimeSpan.Zero);

        return DiscordActivityBuilder.Build(running, start, today);
    }

    private static void DisposeDiscord()
    {
        lock (Sync)
            DisposeDiscordLocked();
    }

    private static void DisposeDiscordLocked()
    {
        _discord?.Dispose();
        _discord = null;
        _discordClientId = "";
    }
}
