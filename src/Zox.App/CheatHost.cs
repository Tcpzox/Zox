using System.Windows;
using Zox.Core.Cheats;
using Zox.Core.Input;
using Zox.Core.Logging;
using Zox.Core.Memory;
using Zox.Core.Storage;

namespace Zox.App;

/// <summary>
/// The one process-wide owner of the memory features: the attach, the aimbot,
/// the camera override and the ESP overlay.
///
/// ONE WORKER THREAD, ON PURPOSE. The ESP, the aimbot and the FOV writer all
/// read the same <see cref="GameSession"/>, whose character cache is not
/// thread-safe. Three loops would need a lock around every read; one loop at
/// ~250 Hz is fast enough for all three, and there is nothing to interleave.
/// The overlay is the only UI object, and it is touched through the dispatcher.
///
/// The features read settings live on every tick, so a switch on the Unfair
/// page takes effect on the next frame instead of at the next launch — the bug
/// shape this repo keeps finding.
/// </summary>
public static class CheatHost
{
    private static readonly object Sync = new();
    private static readonly AimGate Gate = new();
    private static readonly AimGate TriggerGate = new();
    // Wakes the worker immediately on a settings flip or Roblox start/stop.
    // When every feature is off the loop parks here for a full second instead
    // of waking ten times a second doing nothing.
    private static readonly AutoResetEvent Wake = new(false);

    private static CheatOffsetTable _offsets = CheatOffsetTable.Defaults;
    private static GameSession? _session;
    private static Thread? _worker;
    private static volatile bool _running;
    private static EspOverlayWindow? _overlay;
    private static PlayerListWindow? _playerList;
    private static AimTarget? _target;
    private static DateTime _nextTriggerAt = DateTime.MinValue;
    private static long _priorityTarget;
    private static string _ignoreFilterKey = "";
    private static IReadOnlyList<string> _ignoreTokens = [];
    private static uint _attachedPid;
    private static DateTime _nextAttach = DateTime.MinValue;
    private static DateTime _nextRootRefresh = DateTime.MinValue;
    private static DateTime _nextEsp = DateTime.MinValue;
    private static DateTime _lastAim = DateTime.UtcNow;

    // Mouse aim: the planner measures counts-per-radian, the probe flag says a
    // measurement is in flight, MaxAimStep caps one tick's move so a bad frame
    // cannot spin the view.
    private static readonly MouseAimPlanner MouseAim = new();
    private static bool _aimActive;

    // The camera angles when the last aim move was sent, and when. The client
    // applies mouse input once a rendered frame; this worker ticks at 4 ms, so
    // without this gate it sent the same correction several times per frame,
    // overshot, and the aim bounced back and forth (the jitter).
    private static AimAngles _lastAimSendAngles;
    private static DateTime _lastAimSendAt = DateTime.MinValue;
    private const int AimSendTimeoutMs = 60;

    // How long a client may stay characterless before a newer Roblox process is
    // preferred over it. Covers a join in progress (no switch) versus the app
    // shell (switch).
    private static readonly TimeSpan CharacterlessSwitchSeconds = TimeSpan.FromSeconds(4);
    private static DateTime _attachedAt;
    private static bool _probeInFlight;
    private const int MaxAimStep = 60;
    private static bool _fovApplied;
    private static bool _fullbrightApplied;
    private static DateTime _nextFullbright = DateTime.MinValue;
    private static bool _hitboxApplied;
    private static float _hitboxScale = 10f;
    private static float _hitboxLoggedScale;
    private static DateTime _nextHitbox = DateTime.MinValue;
    private static bool _infJumpApplied;
    private static DateTime _nextInfJump = DateTime.MinValue;

    // Process discovery is a full system enumeration, and the worker used to run
    // it 250 times a second — that alone was load the game could feel. Half a
    // second is still faster than anyone can launch a client.
    private static IReadOnlyList<uint> _pids = [];
    private static DateTime _nextPidScan = DateTime.MinValue;

    // 250 Hz is only needed while the aimbot is live. ESP has its own draw-rate
    // gate and movement is throttled to 250 ms, so they run on the slow tick.
    private static bool _fastTick;

    // Movement writes are throttled and remembered: the engine keeps its own
    // copy, so re-writing four times a second is enough to survive a respawn,
    // and the flag is what tells the "switch it off" path to put the game's
    // numbers back.
    private static bool _speedApplied;
    private static bool _jumpApplied;
    private static DateTime _nextMovement = DateTime.MinValue;
    private static string _offsetVersion = "";
    private static string _status = "Roblox is not running.";
    private static int _offsetCount;

    // Diagnostics are throttled PER MESSAGE: a broken chain is re-checked every
    // 4 ms, and one shared slot made the ESP and the aim line alternate, so
    // neither was ever "the same message" and both logged every tick — tens of
    // thousands of lines an hour.
    private static readonly Dictionary<string, DateTime> NextDiagnostic = new(StringComparer.Ordinal);

    /// <summary>Human-readable state, for the Unfair page's status line.</summary>
    public static string Status
    {
        get
        {
            lock (Sync)
                return _status;
        }
    }

    public static int OffsetCount
    {
        get
        {
            lock (Sync)
                return _offsetCount;
        }
    }

    public static string OffsetVersion
    {
        get
        {
            lock (Sync)
                return _offsetVersion;
        }
    }

    public static bool IsAttached
    {
        get
        {
            lock (Sync)
                return _session is { IsAttached: true };
        }
    }

    public static bool HasOffsets => OffsetCount >= CheatOffsetTable.MinValidEntries;

