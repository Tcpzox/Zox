using Zox.Core.Input;
using Zox.Core.Memory;
using Zox.Core.Network;

namespace Zox.App;

/// <summary>
/// Network desync host: one poll thread and one WinDivert engine for both
/// network features.
///
///   * CHARACTER DESYNC - the switch arms it. With no hotkey bound it holds as
///     soon as it is armed; with a hotkey bound (F4 by default) holding or
///     toggling the key starts a hold and the engine drops outbound movement
///     payloads while small keep-alive packets pass. A short all-pass pulse on
///     an interval keeps the session alive.
///   * FAKE LAG - the switch arms it; the hotkey (F3 by default) starts or
///     stops queueing every outbound packet for the chosen delay, reinjected
///     in order by the same engine.
///
/// The engine is only open while one of the two actually needs packet
/// handling, so an armed-but-idle feature costs one key poll, not a driver
/// handle. Every exit path drains or drops the queue and closes the handle:
/// switch off, panic, Roblox exit, port change, or app shutdown.
/// </summary>
public static class CharacterDesyncHost
{
    private const int PollMs = 250;
    private const int FastPollMs = 20;
    private const int IdlePollMs = 500;
    private const int RetryMs = 2000;
    private const int LogCheckMs = 5000;
    private const int PortCheckMs = 500;
    private const int WaitSleepMs = 250;
    private const int RetrySleepMs = 250;

    private const string PhaseOff = "off";
    private const string PhaseWaiting = "waiting";
    private const string PhaseHolding = "holding";
    private const string PhaseError = "error";

    private static readonly object Sync = new();
    private static Thread? _thread;
    private static volatile bool _running;
    private static CharacterDesyncEngine? _engine;
    private static string _filter = "";
    private static string _phase = PhaseOff;
    private static string _error = "";
    private static bool _rcc;
    private static long _nextRetryAt;
    private static long _nextLogCheckAt;
    private static string? _lastLoggedError;

    private static bool _holdActive;
    private static bool _fakeLagActive;
    private static bool _charHeld;
    private static bool _lagHeld;

    /// <summary>Raised when a hold starts/stops, fake lag flips, or the countdown ticks (background thread).</summary>
    public static event Action? Changed;

    /// <summary>True while a WinDivert handle is actually holding traffic.</summary>
    public static bool Holding
    {
        get
        {
            lock (Sync)
                return _phase == PhaseHolding && _engine is not null && _holdActive;
        }
    }

    /// <summary>True while fake lag is actively delaying packets.</summary>
    public static bool FakeLagActive
    {
        get
        {
            lock (Sync)
                return _fakeLagActive;
        }
    }

    /// <summary>The character desync caption the Unfair page shows.</summary>
    public static string Describe()
    {
        var settings = App.Settings;
        if (!settings.CharacterDesyncEnabled)
            return "Off.";

        string phase;
        string error;
        CharacterDesyncEngine? engine;
        bool holdActive;
        bool rcc;
        lock (Sync)
        {
            phase = _phase;
            error = _error;
            engine = _engine;
            holdActive = _holdActive;
            rcc = _rcc;
        }

        int hotkey = settings.CharacterDesyncHotkey;
        bool usable = hotkey is >= 1 and <= 0xFF;

        if (!holdActive && usable)
        {
            string key = AutoClicker.KeyName(hotkey);
            return HotkeyModes.IsHold(settings.CharacterDesyncMode)
                ? $"Armed - hold {key} while Roblox is focused to hold your server position."
                : $"Armed - press {key} while Roblox is focused to hold your server position.";
        }

        if (phase == PhaseError && error.Length > 0)
            return $"On, but the filter could not start: {error}. Retrying every {RetryMs / 1000} s.";

        if (phase == PhaseWaiting)
            return "On - waiting for Roblox's game connection.";

        if (phase == PhaseHolding && engine is not null)
        {
            long remaining = Math.Max(0, engine.NextPulseAtMs - Environment.TickCount64);
            var span = TimeSpan.FromMilliseconds(remaining);
            string countdown = remaining >= 10_000
                ? $"{(int)span.TotalMinutes}:{span.Seconds:00}"
                : $"{span.TotalSeconds:0.0} s";
            string kind = rcc ? "direct RCC server - every 9.5 s" : "UDMUX server - about every 5 min";
            return $"Holding - other players can't see you move. Next keep-alive pulse in {countdown} ({kind}), then the hold resumes.";
        }

        return "On - starting.";
    }