    /// <summary>
    /// True when the active struct table was built for the client build Zox
    /// resolves right now. Unknown client or untagged table counts as not fresh,
    /// because that is exactly when a Roblox update silently breaks the tools.
    /// </summary>
    public static bool OffsetsFresh
    {
        get
        {
            string client = InjectionHost.ClientVersion;
            return HasOffsets && client.Length > 0 &&
                   string.Equals(OffsetVersion, client, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// One sentence for the freshness banners; empty when the table matches the
    /// installed client.
    /// </summary>
    public static string OffsetsFreshnessNote
    {
        get
        {
            string client = InjectionHost.ClientVersion;
            if (OffsetsFresh)
                return string.Empty;

            if (!HasOffsets)
                return client.Length > 0
                    ? $"No struct offsets loaded for {client}."
                    : "No struct offsets loaded.";

            if (OffsetVersion.Length == 0)
                return "The loaded struct offsets are not tied to your client build.";

            return client.Length == 0
                ? $"Offsets are for {OffsetVersion}; the installed client build is unknown."
                : $"Offsets are for {OffsetVersion}, but your client is {client}.";
        }
    }

    /// <summary>The one line the Noclip switch shows. Says WHY when it is not
    /// writing, because "on and nothing happens" is the bug class here.</summary>
    public static string NoClipStatus
    {
        get
        {
            if (!App.Settings.NoclipEnabled)
                return "Off.";

            if (_offsets.PrimitiveFlags <= 0)
                return "The loaded offset table has no Primitive.Flags entry, so nothing was written. "
                       + "Use Refresh in the offsets panel to fetch a table that has it.";

            if (_session is null)
                return "Waiting for Roblox — noclip writes as soon as a client is attached.";

            if (!_session.HasLocalPlayer)
                return "Attached — waiting for your character. Join a game, or wait for it to load.";

            return _noclipApplied
                ? "On — CanCollide is off on your character."
                : $"Attached, but no character parts were written yet ({_status}).";
        }
    }

    /// <summary>The one line the Fly switch shows, same honesty rule as Noclip.</summary>
    public static string FlyStatus
    {
        get
        {
            if (!App.Settings.FlyEnabled)
                return "Off.";

            if (_offsets.PrimitivePosition <= 0)
                return "The loaded offset table has no Primitive.Position entry, so nothing was written. "
                       + "Use Update or Dump locally in the offsets panel to get a table that has it.";

            if (_session is null)
                return "Waiting for Roblox — fly writes as soon as a client is attached.";

            return _flyApplied
                ? "On — WASD moves, Space goes up, Ctrl goes down. Hovers when no key is pressed."
                : $"Attached, but the root part was not written yet ({_status}).";
        }
    }

    /// <summary>The one line the Fullbright switch shows.</summary>
    public static string FullbrightStatus
    {
        get
        {
            if (!App.Settings.FullbrightEnabled)
                return "Off.";

            if (_offsets.LightingBrightness <= 0 || _offsets.LightingAmbient <= 0 ||
                _offsets.LightingOutdoorAmbient <= 0 || _offsets.LightingFogEnd <= 0)
                return "The loaded offset table has no Lighting fields, so nothing was written. "
                       + "Use Update in the offsets panel to fetch a table that has them.";

            if (_session is null)
                return "Waiting for Roblox — fullbright writes as soon as a client is attached.";

            if (!_session.IsReady)
                return "Attached — waiting for the game's Lighting service.";

            return _fullbrightApplied
                ? "On — brightness, ambient and fog are overridden; the originals come back when switched off."
                : $"Attached, but Lighting was not written yet ({_status}).";
        }
    }

    /// <summary>The one line the Hitbox Expander switch shows.</summary>
    public static string HitboxStatus
    {
        get
        {
            if (!App.Settings.HitboxExpanderEnabled)
                return "Off.";

            if (_offsets.PrimitiveSize <= 0)
                return "The loaded offset table has no Primitive.Size entry, so nothing was written. "
                       + "Use Update in the offsets panel to fetch a table that has it.";

            if (_session is null)
                return "Waiting for Roblox — hitbox scaling starts as soon as a client is attached.";

            return _hitboxApplied
                ? $"On — other players' bodies are scaled so the root is {_hitboxScale:0.##} studs across; originals are restored when switched off."
                : $"Attached, but no other player's body parts were written yet ({_status}).";
        }
    }

    /// <summary>The one line the Infinite Jump switch shows.</summary>
    public static string InfiniteJumpStatus
    {
        get
        {
            if (!App.Settings.InfiniteJumpEnabled)
                return "Off.";

            if (_offsets.HumanoidJump <= 0 && _offsets.HumanoidJumpPower <= 0)
                return "The loaded offset table has no Humanoid.Jump or JumpPower entry, so nothing was written. "
                       + "Use Update in the offsets panel to fetch a table that has them.";

            if (_session is null)
                return "Waiting for Roblox — infinite jump starts as soon as a client is attached.";

            if (!_session.HasLocalPlayer)
                return "Attached — waiting for your character. Join a game, or wait for it to load.";

            return _infJumpApplied
                ? "On — the jump request is re-sent every tick."
                : $"Attached, but the Humanoid was not written yet ({_status}).";
        }
    }

    /// <summary>Raised when the status line changes meaning (attach, offsets).</summary>
    public static event Action? Changed;

    public static void Start()
    {
        lock (Sync)
        {
            if (_running)
                return;
            _running = true;
        }

        LoadCachedOffsets();

        InjectionHost.RobloxStatusChanged += OnRobloxStatus;
        App.SettingsChanged += OnSettingsChanged;

        _worker = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "Zox.Cheats",
            Priority = ThreadPriority.AboveNormal,
        };
        _worker.Start();

        _ = Task.Run(FetchOffsetsAsync);
        App.Log.Info("cheats: worker started");
    }

    public static void Stop()
    {
        lock (Sync)
        {
            _running = false;
        }

        InjectionHost.RobloxStatusChanged -= OnRobloxStatus;
        App.SettingsChanged -= OnSettingsChanged;

        Teardown();
        CloseOverlay();
        ClosePlayerList();
        Wake.Set();
        _worker = null;
        App.Log.Info("cheats: worker stopped");
    }

    /// <summary>Force a re-attach; the offset panel's Refresh button.</summary>
    public static void Reattach()
    {
        Teardown();
        _nextAttach = DateTime.MinValue;
        Wake.Set();
    }

    /// <summary>
    /// The player list's click-to-target selection: the aimbot and triggerbot
    /// prefer this Player address while it is visible, and the normal nearest
    /// rule resumes when it is selected again (cleared) or leaves.
    /// </summary>
    public static long PriorityTarget => Volatile.Read(ref _priorityTarget);

    public static void SetPriorityTarget(long address, string name)
    {
        long next = Interlocked.Read(ref _priorityTarget) == address ? 0 : address;
        Volatile.Write(ref _priorityTarget, next);
        App.Log.Info(next == 0
            ? "esp: priority target cleared"
            : $"esp: priority target -> {name}");
        Wake.Set();
    }

    private static bool AnyMemoryFeature(ZoxSettings s) =>
        s.AimbotEnabled || s.TriggerbotEnabled || s.EspEnabled || s.FovEnabled ||
        s.WalkSpeedEnabled || s.JumpPowerEnabled || s.NoclipEnabled ||
        s.FlyEnabled || s.FullbrightEnabled || s.HitboxExpanderEnabled ||
        s.InfiniteJumpEnabled;

    /// <summary>
    /// Load whatever cheat-offset table is cached.
    ///
    /// A table stamped with another build is still USED, with a warning. The
    /// old rule threw it away and waited for a refetch, so right after a Roblox
    /// update every feature was dead until a version-specific URL answered —
    /// and when it never did, the stale shipped defaults stayed in force. A
    /// mismatched table is a risk; a table that is never applied is a certainty
    /// that nothing works. The fetch that follows replaces it.
    /// </summary>
    private static void LoadCachedOffsets()
    {
        try
        {
            var store = new CheatOffsetStore(log: App.Log);
            var (table, version) = store.Load();
            string running = InjectionHost.ClientVersion;

            if (table is null)
                return;

            if (version.Length > 0 && running.Length > 0 &&
                !string.Equals(version, running, StringComparison.OrdinalIgnoreCase))
            {
                App.Log.Warn($"cheats: cached offsets are for {version}, " +
                             $"client is {running} — using them until a fresh dump lands");
            }

            ApplyOffsets(table, version);
        }
        catch (Exception ex)
        {
            App.Log.Warn($"cheats: could not load cached offsets — {ex.Message}");
        }
    }

    private static async Task FetchOffsetsAsync()
    {
        // Nothing needs the table while every memory feature is off, so a
        // launch with the tab untouched makes no network request.
        if (!AnyMemoryFeature(App.Settings))
            return;

        string version = InjectionHost.ClientVersion;
        if (version.Length == 0)
        {
            App.Log.Info("cheats: no client build known yet — using the shipped offset table");
            return;
        }

        if (_offsetCount >= CheatOffsetTable.MinValidEntries &&
            string.Equals(_offsetVersion, version, StringComparison.OrdinalIgnoreCase) &&
            currentTable().Has("Primitive.CanCollide"))
        {
            // Same-build cache can still be wrong: the 88aa board table carried
            // a dead VisualEngine pointer. When a client is running, check the
            // loaded table against it before trusting the cache.
            uint running = ProcessLocator.FindPids().FirstOrDefault();
            if (running == 0 || CheatOffsetProbe.Accepts(currentTable(), running))
                return;
            App.Log.Warn("cheats: loaded offsets failed the live check on the running client — fetching another table");
        }

        // A cache written before the per-build dump was merged (no
        // Primitive.CanCollide — the flag byte noclip and the hitbox collision
        // bit read) re-fetches once so the merge lands and is saved. Without
        // this the 501-key getvexor cache that already passed the live check
        // would never pick up the 8000-key dump's extra names.
        await UpdateOffsetsAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Fetch the struct offset table for the installed client and apply it.
    /// The Offsets tab's Update button; the automatic path uses the same call.
    /// Returns a message fit for the page's status line.
    /// </summary>
    public static async Task<(bool Ok, string Message)> UpdateOffsetsAsync()
    {
        string version = InjectionHost.ClientVersion;
        if (version.Length == 0)
            return (false, "No Roblox build found — check the install in Settings first.");

        try
        {
            // When a client is running, every candidate table is checked against
            // it before it is accepted, so a complete-looking but wrong table
            // (dead VisualEngine pointer) cannot replace a working one.
            uint runningPid = ProcessLocator.FindPids().FirstOrDefault();
            Func<CheatOffsetTable, bool>? liveCheck = runningPid != 0
                ? table => CheatOffsetProbe.Accepts(table, runningPid)
                : null;

            using var fetcher = new CheatOffsetFetcher { Log = App.Log, Validate = liveCheck };
            var (table, source, errors) = await fetcher.FetchAsync(version).ConfigureAwait(false);
            if (table is null)
            {
                string why = errors.Count > 0 ? errors[0] : "no source returned a table";
                App.Log.Warn($"cheats: offset update failed for {version} — {why}");

                // No online table passed while a client is running: derive the
                // table from that client instead of making the user find the
                // Dump locally button. This is the update-day path — the one
                // moment the online sources are stale by definition.
                if (runningPid != 0)
                {
                    App.Log.Info("cheats: online tables failed the live check — auto-dumping from the running client");
                    var (dumped, dumpMessage, _) = await DumpLocallyAsync().ConfigureAwait(false);
                    if (dumped)
                        return (true, dumpMessage);
                    return (false,
                        $"No online table passed for {version} ({why}). " +
                        $"Local dump also failed: {dumpMessage}");
                }

                return (false,
                    $"No table passed for {version} ({why}). " +
                    "Start Roblox and join a game, then try again.");
            }

            ApplyOffsets(table, version);

            var store = new CheatOffsetStore(log: App.Log);
            store.Save(MergeWithDefaults(table), version);

            // A freshly fetched table was just checked against the running
            // client, so mark the session validated.
            _offsetRefetch = 0;
            App.Log.Ok($"cheats: offsets for {version} from {source}");
            return (true, $"Updated {OffsetCount} offsets for {version} from {source}.");
        }
        catch (Exception ex)
        {
            App.Log.Warn($"cheats: offset fetch failed — {ex.Message}");
            return (false, $"Update failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Apply a table derived from the running client by
    /// <see cref="LocalOffsetDumper"/> and save it as this build's cache, so the
    /// next launch uses it too. Merged over the defaults by name, exactly like a
    /// fetched table.
    /// </summary>
    public static (bool Ok, string Message) ApplyLocalDump(
        IReadOnlyDictionary<string, ulong> values)
    {
        if (values.Count < CheatOffsetTable.MinValidEntries)
            return (false, $"The dump had only {values.Count} keys — not a usable table.");

        string version = InjectionHost.ClientVersion;

        // Merge the dump over what is ALREADY active (a fetched table can carry
        // hundreds of extra keys) rather than over the shipped defaults alone,
        // so a dump only corrects the keys it could verify.
        var table = new CheatOffsetTable();
        lock (Sync)
            table.Merge(_offsets.Snapshot());
        table.Merge(values);

        if (!table.IsUsable)
            return (false, "The dump is missing required keys and was not applied.");

        ApplyOffsets(table, version);
        new CheatOffsetStore(log: App.Log).Save(MergeWithDefaults(table), version);

        string forWhat = version.Length > 0 ? $" for {version}" : "";
        App.Log.Ok($"cheats: local dump applied · {OffsetCount} offsets{forWhat}");
        return (true, $"Local dump applied: {values.Count} keys verified, {OffsetCount} offsets{forWhat}.");
    }

    private static int _dumpRunning;

    /// <summary>
    /// Scan the running Roblox client with <see cref="LocalOffsetDumper"/> and
    /// apply the result. Single-flight: a second call while a dump is running
    /// returns immediately instead of launching a parallel scan. Returns the
    /// verified values on success so the caller can share them.
    /// </summary>
    public static async Task<(bool Ok, string Message, Dictionary<string, ulong>? Values)>
        DumpLocallyAsync()
    {
        if (Interlocked.Exchange(ref _dumpRunning, 1) == 1)
            return (false, "A local dump is already running.", null);

        try
        {
            string version = InjectionHost.ClientVersion;
            LocalDumpResult result;
            try
            {
                result = await Task.Run(() => LocalOffsetDumper.DumpRunning(
                    version, line => App.Log.Info($"dump: {line}"))).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                App.Log.Error($"cheats: local dump threw — {ex.Message}");
                return (false, $"Dump failed: {ex.Message}", null);
            }

            if (!result.Ok)
            {
                App.Log.Warn($"cheats: local dump failed — {result.Message}");
                return (false, result.Message, null);
            }

            var (applied, message) = ApplyLocalDump(result.Values);
            if (!applied)
                return (false, message, null);

            var verified = new Dictionary<string, ulong>(result.Values);
            return (true, message, verified.Count > 0 ? verified : null);
        }
        finally
        {
            Interlocked.Exchange(ref _dumpRunning, 0);
        }
    }

    /// <summary>A copy of the active struct offset table, for the Offsets page.</summary>
    public static IReadOnlyDictionary<string, ulong> OffsetsSnapshot()
    {
        lock (Sync)
            return new Dictionary<string, ulong>(_offsets.Snapshot(), StringComparer.Ordinal);
    }

    private static CheatOffsetTable MergeWithDefaults(CheatOffsetTable table)
    {
        var merged = CheatOffsetTable.Defaults;
        merged.Merge(table.Snapshot());
        return merged;
    }

    /// <summary>A copy of the active table as a testable object.</summary>
    private static CheatOffsetTable currentTable()
    {
        lock (Sync)
            return new CheatOffsetTable(_offsets.Snapshot());
    }

    private static int _offsetRefetch;

    /// <summary>Fetch once for this attach when the loaded table cannot resolve the
    /// running client's VisualEngine (the 88aa board-table failure).</summary>
    private static void RefetchForInvalidTable(uint pid)
    {
        if (Interlocked.Exchange(ref _offsetRefetch, 1) == 1)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                App.Log.Warn($"cheats: offsets {_offsetVersion} do not resolve the VisualEngine " +
                             $"in pid {pid} — refreshing the struct table");
                // UpdateOffsetsAsync derives the table from the running client
                // automatically when no online table passes the live check.
                var (ok, message) = await UpdateOffsetsAsync().ConfigureAwait(false);
                if (ok)
                    App.Log.Ok($"cheats: offset recovery — {message}");
                else
                    App.Log.Warn($"cheats: offset recovery failed — {message}");
            }
            finally
            {
                _offsetRefetch = 0;
            }
        });
    }

    private static void ApplyOffsets(CheatOffsetTable table, string version)
    {
        var merged = MergeWithDefaults(table);

        lock (Sync)
        {
            _offsets = merged;
            _offsetCount = merged.Count;
            _offsetVersion = version;
            _status = $"Attached offsets for {version}";
        }

        // A session built with the previous table must not keep using it.
        Teardown();
        _nextAttach = DateTime.MinValue;
        Changed?.Invoke();
    }

    private static void OnSettingsChanged(ZoxSettings settings)
    {
        // The worker reads settings itself; the one thing worth reacting to now
        // is the ESP being switched off, so the overlay and player list
        // disappear immediately instead of on the next redraw.
        if (!settings.EspEnabled)
        {
            HideOverlay(close: false);
            HidePlayerList();
        }
        else if (!settings.EspPlayerList)
        {
            HidePlayerList();
        }

        if (_session is { } session)
            session.MemoryWriteMethod = InjectionMethods.Parse(settings.InjectionMethod);

        // Turning a feature on is the moment the offsets start mattering, so
        // that is when the dump is fetched - not on every launch.
        bool needsOffsets = AnyMemoryFeature(settings);

        // Switching a feature back on must not wait out the attach backoff, and
        // must not trust a session that died while everything was off. This is
        // the "it worked, then I turned it off and on and nothing happened"
        // path: the worker was idle, and its next attempt was up to 1.5 s away.
        if (needsOffsets)
        {
            _nextAttach = DateTime.MinValue;

            if (_session is { IsAlive: false })
                Teardown();
        }
        if (needsOffsets &&
            (OffsetCount < CheatOffsetTable.MinValidEntries ||
             !string.Equals(OffsetVersion, InjectionHost.ClientVersion,
                 StringComparison.OrdinalIgnoreCase)))
        {
            _ = Task.Run(FetchOffsetsAsync);
        }

        Wake.Set();
    }

    private static void OnRobloxStatus(bool running, uint pid)
    {
        Wake.Set();

        // The lag switch blocks a program, so it has to follow the client: a new
        // process needs the rule applied to it, and a dead one should not leave
        // a block behind.
        _ = Task.Run(() =>
        {
            if (running)
            {
                // A burst that was running when the client restarted has to
                // follow the NEW process, or it would keep blocking a dead one.
                if (LagSwitchHost.Active)
                    LagSwitch.Apply(true);
            }
            else
            {
                LagSwitchHost.Cancel();
            }
        });

        if (running)
            return;

        _ = Task.Run(() =>
        {
            Teardown();
            HideOverlay(close: false);
        });
    }

    // ------------------------------------------------------------- worker

    private static void WorkerLoop()
    {
        while (_running)
        {
            try
            {
                Tick();
            }
            catch (Exception ex)
            {
                // A dead client mid-read throws from all sorts of places; log
                // once, wait, and let the next tick re-attach.
                App.Log.Error($"cheats: tick failed - {ex.Message}");
                Teardown();
                Wake.WaitOne(1000);
                continue;
            }

            if (!_running)
                break;

            // 4 ms only for a fast-tick feature, 15 ms while attached, and 100 ms
            // with nothing attached: in that state Tick can do nothing until the
            // next PID scan (500 ms away). With every memory feature off the
            // loop parks on Wake for a full second and returns immediately when
            // settings or the Roblox state change.
            bool idle = _session is null && !AnyMemoryFeature(App.Settings);
            int waitMs = idle ? 1000 : _fastTick ? 4 : _session is null ? 100 : 15;
            Wake.WaitOne(waitMs);
        }
    }

    private static void Tick()
    {
        var settings = App.Settings;

        _fastTick = settings.AimbotEnabled || settings.TriggerbotEnabled ||
                    (settings.EspEnabled && settings.EspFps > 90);

        if (!AnyMemoryFeature(settings))
        {
            if (_session is not null)
                Teardown();
            Gate.Reset();
            return;
        }

        // NEWEST first, not first-found. The Roblox desktop app
        // (RobloxPlayerBeta --app, which is what Zox launches) is the same
        // executable as the game: joining a place starts a SECOND, newer
        // process for the game and leaves the app shell running. Attaching to
        // "the first match" therefore attaches to the shell — a client with a
        // camera and a Players list that never has a character. That is the
        // exact shape of "FOV and ESP and the aimbot do nothing" while the game
        // runs fine one process over.
        if (DateTime.UtcNow >= _nextPidScan)
        {
            _nextPidScan = DateTime.UtcNow.AddMilliseconds(500);
            _pids = ProcessLocator.FindPids();
        }

        IReadOnlyList<uint> candidates = _pids;

        uint pid = candidates.Count > 0 ? candidates[0] : 0;
        if (pid == 0)
        {
            if (_session is not null)
            {
                Teardown();
                SetStatus("Roblox is not running.");
                HideOverlay(close: false);
            }
            return;
        }

        // Move to the newer client when the one we hold is the desktop shell
        // (DataModel class LuaApp: never a joined game) the moment a second
        // process exists — no waiting — or once the held one has been
        // characterless long enough that it is not merely still loading.
        if (_session is not null && pid != _attachedPid &&
            (DateTime.UtcNow - _attachedAt > CharacterlessSwitchSeconds ||
             string.Equals(_session.DataModelClass, "LuaApp", StringComparison.Ordinal)))
        {
            Diagnose($"switching to the newer Roblox (pid {pid}, {candidates.Count} running)");
            Teardown();
        }

        GameSession? session = _session;
        if (session is null || pid != _attachedPid)
        {
            if (DateTime.UtcNow < _nextAttach)
                return;

            _nextAttach = DateTime.UtcNow.AddSeconds(1.5);
            Attach(pid);
            _attachedAt = DateTime.UtcNow;
            session = _session;
            if (session is null)
                return;
        }

        if (!session.IsAlive)
        {
            Teardown();
            return;
        }

        // IsReady only covers DataModel/Workspace/Players, and the roots move
        // UNDER a working session too: joining a place replaces the DataModel
        // (the desktop app's LuaApp one is not the game), and leaving puts it
        // back. So the roots are re-resolved on a timer, not only while one is
        // missing — 700 ms is cheap and nothing here needs faster.
        bool due = DateTime.UtcNow >= _nextRootRefresh;
        if (due)
            _nextRootRefresh = DateTime.UtcNow.AddMilliseconds(700);

        if (!session.IsReady || session.NeedsRootRefresh || due)
        {
            session.Refresh();

            if (!session.IsReady)
            {
                Diagnose($"roots not ready: {session.DescribeResolution()} · {session.LastVisualEngineNote}");
                return;
            }
        }

        ApplyFov(settings, session);
        ApplyMovement(settings, session);
        ApplyNoClip(settings, session);
        ApplyFly(settings, session);
        ApplyFullbright(settings, session);
        ApplyHitbox(settings, session);
        ApplyInfiniteJump(settings, session);
        UpdateEsp(settings, session);
        UpdateAim(settings, session);
        UpdateTriggerbot(settings, session);
    }

    private static void Attach(uint pid)
    {
        var memory = new ProcessMemory(App.Log)
        {
            Method = InjectionMethods.Parse(App.Settings.InjectionMethod),
        };
        var session = new GameSession(memory, _offsets, App.Log);

        if (session.Attach(pid, retries: 1))
        {
            _session = session;
            _attachedPid = pid;
            SetStatus($"Attached to Roblox (pid {pid}) · {_offsets.Count} offsets");
            App.Log.Ok($"cheats: attached (pid {pid}) · {session.DescribeResolution()} · " +
                       $"{session.LastVisualEngineNote}");
            if (session.VisualEngine == 0)
                RefetchForInvalidTable(pid);
            return;
        }

        int error = memory.LastWin32Error;
        session.Dispose();

        SetStatus(ProcessLocator.FindPid() == 0
            ? "Roblox is not running."
            : "Could not open Roblox — the client may still be starting.");

        // The status line covers the next window; the log is the only record
        // after it scrolls away, and a refused OpenProcess is exactly what
        // "attached and did nothing" looks like from the outside.
        Diagnose($"attach to pid {pid} failed (win32 {error})");
    }

    private static void Teardown()
    {
        var session = _session;
        _session = null;
        _attachedPid = 0;
        Gate.Reset();
        TriggerGate.Reset();
        _nextTriggerAt = DateTime.MinValue;
        Volatile.Write(ref _priorityTarget, 0);
        _target = null;
        _aimActive = false;
        _probeInFlight = false;
        _lastAimSendAt = DateTime.MinValue;
        MouseAim.Reset();
        _fovApplied = false;
        _nextMovement = DateTime.MinValue;
        _nextNoClip = DateTime.MinValue;

        // Put the game's own movement numbers back before dropping the handle:
        // detaching while our speed is still in the client would leave it there
        // for the rest of the session.
        try
        {
            if (_fovApplied)
                session?.RestoreFov();
            if (_speedApplied)
                session?.RestoreWalkSpeed();
            if (_jumpApplied)
                session?.RestoreJumpPower();
            if (_noclipApplied)
                session?.TrySetNoClip(false);
            if (_fullbrightApplied)
                session?.TrySetFullbright(false);
            if (_hitboxApplied)
                session?.RestoreHitboxes();
            if (_infJumpApplied)
                session?.TrySetInfiniteJump(false);
        }
        catch (Exception ex)
        {
            App.Log.Warn($"cheats: movement restore failed - {ex.Message}");
        }

        _fovApplied = false;
        _speedApplied = false;
        _jumpApplied = false;
        _flyApplied = false;
        _lastFlyTick = DateTime.MinValue;
        _fullbrightApplied = false;
        _nextFullbright = DateTime.MinValue;
        _hitboxApplied = false;
        _hitboxLoggedScale = 0f;
        _nextHitbox = DateTime.MinValue;
        _infJumpApplied = false;
        _nextInfJump = DateTime.MinValue;

        // NOT cosmetic. A stale true here made the next attach think noclip was
        // already in force, so the "off" path restored nothing and the "on"
        // path never logged again — the switch looked dead after one off/on.
        _noclipApplied = false;

        try
        {
            session?.Dispose();
        }
        catch (Exception ex)
        {
            App.Log.Warn($"cheats: detach failed — {ex.Message}");
        }
    }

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

    // --------------------------------------------------------------- fov

    private static void ApplyFov(ZoxSettings settings, GameSession session)
    {
        if (settings.FovEnabled)
        {
            if (session.TrySetFov(settings.FovDegrees))
            {
                if (!_fovApplied)
                {
                    App.Log.Ok($"cheats: FOV {settings.FovDegrees:0.#}° written to " +
                               $"camera 0x{session.CameraAddress:X}");
                }
                _fovApplied = true;
            }
            else if (session.Workspace != 0)
            {
                Diagnose("FOV: Workspace has no CurrentCamera yet");
            }
            return;
        }

        // Switching it off must put the game's own FOV back, or the change is
        // permanent for that client.
        if (_fovApplied)
        {
            session.RestoreFov();
            _fovApplied = false;
        }
    }

    // ---------------------------------------------------------- movement

    /// <summary>
    /// WalkSpeed / JumpPower on the local Humanoid, restored when switched off.
    ///
    /// Both are plain floats at offsets the dump names, so this is a write and
    /// nothing else — no injection. The write repeats every 250 ms because a
    /// respawn hands you a fresh Humanoid with the game's own values, and a
    /// single write at toggle time would silently stop applying after it.
    /// </summary>
    /// <summary>
    /// Noclip repeats like the movement writes: a respawn hands you a new
    /// character with fresh parts, and one write at toggle time would silently
    /// stop applying. Off restores the saved CanCollide bytes.
    /// </summary>
    private static void ApplyNoClip(ZoxSettings settings, GameSession session)
    {
        if (!settings.NoclipEnabled)
        {
            if (_noclipApplied)
            {
                session.TrySetNoClip(false);
                _noclipApplied = false;
                App.Log.Info("cheats: noclip off");
            }

            return;
        }

        var now = DateTime.UtcNow;
        if (now < _nextNoClip)
            return;
        _nextNoClip = now.AddMilliseconds(250);

        bool wrote = session.TrySetNoClip(true);
        if (wrote && !_noclipApplied)
        {
            _noclipApplied = true;
            App.Log.Ok($"cheats: noclip on (CanCollide bit 0x{_offsets.PrimitiveCanCollideBit:X} "
                       + $"cleared in Primitive.Flags 0x{_offsets.PrimitiveFlags:X})");
        }
        else if (!wrote)
        {
            Diagnose(_offsets.PrimitiveFlags <= 0
                ? "noclip: the offset table has no Primitive.Flags entry"
                : !session.HasLocalPlayer
                    ? "noclip: waiting for your character to load"
                    : "noclip: the local character has no readable parts",
                key: "noclip");
        }
    }

    private static bool _noclipApplied;
    private static DateTime _nextNoClip = DateTime.MinValue;

    // ---- fly ----------------------------------------------------------

    private static bool _flyApplied;
    private static DateTime _lastFlyTick = DateTime.MinValue;

    /// <summary>
    /// Fly: every tick, move the local root part along the camera's horizontal
    /// axes with WASD, Space up, Ctrl down, and zero its velocity so gravity
    /// does not pull it down between ticks. Only reads keys while Roblox is the
    /// foreground window; otherwise it holds position.
    /// </summary>
    private static void ApplyFly(ZoxSettings settings, GameSession session)
    {
        if (!settings.FlyEnabled)
        {
            if (_flyApplied)
            {
                _flyApplied = false;
                App.Log.Info("cheats: fly off");
            }
            _lastFlyTick = DateTime.MinValue;
            return;
        }

        if (_offsets.PrimitivePosition <= 0)
        {
            Diagnose("fly: the offset table has no Primitive.Position entry", key: "fly");
            return;
        }

        var now = DateTime.UtcNow;
        float dt = _lastFlyTick == DateTime.MinValue
            ? 0.015f
            : (float)(now - _lastFlyTick).TotalSeconds;
        _lastFlyTick = now;
        if (dt <= 0f)
            return;

        var direction = Vec3.Zero;
        if (RobloxWindow.IsForeground)
        {
            float forwardInput = (RobloxWindow.IsKeyDown(0x57) ? 1f : 0f) -
                                 (RobloxWindow.IsKeyDown(0x53) ? 1f : 0f);
            float sideInput = (RobloxWindow.IsKeyDown(0x44) ? 1f : 0f) -
                              (RobloxWindow.IsKeyDown(0x41) ? 1f : 0f);
            float verticalInput = (RobloxWindow.IsKeyDown(0x20) ? 1f : 0f) -
                                  (RobloxWindow.IsKeyDown(0x11) ? 1f : 0f);

            if (forwardInput != 0f || sideInput != 0f || verticalInput != 0f)
            {
                var m = session.CameraRotation.ToRowMajor();
                var forward = new Vec3(-m[2], 0f, -m[8]);
                var right = new Vec3(m[0], 0f, m[6]);
                float fl = MathF.Sqrt(forward.X * forward.X + forward.Z * forward.Z);
                float rl = MathF.Sqrt(right.X * right.X + right.Z * right.Z);
                if (fl > 0.01f)
                    forward = new Vec3(forward.X / fl, 0f, forward.Z / fl);
                if (rl > 0.01f)
                    right = new Vec3(right.X / rl, 0f, right.Z / rl);

                direction = forward * forwardInput + right * sideInput +
                            new Vec3(0f, verticalInput, 0f);
            }
        }

        if (session.TryFly(direction, settings.FlySpeed, dt))
        {
            if (!_flyApplied)
            {
                _flyApplied = true;
                App.Log.Ok($"cheats: fly on ({settings.FlySpeed:0.#} studs/s) — WASD, Space up, Ctrl down");
            }
        }
        else
        {
            Diagnose("fly: waiting for your character's root part", key: "fly");
        }
    }

    // ---- fullbright / hitbox expander / infinite jump -----------------

    private static void ApplyFullbright(ZoxSettings settings, GameSession session)
    {
        if (!settings.FullbrightEnabled)
        {
            if (_fullbrightApplied)
            {
                session.TrySetFullbright(false);
                _fullbrightApplied = false;
                _nextFullbright = DateTime.MinValue;
                App.Log.Info("cheats: fullbright off");
            }
            return;
        }

        if (session.CanFullbright == false)
        {
            Diagnose("fullbright: the offset table has no Lighting fields", key: "fullbright");
            return;
        }

        var now = DateTime.UtcNow;
        if (now < _nextFullbright)
            return;
        _nextFullbright = now.AddMilliseconds(250);

        if (session.TrySetFullbright(true))
        {
            if (!_fullbrightApplied)
            {
                _fullbrightApplied = true;
                App.Log.Ok($"cheats: fullbright on (Lighting 0x{session.Lighting:X})");
            }
        }
        else
        {
            Diagnose("fullbright: waiting for the Lighting service", key: "fullbright");
        }
    }

    private static void ApplyHitbox(ZoxSettings settings, GameSession session)
    {
        if (!settings.HitboxExpanderEnabled)
        {
            if (_hitboxApplied)
            {
                session.RestoreHitboxes();
                _hitboxApplied = false;
                _hitboxLoggedScale = 0f;
                _nextHitbox = DateTime.MinValue;
                App.Log.Info("cheats: hitbox expander off");
            }
            return;
        }

        if (session.CanExpandHitbox == false)
        {
            Diagnose("hitbox: the offset table has no Primitive.Size entry", key: "hitbox");
            return;
        }

        var now = DateTime.UtcNow;
        if (now < _nextHitbox)
            return;
        _nextHitbox = now.AddMilliseconds(120);

        float scale = Math.Clamp(settings.HitboxScale, 1f, 500f);
        _hitboxScale = scale;
        if (session.TryExpandHitboxes(scale, out int parts))
        {
            if (!_hitboxApplied)
            {
                _hitboxApplied = true;
                App.Log.Ok($"cheats: hitbox expander on (whole body scaled to {scale:0.##} studs across the root, {parts} parts written)");
            }
            else if (MathF.Abs(_hitboxLoggedScale - scale) > 0.01f)
            {
                App.Log.Ok($"cheats: hitbox expander rescaled to {scale:0.##} studs ({parts} parts written)");
            }
            _hitboxLoggedScale = scale;
        }
        else
        {
            Diagnose("hitbox: waiting for other players' body parts", key: "hitbox");
        }
    }

    private static void ApplyInfiniteJump(ZoxSettings settings, GameSession session)
    {
        if (!settings.InfiniteJumpEnabled)
        {
            if (_infJumpApplied)
            {
                session.TrySetInfiniteJump(false);
                _infJumpApplied = false;
                _nextInfJump = DateTime.MinValue;
                App.Log.Info("cheats: infinite jump off");
            }
            return;
        }

        if (session.CanInfiniteJump == false)
        {
            Diagnose("infinite jump: the offset table has no Humanoid.Jump or JumpPower entry",
                key: "infjump");
            return;
        }

        var now = DateTime.UtcNow;
        if (now < _nextInfJump)
            return;
        _nextInfJump = now.AddMilliseconds(15);

        if (session.TrySetInfiniteJump(true))
        {
            if (!_infJumpApplied)
            {
                _infJumpApplied = true;
                App.Log.Ok("cheats: infinite jump on (Jump byte + JumpPower floor)");
            }
        }
        else
        {
            Diagnose("infinite jump: waiting for your character", key: "infjump");
        }
    }

    private static void ApplyMovement(ZoxSettings settings, GameSession session)
    {
        bool speed = settings.WalkSpeedEnabled;
        bool jump = settings.JumpPowerEnabled;

        if (!speed && !jump)
        {
            if (_speedApplied)
            {
                session.RestoreWalkSpeed();
                _speedApplied = false;
            }

            if (_jumpApplied)
            {
                session.RestoreJumpPower();
                _jumpApplied = false;
            }

            return;
        }

        var now = DateTime.UtcNow;
        if (now < _nextMovement)
            return;
        // 150 ms instead of 250 ms: a game script or the client itself can reset
        // WalkSpeed/JumpPower between writes, and that read as "works 50/50".
        _nextMovement = now.AddMilliseconds(150);

        if (speed)
        {
            if (session.TrySetWalkSpeed(settings.WalkSpeedValue))
            {
                if (!_speedApplied)
                    App.Log.Ok($"cheats: walk speed {settings.WalkSpeedValue:0.#} written " +
                               $"(client reads {session.CurrentWalkSpeed:0.#}; " +
                               $"{session.MovementNote})");
                _speedApplied = true;
            }
        }
        else if (_speedApplied)
        {
            session.RestoreWalkSpeed();
            _speedApplied = false;
        }

        if (jump)
        {
            if (session.TrySetJumpPower(settings.JumpPowerValue))
            {
                if (!_jumpApplied)
                    App.Log.Ok($"cheats: jump power {settings.JumpPowerValue:0.#} written " +
                               $"(client reads {session.CurrentJumpPower:0.#}; " +
                               $"{session.MovementNote})");
                _jumpApplied = true;
            }
        }
        else if (_jumpApplied)
        {
            session.RestoreJumpPower();
            _jumpApplied = false;
        }
    }

    // --------------------------------------------------------------- aim

    private static void UpdateAim(ZoxSettings settings, GameSession session)
    {
        if (!settings.AimbotEnabled)
        {
            Gate.Reset();
            _target = null;
            _aimActive = false;
            _probeInFlight = false;
            _lastAimSendAt = DateTime.MinValue;
            MouseAim.Reset();
            return;
        }

        var gate = Gate.Update(RobloxWindow.IsKeyDown(settings.AimbotHotkey),
            AimModes.IsToggle(settings.AimbotMode));

        if (!gate.Active)
        {
            _target = null;
            _aimActive = false;
            _probeInFlight = false;
            _lastAimSendAt = DateTime.MinValue;
            MouseAim.CancelProbe();
            return;
        }

        // Mouse input goes to the focused window. If Roblox is not it, aiming
        // would move the cursor over Zox's own UI and the calibration probe
        // would measure nothing (the game never received it).
        if (!RobloxWindow.IsForeground)
        {
            // Mouse aim is delivered to the focused window. Holding the key
            // with Zox in front therefore aims at nothing, and until now that
            // was indistinguishable from a broken aimbot.
            Diagnose("aim: Roblox is not the focused window", key: "aimfocus");
            _target = null;
            _aimActive = false;
            _probeInFlight = false;
            _lastAimSendAt = DateTime.MinValue;
            MouseAim.CancelProbe();
            return;
        }

        // The gain is measured once per session and kept across presses.
        // Resetting on every press meant a quick tap only sent the 60-count
        // probe nudge and returned before aiming, so tap-aiming never worked
        // and every press jerked the view. Teardown (new session) resets it.
        if (!_aimActive)
        {
            _aimActive = true;
            _probeInFlight = false;
            _lastAimSendAt = DateTime.MinValue;
        }

        var (cursorX, cursorY) = RobloxWindow.CursorInClient();
        if (cursorX < 0)
            return;                              // cursor is off the client

        IReadOnlyList<string> ignore = IgnoreTokensFor(settings.TargetIgnoreNames);
        var options = new AimOptions(
            settings.AimbotTargetPart,
            settings.AimbotFov,
            settings.AimbotUseFov,
            settings.AimbotPrediction,
            settings.AimbotPredictionFactor,
            ignore,
            settings.TargetMaxDistance);

        var cursor = new Vec2(cursorX, cursorY);

        // Hard lock: keep the chosen PLAYER until the key is pressed again or
        // that character is gone, instead of re-picking every 4 ms. What is
        // kept is the lock, not the point: the bone is re-read every tick, so a
        // target that strafes is followed and a target that dies is dropped.
        // Holding the picked world point froze the aim on empty ground — the
        // exact spot the body fell, for as long as the key stayed on.
        // "Switch to the closest" makes the lock yield to whoever is nearest
        // the cursor: every tick re-picks, so a player who walks into the circle
        // closer than the locked one is taken over instead of waited out.
        if (_target is not null && ignore.Count > 0 &&
            TargetFilters.Matches(_target.PlayerName, ignore))
            _target = null;

        long preferred = Volatile.Read(ref _priorityTarget);
        bool keep = settings.AimbotHardLock && !settings.AimbotAutoSwitch &&
                    preferred == 0 && _target is not null && !gate.Pressed;

        if (keep && _target is not null)
            _target = session.RefreshTarget(_target, options, cursor);

        if (!keep || _target is null)
            _target = session.PickTarget(options, cursor, preferred);

        var target = _target;
        if (target is null)
        {
            // Abort an in-flight probe but keep a measured gain: resetting it
            // here re-ran the 60-count probe nudge every time the target left
            // the circle, which jerked the view and made the aim unstable.
            _probeInFlight = false;
            _lastAimSendAt = DateTime.MinValue;
            MouseAim.CancelProbe();

            Diagnose($"aim: no target in the circle ({session.LastPlayerCount} player(s), " +
                     $"viewport {session.Viewport.X:0}x{session.Viewport.Y:0})");
            return;
        }

        var now = DateTime.UtcNow;
        float dt = Math.Clamp((float)(now - _lastAim).TotalSeconds, 0f, 0.1f);
        _lastAim = now;

        // MOUSE AIM, not the camera write. The target already has an exact
        // screen position and the camera's own angles are readable, so the move
        // is "turn the difference, measured", which needs no sensitivity
        // setting — see MouseAimPlanner.
        var current = GameMath.MatrixAngles(session.CameraRotation);
        if (!float.IsFinite(current.Yaw) || !float.IsFinite(current.Pitch))
            return;

        if (!MouseAim.IsReady)
        {
            if (_probeInFlight)
            {
                // The planner needs several ticks to see the move applied — a
                // single call 4 ms later measured an unapplied (or partial)
                // turn and produced a wildly wrong gain.
                if (MouseAim.CompleteProbe(current))
                    _probeInFlight = false;

                // Calibration that keeps failing has a cause the operator can
                // fix in one step (the camera is not in mouse-look, so the
                // probe move is dropped). Name it instead of retrying mute.
                if (MouseAim.ProbeNote.Length > 0)
                    Diagnose($"aim: calibration is not completing — {MouseAim.ProbeNote}",
                        key: "aimprobe");

                // A calibration that never completes leaves the aim sending
                // nothing for as long as the key is held, which looks exactly
                // like a dead aimbot. Record the measured gain when it lands.
                if (MouseAim.IsReady)
                {
                    App.Log.Info($"cheats: aim: calibrated " +
                                 $"{MouseAim.CountsPerRadianYaw:0}/rad yaw, " +
                                 $"{MouseAim.CountsPerRadianPitch:0}/rad pitch");
                }
            }

            if (!MouseAim.IsReady)
            {
                var (probeX, probeY) = MouseAim.NextProbe(current);
                if (probeX != 0 || probeY != 0)
                {
                    MouseInput.MoveRelative(probeX, probeY);
                    _probeInFlight = true;
                    Diagnose($"aim: measuring mouse sensitivity ({MouseAim.Phase})",
                        key: "aimprobe");
                }
            }

            return;
        }

        Vec3 cameraPosition = session.CameraPosition;
        if (cameraPosition.IsZero || !cameraPosition.IsFinite)
            return;

        // One correction per applied camera change, with a timeout in case the
        // game dropped the move. Sending again while the previous move is still
        // pending multiplies it by the ticks per frame and overshoots.
        if ((now - _lastAimSendAt).TotalMilliseconds < AimSendTimeoutMs &&
            MathF.Abs(GameMath.ShortestAngleDelta(_lastAimSendAngles.Yaw, current.Yaw)) < 0.0002f &&
            MathF.Abs(current.Pitch - _lastAimSendAngles.Pitch) < 0.0002f)
            return;

        var desired = GameMath.LookAngles(cameraPosition, target.World);
        var (dx, dy) = MouseAim.Plan(current, desired, settings.AimbotSmoothing, dt, MaxAimStep);
        if (dx != 0 || dy != 0)
        {
            MouseInput.MoveRelative(dx, dy);
            _lastAimSendAngles = current;
            _lastAimSendAt = now;
        }

        // What the aim decided, once per five seconds: the gain it measured,
        // the cursor, where the target projects and the counts it sent. "The
        // view did not move" and "the view was never asked to move" are the
        // same picture from outside, and this is the difference.
        Diagnose(() =>
            $"aim: '{target.PlayerName}' at {target.Screen.X:0},{target.Screen.Y:0} " +
            $"(cursor {cursor.X:0},{cursor.Y:0}, {target.ScreenDistance:0}px), " +
            $"yaw {current.Yaw:0.000} -> {desired.Yaw:0.000}, sending {dx},{dy} counts " +
            $"(gain yaw {MouseAim.CountsPerRadianYaw:0}/rad, " +
            $"pitch {MouseAim.CountsPerRadianPitch:0}/rad)", "aim");
    }

    // --------------------------------------------------------------- esp

    private static void UpdateEsp(ZoxSettings settings, GameSession session)
    {
        if (!settings.EspEnabled)
        {
            HideOverlay(close: false);
            HidePlayerList();
            return;
        }

        var now = DateTime.UtcNow;
        if (now < _nextEsp)
            return;

        int fps = Math.Clamp(settings.EspFps, 5, 144);
        _nextEsp = now.AddMilliseconds(1000.0 / fps);

        if (!RobloxWindow.TryGetClientRect(out int rx, out int ry, out int rw, out int rh))
        {
            Diagnose("ESP: the Roblox window was not found (title \"Roblox\")");
            HideOverlay(close: false);
            HidePlayerList();
            return;
        }

        var options = new EspOptions
        {
            Box = settings.EspBox,
            Name = settings.EspName,
            Health = settings.EspHealth,
            Distance = settings.EspDistance,
            Skeleton = settings.EspSkeleton,
            Tracers = settings.EspTracers,
            Chams = settings.EspChams,
            MaxDistance = settings.EspMaxDistance,

            // The overlay draws the FOV circle itself - same pixels, same place.
            ShowAimFov = settings.AimbotEnabled && settings.AimbotUseFov,
            AimFovRadius = settings.AimbotFov,

            // ESP extras: colour rule, radar, tracer origin, object labels.
            ColorRule = settings.EspColorRule,
            TracersFromCenter = settings.EspTracersFromCenter,
            Radar = settings.EspRadar,
            RadarRange = settings.EspRadarRange,
            Objects = settings.EspObjects,
            ObjectFilter = settings.EspObjectFilter ?? "",
            ObjectMaxDistance = settings.EspObjectMaxDistance,
        };

        // Client-relative projection: the overlay window sits exactly on the
        // client area, so its origin is (0,0) rather than the desktop.
        var frame = session.BuildEsp(options, Vec2.Zero);

        // Projecting YOUR OWN head proves the view matrix on a solo server: the
        // ESP skips you, so without this "nobody else here" and "the projection
        // is broken" look exactly the same.
        string self = "self head none";
        if (!session.LocalHeadPosition.IsZero)
        {
            self = GameMath.WorldToScreen(session.ViewMatrix, session.Viewport,
                       session.LocalHeadPosition, Vec2.Zero, out var projected)
                ? $"self head {projected.X:0},{projected.Y:0}"
                : "self head behind the camera";
        }

        // WHERE THE BOXES LANDED, not just that they exist. "5 players" in the
        // frame and nothing on screen was the whole complaint, and it cannot be
        // told from a count: a wrong view matrix still projects, it just
        // projects outside the window. So the line carries the first box, in
        // client pixels, and how many boxes actually overlap the window.
        int inside = 0;
        EspPlayer? first = null;
        foreach (var player in frame.Players)
        {
            first ??= player;
            if (player.BoxX + player.BoxW > 0 && player.BoxX < rw &&
                player.BoxY + player.BoxH > 0 && player.BoxY < rh)
                inside++;
        }

        string box = first is null
            ? "no box"
            : $"box {first.BoxX:0},{first.BoxY:0} {first.BoxW:0}x{first.BoxH:0} " +
              $"'{first.Name}' alpha {first.Alpha:0.00}";

        // The pid is in this line because there can be more than one Roblox:
        // the desktop app shell and the game are separate processes, and which
        // one is attached decides whether any of the numbers below can ever
        // produce a box.
        Diagnose(() =>
            $"ESP: {frame.Players.Count} player(s), {inside} in the window, " +
            $"{box}, viewport {frame.Viewport.X:0}x{frame.Viewport.Y:0}, " +
            $"window {rw}x{rh} (pid {_attachedPid}; local " +
            $"0x{session.LocalPlayerAddress:X} found={session.HasLocalPlayer}; " +
            $"{session.LastPlayersNote}; {self}; " +
            $"view finite={session.ViewMatrix.IsFinite}, " +
            $"camera 0x{session.CameraAddress:X})", "esp");

        var (cursorX, cursorY) = RobloxWindow.CursorInClient();
        var cursor = cursorX < 0 ? new Vec2(0, 0) : new Vec2(cursorX, cursorY);

        PostFrame(frame, cursor, new Rect(rx, ry, rw, rh), settings.EspPlayerList);
    }

    // ---------------------------------------------------------- triggerbot

    /// <summary>
    /// Triggerbot: while its hotkey is active (hold or toggle), click the left
    /// mouse button when another player is inside the small circle around the
    /// cursor. Uses the same player read and projection as the aimbot; the
    /// cooldown keeps one target to one click per interval instead of a spray.
    /// </summary>
    private static void UpdateTriggerbot(ZoxSettings settings, GameSession session)
    {
        if (!settings.TriggerbotEnabled)
        {
            TriggerGate.Reset();
            _nextTriggerAt = DateTime.MinValue;
            return;
        }

        int triggerKey = settings.TriggerbotHotkey;
        if (triggerKey is < 1 or > 0xFF)
        {
            TriggerGate.Reset();
            _nextTriggerAt = DateTime.MinValue;
            return;
        }

        bool foreground = RobloxWindow.IsForeground;
        bool toggle = !HotkeyModes.IsHold(settings.TriggerbotMode);
        bool active = TriggerGate.Update(
            foreground && RobloxWindow.IsKeyDown(triggerKey), toggle).Active;
        if (!active || !foreground)
            return;

        var now = DateTime.UtcNow;
        if (now < _nextTriggerAt)
            return;

        var (cursorX, cursorY) = RobloxWindow.CursorInClient();
        if (cursorX < 0)
            return;

        var options = new AimOptions(
            settings.TriggerbotPart,
            Triggerbot.ClampRadius(settings.TriggerbotRadius),
            UseFov: true,
            Prediction: false,
            PredictionFactor: 1f,
            IgnoreTokensFor(settings.TargetIgnoreNames),
            settings.TargetMaxDistance);

        var cursor = new Vec2(cursorX, cursorY);
        var target = session.PickTarget(options, cursor, Volatile.Read(ref _priorityTarget));
        if (target is null)
        {
            // Running the player read at 250 Hz just to find nobody under the
            // cursor is wasted CPU; 50 Hz is already faster than a human can
            // move onto a target.
            _nextTriggerAt = now.AddMilliseconds(20);
            return;
        }

        if (MouseInput.LeftClick())
        {
            _nextTriggerAt = now.AddMilliseconds(Triggerbot.ClampCooldownMs(settings.TriggerbotCooldownMs));
            Diagnose(() =>
                $"triggerbot: clicked on '{target.PlayerName}' ({target.ScreenDistance:0} px from the cursor)",
                "trigger");
        }
        else
        {
            Diagnose("triggerbot: SendInput did not accept the click", "triggerfail");
        }
    }

    /// <summary>
    /// Parsed target-filter names, cached by the raw setting so the 4 ms aim
    /// loop does not re-split the string on every tick.
    /// </summary>
    private static IReadOnlyList<string> IgnoreTokensFor(string? filter)
    {
        string key = filter ?? "";
        if (!string.Equals(key, _ignoreFilterKey, StringComparison.Ordinal))
        {
            _ignoreFilterKey = key;
            _ignoreTokens = TargetFilters.Parse(key);
        }
        return _ignoreTokens;
    }

    /// <summary>
    /// Log a state line at most every five seconds, and only when it says
    /// something new. These features fail QUIETLY by nature — a rejected read
    /// is just a zero — so without this the log shows "attached" and then
    /// nothing, which is indistinguishable from "working and nothing to draw".
    /// </summary>
    /// <param name="key">Throttle slot when the message itself changes every
    /// frame (a box's coordinates always do). Without it such a message is
    /// always "new" and would be logged 250 times a second.</param>
    private static void Diagnose(string message, string? key = null)
    {
        if (!TakeDiagnosticSlot(key ?? message))
            return;

        App.Log.Info($"cheats: {message}");
    }

    /// <summary>
    /// The same, but the message is only BUILT when it will be kept. The ESP and
    /// aim lines quote a dozen live values; formatting them on every tick and
    /// throwing almost all of them away was allocation on the hot path.
    /// </summary>
    private static void Diagnose(Func<string> build, string key)
    {
        if (!TakeDiagnosticSlot(key))
            return;

        App.Log.Info($"cheats: {build()}");
    }

    private static bool TakeDiagnosticSlot(string slot)
    {
        var now = DateTime.UtcNow;

        if (NextDiagnostic.TryGetValue(slot, out DateTime next) && now < next)
            return false;

        NextDiagnostic[slot] = now.AddSeconds(5);
        if (NextDiagnostic.Count > 32)
            NextDiagnostic.Clear();          // an ever-changing message cannot grow forever

        return true;
    }

    // The worker can produce a frame every 6 ms, and one BeginInvoke per frame
    // queues WITHOUT BOUND when the UI thread is busy (a repaint, a page load,
    // the game taking the GPU): memory grows and the overlay falls further and
    // further behind the game it is describing. Only the newest frame matters,
    // so at most one paint is ever queued and it always draws the latest one.
    //
    // ONE immutable snapshot, not three fields: the worker writes this while the
    // UI thread may still be reading the previous paint's arguments, and a Rect
    // is 32 bytes, so separate fields would let a half-updated rectangle
    // through. A reference swap is atomic.
    private sealed record PendingFrame(EspFrame Frame, Vec2 Cursor, Rect Rect, bool ShowPlayerList);

    private static PendingFrame? _pendingFrame;
    private static int _postQueued;

    private static void PostFrame(EspFrame frame, Vec2 cursor, Rect rect, bool showPlayerList)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
            return;

        _pendingFrame = new PendingFrame(frame, cursor, rect, showPlayerList);

        if (Interlocked.Exchange(ref _postQueued, 1) == 1)
            return;                      // a paint is already on its way

        dispatcher.BeginInvoke(() =>
        {
            // Cleared BEFORE painting: a frame produced during the paint must
            // queue the next one rather than be dropped.
            Interlocked.Exchange(ref _postQueued, 0);

            if (_pendingFrame is not { } pending)
                return;

            try
            {
                _overlay ??= new EspOverlayWindow();
                _overlay.UpdateFrame(pending.Frame, pending.Cursor, pending.Rect);
            }
            catch (Exception ex)
            {
                App.Log.Warn($"esp: overlay update failed - {ex.Message}");
            }

            try
            {
                if (pending.ShowPlayerList && pending.Frame.Players.Count > 0)
                {
                    _playerList ??= new PlayerListWindow();
                    _playerList.UpdateFrame(pending.Frame, pending.Rect, PriorityTarget);
                }
                else if (_playerList is { IsVisible: true })
                {
                    _playerList.Hide();
                }
            }
            catch (Exception ex)
            {
                App.Log.Warn($"esp: player list update failed - {ex.Message}");
            }
        });
    }

    private static void HidePlayerList()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
            return;

        dispatcher.BeginInvoke(() =>
        {
            try
            {
                if (_playerList is { IsVisible: true })
                    _playerList.Hide();
            }
            catch (Exception ex)
            {
                App.Log.Warn($"esp: could not hide the player list - {ex.Message}");
            }
        });
    }

    private static void ClosePlayerList()
    {
        var list = _playerList;
        _playerList = null;
        if (list is null)
            return;

        void Close()
        {
            try
            {
                list.CloseForGood();
            }
            catch (Exception ex)
            {
                App.Log.Warn($"esp: could not close the player list - {ex.Message}");
            }
        }

        if (list.Dispatcher.CheckAccess())
            Close();
        else
            list.Dispatcher.BeginInvoke(Close);
    }

    /// <summary>
    /// Close the overlay for good, synchronously when called on the UI thread.
    ///
    /// This is the shutdown path, and a BeginInvoke there is not guaranteed to
    /// run: the dispatcher is already going away, so the overlay window would
    /// stay open and keep the process alive after every visible window closed.
    /// </summary>
    private static void CloseOverlay()
    {
        var overlay = _overlay;
        _overlay = null;
        if (overlay is null)
            return;

        void Close()
        {
            try
            {
                overlay.CloseForGood();
            }
            catch (Exception ex)
            {
                App.Log.Warn($"esp: could not close the overlay — {ex.Message}");
            }
        }

        if (overlay.Dispatcher.CheckAccess())
            Close();
        else
            overlay.Dispatcher.BeginInvoke(Close);
    }

    private static void HideOverlay(bool close)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
            return;

        dispatcher.BeginInvoke(() =>
        {
            try
            {
                if (_overlay is null)
                    return;

                if (close)
                {
                    _overlay.CloseForGood();
                    _overlay = null;
                }
                else
                {
                    _overlay.Hide();
                }
            }
            catch (Exception ex)
            {
                App.Log.Warn($"esp: could not hide the overlay — {ex.Message}");
            }
        });
    }
}