    /// <summary>The fake lag caption the Unfair page shows.</summary>
    public static string DescribeFakeLag()
    {
        var settings = App.Settings;
        if (!settings.FakeLagEnabled)
            return "Off.";

        int delay = FakeLag.ClampDelayMs(settings.FakeLagDelayMs);
        int hotkey = settings.FakeLagHotkey;
        if (hotkey is < 1 or > 0xFF)
            return "Armed, but no hotkey is bound - nothing will fire.";

        bool active;
        string phase;
        string error;
        lock (Sync)
        {
            active = _fakeLagActive;
            phase = _phase;
            error = _error;
        }

        if (active)
        {
            if (phase == PhaseError && error.Length > 0)
                return $"Active, but the filter could not start: {error}. Retrying every {RetryMs / 1000} s.";
            return $"Active - outbound packets are delayed by {delay} ms, then sent in order." +
                   (phase == PhaseWaiting ? " Waiting for Roblox's game connection." : "");
        }

        string key = AutoClicker.KeyName(hotkey);
        return HotkeyModes.IsHold(settings.FakeLagMode)
            ? $"Armed - hold {key} in Roblox to delay outbound packets by {delay} ms."
            : $"Armed - press {key} in Roblox to start {delay} ms fake lag.";
    }

    /// <summary>Start the poll thread. Safe to call twice.</summary>
    public static void Start()
    {
        if (_thread is not null)
            return;

        _running = true;
        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "Zox.CharacterDesync",
        };
        _thread.Start();
        App.Log.Info("desync: network host started (character desync + fake lag)");
    }

    /// <summary>Release the filter and stop polling. Used on app exit.</summary>
    public static void Stop()
    {
        _running = false;
        var thread = _thread;
        _thread = null;

        if (thread is not null && thread != Thread.CurrentThread)
            thread.Join(1500);

        ReleaseEngine();
        lock (Sync)
        {
            _holdActive = false;
            _fakeLagActive = false;
        }
        SetPhase(PhaseOff, "");
    }

    /// <summary>End any hold / fake lag right now while leaving the poll thread running (panic, switch off).</summary>
    public static void Release()
    {
        bool changed;
        lock (Sync)
        {
            changed = _holdActive || _fakeLagActive;
            _holdActive = false;
            _fakeLagActive = false;
        }

        ReleaseEngine();
        SetPhase(PhaseOff, "");

        if (changed)
            Changed?.Invoke();
    }

    private static bool SetHold(bool active)
    {
        if (_holdActive == active)
            return false;
        _holdActive = active;
        return true;
    }

    private static bool SetFakeLag(bool active)
    {
        if (_fakeLagActive == active)
            return false;
        _fakeLagActive = active;
        return true;
    }

    private static void Loop()
    {
        long nextCaption = 0;
        long nextPortCheckAt = 0;

        while (_running)
        {
            try
            {
                var settings = App.Settings;
                long now = Environment.TickCount64;
                bool foreground = RobloxWindow.IsForeground;
                bool changed = false;

                // ---- character desync hotkey state -----------------------
                bool charArmed = settings.CharacterDesyncEnabled;
                int charKey = settings.CharacterDesyncHotkey;
                bool charKeyUsable = charKey is >= 1 and <= 0xFF;
                bool charDown = charKeyUsable && RobloxWindow.IsKeyDown(charKey);

                if (!charArmed)
                {
                    changed |= SetHold(false);
                    _charHeld = charDown;
                }
                else if (!charKeyUsable)
                {
                    // No key bound: the switch is the only control, so armed
                    // means holding - the behaviour before the hotkey existed.
                    if (SetHold(true))
                        App.Log.Info("desync: hold on (no hotkey bound)");
                    _charHeld = charDown;
                }
                else if (HotkeyModes.IsHold(settings.CharacterDesyncMode))
                {
                    bool want = charDown && foreground;
                    if (SetHold(want))
                    {
                        changed = true;
                        App.Log.Info(want
                            ? $"desync: hold on ({AutoClicker.KeyName(charKey)} held)"
                            : "desync: hold off");
                    }
                    _charHeld = charDown;
                }
                else
                {
                    if (charDown && !_charHeld && foreground)
                    {
                        if (SetHold(!_holdActive))
                        {
                            changed = true;
                            App.Log.Info(_holdActive
                                ? $"desync: hold on ({AutoClicker.KeyName(charKey)} toggled)"
                                : "desync: hold off");
                        }
                    }
                    _charHeld = charDown;
                }

                // ---- fake lag hotkey state --------------------------------
                bool lagArmed = settings.FakeLagEnabled;
                int lagKey = settings.FakeLagHotkey;
                bool lagKeyUsable = lagKey is >= 1 and <= 0xFF;
                bool lagDown = lagKeyUsable && RobloxWindow.IsKeyDown(lagKey);

                if (!lagArmed || !lagKeyUsable)
                {
                    changed |= SetFakeLag(false);
                    _lagHeld = lagDown;
                }
                else if (HotkeyModes.IsHold(settings.FakeLagMode))
                {
                    bool want = lagDown && foreground;
                    if (SetFakeLag(want))
                    {
                        changed = true;
                        App.Log.Info(want
                            ? $"fakelag: active ({AutoClicker.KeyName(lagKey)} held, {FakeLag.ClampDelayMs(settings.FakeLagDelayMs)} ms)"
                            : "fakelag: idle");
                    }
                    _lagHeld = lagDown;
                }
                else
                {
                    if (lagDown && !_lagHeld && foreground)
                    {
                        if (SetFakeLag(!_fakeLagActive))
                        {
                            changed = true;
                            App.Log.Info(_fakeLagActive
                                ? $"fakelag: active ({AutoClicker.KeyName(lagKey)} toggled, {FakeLag.ClampDelayMs(settings.FakeLagDelayMs)} ms)"
                                : "fakelag: idle");
                        }
                    }
                    _lagHeld = lagDown;
                }

                if (changed)
                    Changed?.Invoke();

                bool wantDrop = charArmed && _holdActive;
                bool wantDelay = lagArmed && _fakeLagActive;
                int delayMs = FakeLag.EffectiveDelayMs(wantDelay, settings.FakeLagDelayMs);
                bool needEngine = wantDrop || wantDelay;
                bool keyPolling = (charArmed && charKeyUsable) || (lagArmed && lagKeyUsable);
                int armSleep = keyPolling ? FastPollMs : PollMs;

                if (!needEngine)
                {
                    CharacterDesyncEngine? stale;
                    lock (Sync) stale = _engine;
                    if (stale is not null)
                        RemoveEngine(stale);

                    if (charArmed || lagArmed)
                        SetPhase(charArmed ? PhaseWaiting : PhaseOff, "");
                    else
                        SetPhase(PhaseOff, "");

                    if (!charArmed && !lagArmed)
                        Thread.Sleep(IdlePollMs);
                    else
                        Thread.Sleep(armSleep);
                    continue;
                }

                if (now >= _nextLogCheckAt && wantDrop)
                {
                    _nextLogCheckAt = now + LogCheckMs;
                    bool? kind = RobloxLogTail.TryReadServerKind();
                    if (kind is bool rcc && rcc != _rcc)
                    {
                        _rcc = rcc;
                        lock (Sync)
                        {
                            if (_engine is not null)
                                _engine.PulseIntervalMs = CharacterDesync.PulseIntervalMs(_rcc);
                        }

                        App.Log.Info(rcc
                            ? "desync: direct RCC server - pulsing every 9.5 s"
                            : "desync: UDMUX server - pulsing about every 5 minutes");
                    }
                }

                CharacterDesyncEngine? engine;
                string activeFilter;
                lock (Sync)
                {
                    engine = _engine;
                    activeFilter = _filter;
                }

                if (engine is not null && !engine.IsAlive)
                {
                    string failure = engine.Failure.Length > 0
                        ? engine.Failure
                        : "the WinDivert capture stopped";
                    RemoveEngine(engine);
                    _nextRetryAt = now + RetryMs;
                    App.Log.Warn($"desync: capture stopped - {failure}");
                    SetPhase(PhaseError, failure);
                    Thread.Sleep(RetrySleepMs);
                    continue;
                }

                // A failed open waits for its retry before enumerating UDP
                // tables again; retrying at the 20 ms hotkey cadence would
                // hammer the driver for no benefit.
                if (engine is null && now < _nextRetryAt)
                {
                    Thread.Sleep(RetrySleepMs);
                    continue;
                }

                // Ports are rescanned every 500 ms while a filter is open.
                // Re-enumerating them at 50 Hz while holding a hotkey was pure
                // CPU and allocation for a value that changes almost never.
                string filter = activeFilter;
                if (engine is null || now >= nextPortCheckAt)
                {
                    nextPortCheckAt = now + PortCheckMs;
                    var pids = ProcessLocator.FindPids();
                    int[] ports = pids.Count == 0 ? [] : RobloxNetwork.UdpPortsForPids(pids);
                    filter = CharacterDesync.BuildFilter(ports);
                }

                if (filter.Length == 0)
                {
                    if (engine is not null)
                        RemoveEngine(engine);

                    SetPhase(PhaseWaiting, "");
                    Thread.Sleep(WaitSleepMs);
                    continue;
                }

                if (engine is not null && activeFilter != filter)
                {
                    App.Log.Info("desync: the client's network port changed - restarting the filter");
                    RemoveEngine(engine);
                    engine = null;
                }

                if (engine is null)
                {
                    CharacterDesyncEngine? started = CharacterDesyncEngine.Start(
                        filter, CharacterDesync.PulseIntervalMs(_rcc), out string error);

                    if (started is null)
                    {
                        _nextRetryAt = now + RetryMs;
                        if (!string.Equals(_lastLoggedError, error, StringComparison.Ordinal))
                        {
                            _lastLoggedError = error;
                            App.Log.Warn($"desync: could not start the filter - {error}");
                        }

                        SetPhase(PhaseError, error);
                        Thread.Sleep(RetrySleepMs);
                        continue;
                    }

                    _lastLoggedError = null;
                    started.DropEnabled = wantDrop;
                    started.DelayMs = delayMs;

                    lock (Sync)
                    {
                        _engine = started;
                        _filter = filter;
                        _phase = PhaseHolding;
                        _error = "";
                    }

                    App.Log.Info($"desync: filter running - {filter} (drop={wantDrop}, delay={delayMs} ms)");
                    Changed?.Invoke();
                    engine = started;
                }

                engine.DropEnabled = wantDrop;
                engine.DelayMs = delayMs;

                if (wantDrop && now >= nextCaption)
                {
                    nextCaption = now + 1000;
                    Changed?.Invoke();
                }

                Thread.Sleep(armSleep);
            }
            catch (Exception ex)
            {
                App.Log.Warn($"desync: host loop failed - {ex.Message}");
                Thread.Sleep(500);
            }
        }

        ReleaseEngine();
    }

    /// <summary>Stop one engine, clearing the shared slot only when it still holds it.</summary>
    private static void RemoveEngine(CharacterDesyncEngine engine)
    {
        lock (Sync)
        {
            if (ReferenceEquals(_engine, engine))
            {
                _engine = null;
                _filter = "";
            }
        }

        engine.Stop();
    }

    private static void ReleaseEngine()
    {
        CharacterDesyncEngine? engine;
        lock (Sync)
        {
            engine = _engine;
            _engine = null;
            _filter = "";
        }

        if (engine is null)
            return;

        engine.Stop();
        App.Log.Info("desync: filter released - traffic is normal");
    }

    private static void SetPhase(string phase, string error)
    {
        bool changed;
        lock (Sync)
        {
            changed = !string.Equals(_phase, phase, StringComparison.Ordinal) ||
                      !string.Equals(_error, error, StringComparison.Ordinal);
            _phase = phase;
            _error = error;
        }

        if (changed)
            Changed?.Invoke();
    }
}
