using Zox.Core.Flags;
using Zox.Core.Logging;
using Zox.Core.Memory;
using Zox.Core.Offsets;
using Zox.Core.Storage;

namespace Zox.Core.Injection;

/// <summary>Progress of a bulk operation, streamed so the UI can update live.</summary>
public readonly record struct InjectionProgress(
    string Name, FlagStatus Status, int Completed, int Total, string? Detail = null)
{
    public double Fraction => Total <= 0 ? 0 : (double)Completed / Total;
}

/// <summary>
/// Drives injection end to end: attach, resolve the offset, run the safety
/// guards, write through the engine, and remember what was there before so
/// Undo can put it back.
///
/// Ordering matters and is deliberate:
///   1. resolve the offset          -> NoOffset
///   2. ValueBuffer.Build() guard   -> Unsafe   (refuses before any write)
///   3. WriteEngine submit          -> Ok / Reverted / Rejected
/// The guard runs BEFORE the write, so a bad address is never touched.
///
/// Not thread-safe; call from one worker at a time. The UI runs these on a
/// background thread and marshals progress back.
/// </summary>
public sealed class InjectionService : IDisposable
{
    private readonly OffsetManager _offsets;
    private readonly EventSink? _log;
    private readonly ProcessMemory _mem;
    private readonly WriteEngine _engine;
    private readonly bool _ownsMem;
    private readonly List<UndoEntry> _undo = [];
    private Func<uint>? _findPid;

    /// <summary>
    /// The process the last run wrote to. Statuses are transient per client:
    /// after Roblox exits and a new one starts, an "OK" from the old process
    /// says nothing about the new one. Without this, Inject would filter every
    /// flag out as already-done and write nothing to the freshly opened game.
    /// </summary>
    private uint _lastInjectPid;

    // FuzzyOffsets gates the rescue ladder: off means exact lookups only, so
    // a wrong match can never be written to the process. The setting existed
    // from day one; the engine ignored it and always resolved fuzzily.
    private bool _fuzzy = true;

    // BatchSize / BatchPauseMs are the Settings page's Batch and Write boxes.
    // Both were saved, reloaded, and read by nothing: a flag count and a
    // millisecond value that changed no behaviour at all. They are the
    // inject loop's cadence now — write BatchSize flags, pause BatchPauseMs,
    // carry on — which is also what the row's description always claimed.
    private int _batchSize = 50;
    private int _batchPauseMs = 20;

    private sealed record UndoEntry(nuint Address, byte[] Previous, string Name);

    public InjectionService(OffsetManager offsets, EventSink? log = null)
        : this(offsets, new ProcessMemory(log), log, null, ownsMem: true)
    {
    }

    /// <summary>
    /// Inject a ProcessMemory directly — the test seam that lets the service's
    /// attach/guard/write ladder run without a real Roblox under test.
    /// </summary>
    public InjectionService(OffsetManager offsets, ProcessMemory mem,
        EventSink? log = null)
        : this(offsets, mem, log, null)
    {
    }

    /// <summary>
    /// Full test seam: a ProcessMemory and a PID locator. The locator is what
    /// <see cref="Attach"/> calls to find Roblox, so a test can hand back a PID
    /// and attach the fake memory without ever touching the real process
    /// table — even on a machine that happens to have Roblox running.
    /// </summary>
    public InjectionService(OffsetManager offsets, ProcessMemory mem,
        EventSink? log, Func<uint>? findPid, bool ownsMem = false)
    {
        _offsets = offsets;
        _log = log;
        _mem = mem;
        _engine = new WriteEngine(_mem, log);
        _findPid = findPid;
        // Only the constructor that created the ProcessMemory may dispose it.
        // The test seam accepts one from outside, and killing a caller's
        // memory object on Dispose is how a shared service stops working.
        _ownsMem = ownsMem;
    }

    /// <summary>
    /// Optional user policy: a flag whose name returns true is never written.
    /// Set by the app to <see cref="BlacklistStore.Contains"/>; kept as a
    /// delegate so Core stays free of the UI's store lifetime and tests can
    /// hand in a plain set.
    /// </summary>
    public Func<string, bool>? IsBlacklisted { get; set; }

    public bool IsAttached => _mem.IsAttached && _mem.IsAlive();
    public uint Pid => _mem.Pid;
    public nuint ModuleBase => _mem.BaseAddress;
    public bool HasUndo => _undo.Count > 0;

    /// <summary>Push UI settings into the engine so toggles apply immediately.</summary>
    public void ApplySettings(ZoxSettings s)
    {
        _fuzzy = s.FuzzyOffsets;
        _batchSize = Math.Clamp(s.BatchSize, 1, 1000);
        _batchPauseMs = Math.Clamp(s.WriteDelayMs, 0, 5000);
        _engine.DelayMs = s.ProxyDelayMs;
        _engine.VerifyWrites = s.VerifyWrites;
        _engine.UseVpex = s.VpexBypass;
        _engine.Method = InjectionMethods.Parse(s.InjectionMethod);
        _engine.ReassertEnabled = s.ReassertEnabled;
        _engine.ReassertForever = s.ReassertForever;
        _engine.ReassertIntervalMs = s.ReassertIntervalMs;
    }

    /// <summary>Attach to the running Roblox. False when it isn't running.</summary>
    public bool Attach()
    {
        uint pid = _findPid?.Invoke() ?? ProcessLocator.FindPid();
        if (pid == 0)
            return false;
        if (!IsAttached || pid != _mem.Pid)
        {
            // A PID change means a new process. The old one's re-assert entries
            // and undo baselines name addresses that no longer mean anything —
            // leaving them behind has the sweeper blasting garbage into the
            // new client's address space within one interval.
            _engine.Clear(keepReassert: false);
            _undo.Clear();
            if (!_mem.Attach(pid))
                return false;
            _engine.Start();
        }
        return true;
    }

    public void Detach()
    {
        _engine.Clear(keepReassert: false);
        _mem.Detach();
        _undo.Clear();
    }

    /// <summary>
    /// Inject a set of flags. Only those with Status == Pending are attempted,
    /// so a partial re-inject after an edit is cheap.
    /// </summary>
    public async Task<InjectionProgress> InjectAsync(
        IReadOnlyList<FlagEntry> flags,
        IProgress<InjectionProgress>? progress = null,
        int boolSize = 4,
        CancellationToken ct = default)
    {
        if (flags.Count == 0)
            return Report(progress, "", FlagStatus.Pending, 0, 0, "Nothing pending");

        var work = flags.Where(f => f.Status == FlagStatus.Pending).ToList();

        // The blacklist is checked BEFORE attaching. A run made entirely of
        // blacklisted flags should report that fact, not "Roblox is not
        // running" — and it should not open the game process for nothing.
        int skipped = MarkBlacklisted(work);
        work.RemoveAll(f => f.Status == FlagStatus.Skipped);

        if (work.Count == 0 && skipped > 0)
        {
            return Report(progress, "", FlagStatus.Skipped, 0, 0,
                         $"{skipped} flag(s) skipped by the blacklist");
        }

        // Attach even when every flag currently reads OK: that OK belongs to
        // the process the last run wrote to, and a new PID means it is stale.
        // A closed client is the honest report here, not "Nothing pending".
        if (!IsAttached && !Attach())
            return Report(progress, "", FlagStatus.Rejected, 0, 0, "Roblox is not running");

        if (_lastInjectPid != 0 && _lastInjectPid != _mem.Pid)
        {
            // New client, same list: every previous outcome was about the old
            // process. Queue the whole requested set again so Inject (and the
            // watcher's auto-inject) actually writes into the new game.
            foreach (var flag in flags)
            {
                flag.Status = FlagStatus.Pending;
                flag.Detail = null;
            }

            work = flags.ToList();
            // Every status was just reset, so this is the full skip count for
            // the new client rather than an addition to the old one.
            skipped = MarkBlacklisted(work);
            work.RemoveAll(f => f.Status == FlagStatus.Skipped);
        }

        _lastInjectPid = _mem.Pid;

        if (work.Count == 0)
        {
            return skipped > 0
                ? Report(progress, "", FlagStatus.Skipped, 0, 0,
                         $"{skipped} flag(s) skipped by the blacklist")
                : Report(progress, "", FlagStatus.Pending, 0, 0, "Nothing pending");
        }

        // Undo baselines persist across runs keyed by address: a fresh inject
        // of one edited flag must not throw away the original bytes captured
        // for the other 499. RememberUndo keeps the first baseline per address.
        int done = 0;
        var last = new InjectionProgress("", FlagStatus.Pending, 0, work.Count);

        // One address, one flag. Two names resolving to the same offset means
        // the table is ambiguous (or a stale dump collided); writing both
        // would thrash the same bytes and the last one would silently win.
        var claimed = new Dictionary<nuint, (string Name, byte[] Data)>();

        foreach (var flag in work)
            {
                if (ct.IsCancellationRequested)
                {
                    flag.Status = FlagStatus.Pending;
                    last = Report(progress, flag.Name, FlagStatus.Pending, done, work.Count,
                                  "Cancelled");
                    break;
                }

                (FlagStatus status, string? detail) = await InjectOneAsync(
                        flag, boolSize, claimed, ct)
                    .ConfigureAwait(false);
                flag.Status = status;
                flag.Detail = detail;

                done++;
                last = Report(progress, flag.Name, status, done, work.Count, detail);

                // The batch cadence. A run of several hundred ProcessMemory
                // writes back to back is a burst the client notices; pausing at a
                // boundary is what the Write/Batch boxes on Settings are for. The
                // final batch is not followed by a pause — there is nothing left
                // to be gentle about. Task.Delay so cancellation mid-pause is
                // honoured instead of blocking the worker for the full span.
                if (done < work.Count && done % _batchSize == 0 && _batchPauseMs > 0)
                    await Task.Delay(_batchPauseMs, ct).ConfigureAwait(false);
            }

            _log?.Ok($"inject: {done}/{work.Count} attempted");
            return last;
        }

        /// <summary>
    /// Mark every pending flag the user blacklisted as Skipped and return how
    /// many were marked. The entries are not removed: a skip is visible in the
    /// table, and clearing the blacklist makes them injectable again.
    /// </summary>
    private int MarkBlacklisted(List<FlagEntry> work)
    {
        if (IsBlacklisted is null)
            return 0;

        int skipped = 0;
        foreach (var flag in work)
        {
            if (!IsBlacklisted(flag.Name))
                continue;

            flag.Status = FlagStatus.Skipped;
            flag.Detail = BlacklistStore.SkipDetail;
            skipped++;
        }
        return skipped;
    }

    /// <summary>
    /// Read-only preflight: resolve, bound, probe and guard every candidate
    /// without writing a byte. The result is a count per failure, so the UI
    /// can explain a run before it starts instead of after it fails.
    /// </summary>
    public InjectionPreflight Inspect(IReadOnlyList<FlagEntry> flags, int boolSize = 4)
    {
        if (flags.Count == 0)
            return new InjectionPreflight(false, 0, 0, 0, 0, 0, 0, "Nothing selected");

        int blacklisted = 0;
        var candidates = new List<FlagEntry>(flags.Count);
        foreach (var flag in flags)
        {
            if (IsBlacklisted?.Invoke(flag.Name) == true)
            {
                blacklisted++;
                continue;
            }
            candidates.Add(flag);
        }

        if (candidates.Count == 0)
            return new InjectionPreflight(false, flags.Count, 0, 0, 0, 0, blacklisted,
                $"{blacklisted} flag(s) blacklisted");

        if (!IsAttached && !Attach())
            return new InjectionPreflight(false, flags.Count, 0, 0, 0, 0, blacklisted,
                "Roblox is not running");

        int ready = 0, noOffset = 0, unsafeCount = 0, collision = 0;
        var claimed = new Dictionary<nuint, (string Name, byte[] Data)>();

        foreach (var flag in candidates)
        {
            ulong? offset = _fuzzy
                ? _offsets.ResolveFuzzy(flag.Name)
                : _offsets.Resolve(flag.Name);

            if (offset is null || offset.Value == 0
                || (_mem.ModuleSize > 0 && offset.Value >= _mem.ModuleSize))
            {
                noOffset++;
                continue;
            }

            nuint address = _mem.BaseAddress + (nuint)offset.Value;
            byte[]? probe = _mem.Read(address, 8);
            var buffer = ValueBuffer.Build(probe, flag.Value, flag.Type, boolSize);
            if (buffer is null)
            {
                unsafeCount++;
                continue;
            }

            if (_mem.ModuleSize > 0
                && offset.Value + (ulong)buffer.Value.Data.Length > _mem.ModuleSize)
            {
                noOffset++;
                continue;
            }

                        if (claimed.TryGetValue(address, out var owner))
            {
                // Two names on one address with the same bytes are aliases:
                // the first write already sets both. Different bytes really
                // do collide.
                if (owner.Data.AsSpan().SequenceEqual(buffer.Value.Data))
                {
                    ready++;
                    continue;
                }
                collision++;
                continue;
            }
            claimed[address] = (flag.Name, buffer.Value.Data);
            ready++;
        }

        return new InjectionPreflight(true, flags.Count, ready, noOffset,
            unsafeCount, collision, blacklisted);
    }

    /// <summary>
    /// Read-only pre-inject diff: every flag is classified as Changed, Same,
    /// Unsafe, NoOffset, Collision, Blacklisted, KnownBad or Unavailable, with
    /// the current and proposed value/bytes. Runs the same resolve + probe +
    /// ValueBuffer guard ladder as InjectAsync and writes nothing. A dry run
    /// is simply reading this report without following it with InjectAsync.
    /// </summary>
    public InjectionDiffReport InspectDiff(IReadOnlyList<FlagEntry> flags, int boolSize = 4)
    {
        if (flags.Count == 0)
            return new InjectionDiffReport(false, [], "Nothing selected");

        bool anyCandidate = flags.Any(f => IsBlacklisted?.Invoke(f.Name) != true);
        if (!anyCandidate)
        {
            var blocked = flags.Select(f => new InjectionDiffRow(
                f.Name, f.Value, f.Type, InjectionDiffKind.Blacklisted,
                null, null, "on the blacklist")).ToList();
            return new InjectionDiffReport(false, blocked,
                $"{blocked.Count} flag(s) blacklisted");
        }

        bool attached = IsAttached || Attach();
        var rows = new List<InjectionDiffRow>(flags.Count);
        var claimed = new Dictionary<nuint, (string Name, byte[] Data)>();

        foreach (var flag in flags)
        {
            if (IsBlacklisted?.Invoke(flag.Name) == true)
            {
                rows.Add(new InjectionDiffRow(flag.Name, flag.Value, flag.Type,
                    InjectionDiffKind.Blacklisted, null, null, "on the blacklist"));
                continue;
            }

            if (!attached)
            {
                rows.Add(new InjectionDiffRow(flag.Name, flag.Value, flag.Type,
                    InjectionDiffKind.Unavailable, null, null, "Roblox is not running"));
                continue;
            }

            if (KnownBadWrites.TryGetValue(flag.Name, out string? badReason))
            {
                rows.Add(new InjectionDiffRow(flag.Name, flag.Value, flag.Type,
                    InjectionDiffKind.KnownBad, null, null, badReason));
                continue;
            }

            ulong? offset = _fuzzy
                ? _offsets.ResolveFuzzy(flag.Name)
                : _offsets.Resolve(flag.Name);

            if (offset is null || offset.Value == 0)
            {
                rows.Add(new InjectionDiffRow(flag.Name, flag.Value, flag.Type,
                    InjectionDiffKind.NoOffset, null, null,
                    "no offset - try Update Offsets"));
                continue;
            }

            if (_mem.ModuleSize > 0 && offset.Value >= _mem.ModuleSize)
            {
                rows.Add(new InjectionDiffRow(flag.Name, flag.Value, flag.Type,
                    InjectionDiffKind.NoOffset, null, null,
                    "offset is outside Roblox - the table looks stale",
                    offset, null));
                continue;
            }

            nuint address = _mem.BaseAddress + (nuint)offset.Value;
            byte[]? probe = _mem.Read(address, 8);
            var buffer = ValueBuffer.Build(probe, flag.Value, flag.Type, boolSize);
            if (buffer is null)
            {
                string? currentBad = probe is null
                    ? null
                    : ValueBuffer.Describe(probe, flag.Type);
                rows.Add(new InjectionDiffRow(flag.Name, flag.Value, flag.Type,
                    InjectionDiffKind.Unsafe, currentBad, flag.Value,
                    "address doesn't look like this type",
                    offset, address, probe is null ? null : Hex(probe)));
                continue;
            }

            if (_mem.ModuleSize > 0
                && offset.Value + (ulong)buffer.Value.Data.Length > _mem.ModuleSize)
            {
                rows.Add(new InjectionDiffRow(flag.Name, flag.Value, flag.Type,
                    InjectionDiffKind.NoOffset, null, null,
                    "offset is outside Roblox - the table looks stale",
                    offset, address));
                continue;
            }

            byte[] data = buffer.Value.Data;
            string proposed = ValueBuffer.Describe(data, flag.Type);
            int len = data.Length;
            byte[]? before = probe is { } p && p.Length >= len ? p[..len] : _mem.Read(address, len);
            bool same;
            if (flag.Type == "string")
            {
                byte[]? actual = _mem.Read(address, len + 1);
                same = actual is not null && ValueBuffer.Matches(actual, data, "string");
                if (actual is not null && actual.Length >= len)
                    before = actual[..len];
            }
            else
            {
                same = before is not null && before.AsSpan().SequenceEqual(data);
            }

            string? current = before is null ? null : ValueBuffer.Describe(before, flag.Type);
            string beforeHex = before is null ? "" : Hex(before);
            string afterHex = Hex(data);

            if (claimed.TryGetValue(address, out var owner))
            {
                if (owner.Data.AsSpan().SequenceEqual(data))
                {
                    rows.Add(new InjectionDiffRow(flag.Name, flag.Value, flag.Type,
                        same ? InjectionDiffKind.Same : InjectionDiffKind.Changed,
                        current, proposed,
                        $"same address as {owner.Name} (identical bytes)",
                        offset, address, beforeHex, afterHex));
                }
                else
                {
                    rows.Add(new InjectionDiffRow(flag.Name, flag.Value, flag.Type,
                        InjectionDiffKind.Collision, current, proposed,
                        $"same address as {owner.Name} - offset table collision",
                        offset, address, beforeHex, afterHex));
                }
                continue;
            }

            claimed[address] = (flag.Name, data);
            rows.Add(new InjectionDiffRow(flag.Name, flag.Value, flag.Type,
                same ? InjectionDiffKind.Same : InjectionDiffKind.Changed,
                current, proposed, same ? "already set" : null,
                offset, address, beforeHex, afterHex));
        }

        return new InjectionDiffReport(attached, rows,
            attached ? null : "Roblox is not running");
    }

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes);

    /// <summary>
    /// Full read-only diagnosis for one flag: address/RVA, module size, page
    /// protection, table freshness, live vs proposed bytes, guard result,
    /// configured method and syscall availability, and the last landed write
    /// path. Writes nothing.
    /// </summary>
    public InjectionDiagnosis Diagnose(FlagEntry flag, int boolSize = 4,
        string clientVersion = "")
    {
        bool attached = IsAttached || Attach();
        string tableVersion = _offsets.TableClientVersion;
        bool? tableMatches = tableVersion.Length > 0 && clientVersion.Length > 0
            ? string.Equals(tableVersion, clientVersion, StringComparison.OrdinalIgnoreCase)
            : null;

        bool blacklisted = IsBlacklisted?.Invoke(flag.Name) == true;
        bool knownBad = KnownBadWrites.TryGetValue(flag.Name, out string? badReason);

        ulong? offset = null;
        nuint? address = null;
        ProcessMemory.PageProtectionInfo? page = null;
        string? current = null;
        string? proposed = null;
        string? beforeHex = null;
        string? afterHex = null;
        string? guardIssue = null;
        bool same = false;
        bool undoHeld = false;

        if (!attached)
        {
            guardIssue = "Roblox is not running";
        }
        else
        {
            offset = _fuzzy
                ? _offsets.ResolveFuzzy(flag.Name)
                : _offsets.Resolve(flag.Name);

            if (offset is null || offset.Value == 0)
            {
                guardIssue = "no offset - try Update Offsets";
            }
            else if (_mem.ModuleSize > 0 && offset.Value >= _mem.ModuleSize)
            {
                guardIssue = "offset is outside Roblox - the table looks stale";
            }
            else
            {
                nuint resolvedAddress = _mem.BaseAddress + (nuint)offset.Value;
                address = resolvedAddress;
                page = _mem.QueryPage(resolvedAddress);
                byte[]? probe = _mem.Read(resolvedAddress, 8);
                var buffer = ValueBuffer.Build(probe, flag.Value, flag.Type, boolSize);
                if (buffer is null)
                {
                    guardIssue = probe is null
                        ? "address is not readable"
                        : "address doesn't look like this type";
                    if (probe is not null)
                        current = ValueBuffer.Describe(probe, flag.Type);
                }
                else if (_mem.ModuleSize > 0
                    && offset.Value + (ulong)buffer.Value.Data.Length > _mem.ModuleSize)
                {
                    guardIssue = "offset is outside Roblox - the table looks stale";
                }
                else
                {
                    byte[] data = buffer.Value.Data;
                    proposed = ValueBuffer.Describe(data, flag.Type);
                    int len = data.Length;
                    byte[]? before = probe is { } p && p.Length >= len
                        ? p[..len]
                        : _mem.Read(resolvedAddress, len);
                    if (flag.Type == "string")
                    {
                        byte[]? actual = _mem.Read(resolvedAddress, len + 1);
                        same = actual is not null
                            && ValueBuffer.Matches(actual, data, "string");
                        if (actual is not null && actual.Length >= len)
                            before = actual[..len];
                    }
                    else
                    {
                        same = before is not null && before.AsSpan().SequenceEqual(data);
                    }

                    current = before is null
                        ? null
                        : ValueBuffer.Describe(before, flag.Type);
                    beforeHex = before is null ? null : Hex(before);
                    afterHex = Hex(data);
                }
                undoHeld = _undo.Any(u => u.Address == resolvedAddress);
            }
        }

        if (!attached)
            guardIssue ??= "Roblox is not running";
        else if (blacklisted)
            guardIssue ??= "blacklisted - Zox will never write it";
        else if (knownBad)
            guardIssue ??= badReason ?? "known to break the client";
        else if (guardIssue is null && same)
            guardIssue = null; // ready, but the value is already set

        bool wouldWrite = attached && !blacklisted && !knownBad
            && guardIssue is null && !same;

        InjectionMethod method = _mem.Method;
        string lastPath = _mem.LastWritePath;
        string text = InjectionDiagnosis.Format(
            attached, flag.Name, flag.Value, flag.Type,
            blacklisted, knownBad, badReason,
            offset, address, _mem.BaseAddress, _mem.ModuleSize,
            tableVersion, clientVersion, tableMatches, page,
            current, proposed, beforeHex, afterHex, guardIssue,
            undoHeld, wouldWrite, method,
            DirectSyscall.IsAvailable, IndirectSyscall.IsAvailable, lastPath);

        return new InjectionDiagnosis(
            attached, flag.Name, flag.Value, flag.Type,
            blacklisted, knownBad, badReason,
            offset, address, _mem.BaseAddress, _mem.ModuleSize,
            tableVersion, clientVersion, tableMatches, page,
            current, proposed, beforeHex, afterHex, guardIssue,
            undoHeld, wouldWrite, method,
            DirectSyscall.IsAvailable, IndirectSyscall.IsAvailable,
            lastPath, text);
    }

    /// <summary>
    /// Panic path: stop re-asserting, drop queued writes and re-assert entries,
    /// then restore every captured baseline. Re-assert stays off until the
    /// engine is next configured from settings.
    /// </summary>
    public async Task<int> RestoreEverythingAsync(
        IProgress<InjectionProgress>? progress = null,
        CancellationToken ct = default)
    {
        _engine.ReassertEnabled = false;
        _engine.Clear(keepReassert: false);
        if (!IsAttached || _undo.Count == 0)
            return 0;
        return await UndoAsync(progress, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The value currently at a flag's address, formatted for the row. Null
    /// when there is no client, no offset, or the address cannot be read.
    /// </summary>
    public string? ReadCurrent(FlagEntry flag, int boolSize = 4)
    {
        if (!IsAttached || AddressOf(flag) is not { } address)
            return null;

        int length = flag.Type == "string"
            ? Math.Clamp(ValueBuffer.ExpectedBytes(flag.Value, flag.Type, boolSize)
                ?.Length ?? 1, 1, 256)
            : flag.Type == "bool" && boolSize == 1 ? 1 : 4;

        byte[]? bytes = _mem.Read(address, length);
        return bytes is null ? null : ValueBuffer.Describe(bytes, flag.Type);
    }

    /// <summary>True when this exact flag has an undo baseline from the last run.</summary>
    public bool HasUndoFor(FlagEntry flag) =>
        AddressOf(flag) is { } address && _undo.Any(u => u.Address == address);

    /// <summary>Record the original bytes for an address once; never replace
    /// an existing baseline (the first value seen is the game's own).</summary>
    private void RememberUndo(nuint address, byte[] previous, string name)
    {
        if (!_undo.Any(u => u.Address == address))
            _undo.Add(new UndoEntry(address, (byte[])previous.Clone(), name));
    }

    /// <summary>
    /// Restore ONE flag's original bytes. UndoAsync is the bulk operation;
    /// this is the same read-back-verified restore, scoped to one address, and
    /// it removes only that baseline so the rest of the undo set survives.
    /// </summary>
    public async Task<bool> UndoOneAsync(FlagEntry flag, CancellationToken ct = default)
    {
        if (!IsAttached || AddressOf(flag) is not { } address)
            return false;

        var entry = _undo.LastOrDefault(u => u.Address == address);
        if (entry is null)
            return false;

        ct.ThrowIfCancellationRequested();

        bool ok = await _engine
            .RestoreAndWaitAsync(address, entry.Previous, TimeSpan.FromSeconds(10), ct)
            .ConfigureAwait(false) == WriteStatus.Ok;

        flag.Status = ok ? FlagStatus.Pending : FlagStatus.Rejected;
        flag.Detail = ok
            ? "original restored"
            : "restore failed — Roblox re-applied the value";

        if (ok)
        {
            _undo.Remove(entry);
            _log?.Ok($"undo: restored {flag.Name} individually");
        }
        return ok;
    }

    /// <summary>The address this flag resolves to right now, or null.</summary>
    private nuint? AddressOf(FlagEntry flag)
    {
        if (!_mem.IsAttached || _mem.BaseAddress == 0)
            return null;

        ulong? offset = flag.Offset;
        if (offset is null || offset.Value == 0)
        {
            offset = _fuzzy
                ? _offsets.ResolveFuzzy(flag.Name)
                : _offsets.Resolve(flag.Name);
        }

        if (offset is null || offset.Value == 0
            || (_mem.ModuleSize > 0 && offset.Value >= _mem.ModuleSize))
            return null;

        return _mem.BaseAddress + (nuint)offset.Value;
    }

    /// <summary>
    /// Flags that break Roblox when written, even though the write itself looks
    /// valid. A ring of names, each isolated by bisection on
    /// version-88aaf40a21dd48a5 (2026-12-18):
    ///  - FIntTaskSchedulerMaxNumOfJobs=86 (the client held 262144) produced a
    ///    stack overflow (0xC00000FD at RobloxPlayerBeta+0x64F4C07) about 1–2 s
    ///    after the place finished joining. Skipping it keeps the join alive.
    ///  - DFIntSignalRHubConnectionBaseRetryTimeMs: on version-88aaf40a21dd48a5
    ///    the downloaded community table pointed it at 0x86C09A8; writing 100
    ///    there at startup enlarged the whole Roblox UI ~3x (the flag's write
    ///    is not worth the risk on any build).
    /// Skipping these keeps the client stable even with a stale or wrong table.
    /// </summary>
    private static readonly Dictionary<string, string> KnownBadWrites =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["FIntTaskSchedulerMaxNumOfJobs"] =
                "known to crash Roblox on join (task scheduler stack overflow)",
            ["DFIntSignalRHubConnectionBaseRetryTimeMs"] =
                "known to enlarge the Roblox UI on start (wrong offset in the downloaded table)",
        };

    /// <summary>Resolve, guard, write. Returns the outcome for one flag.</summary>
        private async Task<(FlagStatus, string?)> InjectOneAsync(
            FlagEntry flag, int boolSize, Dictionary<nuint, (string Name, byte[] Data)> claimed,
            CancellationToken ct)
    {
        // 0. flags that break the client when written. A valid-looking write
        //    is not enough if the value itself breaks the engine on join or
        //    the wrong address corrupts an unrelated game value.
        if (KnownBadWrites.TryGetValue(flag.Name, out string? badReason))
            return (FlagStatus.Unsafe, $"skipped: {badReason}");

        // 1. offset — fuzzy is a user setting, not a given: with it off, an
        //    ambiguous name must report NO OFFSET rather than guess.
        ulong? offset = _fuzzy
            ? _offsets.ResolveFuzzy(flag.Name)
            : _offsets.Resolve(flag.Name);
        flag.Offset = offset;
        if (offset is null || offset.Value == 0)
            return (FlagStatus.NoOffset, "no offset — try Update Offsets");

        // An offset past the end of the module cannot name a flag in THIS
        // build, so the table it came from is for a different client. Ported
        // from vanta_injector's stale check, which reports exactly this as "no
        // offset": without it, a stale dump reads as forty different addresses
        // that "don't look like" their type, which says nothing useful.
        // The zero check above matters too: offset 0 IS the module base, i.e.
        // the PE header — a resolve that lands there is a miss dressed as a hit.
        if (_mem.ModuleSize > 0 && offset.Value >= _mem.ModuleSize)
            return (FlagStatus.NoOffset, "offset is outside Roblox — the table looks stale");

        nuint address = _mem.BaseAddress + (nuint)offset.Value;

        // 2. guard — ValueBuffer checks the live bytes and refuses anything
        //    that doesn't plausibly match the declared type. Runs BEFORE any
        //    write. The 8-byte window is read ONCE and reused as the undo
        //    baseline for scalars; the old path read the same address twice
        //    per flag.
        byte[]? probe = _mem.Read(address, 8);
        var buffer = ValueBuffer.Build(probe, flag.Value, flag.Type, boolSize);
        if (buffer is null)
            return (FlagStatus.Unsafe, "address doesn't look like this type");

        // A buffer that ends past the module's last byte is not addressable
        // either: a 4-byte write at ModuleSize - 2 spills two bytes into
        // whatever follows it. Check the length actually being written, not
        // just the starting offset.
        if (_mem.ModuleSize > 0
            && offset.Value + (ulong)buffer.Value.Data.Length > _mem.ModuleSize)
            return (FlagStatus.NoOffset, "offset is outside Roblox — the table looks stale");

        // 2b. the collision check. Claimed after the guards so an unreadable
        //     address still reports UNSAFE rather than blaming its neighbour.
        if (claimed.TryGetValue(address, out var owner))
        {
            if (owner.Data.AsSpan().SequenceEqual(buffer.Value.Data))
                return (FlagStatus.Ok, $"same value as {owner.Name}");
            return (FlagStatus.Unsafe, $"same address as {owner.Name} — offset table collision");
        }
        claimed[address] = (flag.Name, buffer.Value.Data);

        // 3. remember the original for Undo, and notice a flag that is already
        //    exactly what the user asked for. vanta_injector counts those as OK
        //    and skips the write; writing anyway is not wrong, but it is a
        //    pointless memory change on every single inject, and fewer writes
        //    is the point of the whole guard ladder.
        byte[]? previous = probe is { } p && p.Length >= buffer.Value.Data.Length
            ? p[..buffer.Value.Data.Length]
            : _mem.Read(address, buffer.Value.Data.Length);
        if (previous is not null)
        {
            // Not for strings: the bytes we would write are a UTF-8 prefix of
            // whatever is there, so a longer string could share our prefix and
            // look "already set". Scalars compare byte-for-byte, no guessing.
            if (buffer.Value.Kind != "string"
                && previous.AsSpan().SequenceEqual(buffer.Value.Data))
                return (FlagStatus.Ok, "already set");

            // One baseline per address. Two flags sharing an offset would
            // otherwise queue two restores and put the second one back on
            // top — Undo would then restore the *injected* value, not the
            // original. The baseline also survives later inject runs: the
            // first value seen is the game's own, and re-injecting an edited
            // flag must not replace it with our previous injected value.
            RememberUndo(address, previous, flag.Name);
        }

        // 4. write through the engine (verify + VPEX + retry happen inside).
        // Await, never block: this runs on a worker thread and blocking a
        // thread that the engine may need to pump continuations back onto is
        // the deadlock shape. The timeout bounds the wait so a stuck job
        // surfaces as Rejected instead of hanging the run.
        // Task.WaitAsync throws on expiry — catch it so one stuck write
        // does not abort the whole run and leave the remaining flags with
        // no Detail.
        WriteStatus status;
        try
        {
            WriteJob job = await _engine
                .SubmitAndWaitAsync(address, buffer.Value.Data,
                    TimeSpan.FromSeconds(10), ct)
                .ConfigureAwait(false);
            status = job.Status;
        }
        catch (TimeoutException)
        {
            return (FlagStatus.Rejected, "write timed out");
        }

        return status switch
        {
            WriteStatus.Ok => (FlagStatus.Ok, null),
            WriteStatus.Reverted => (FlagStatus.Reverted, "Roblox changed it back"),
            WriteStatus.Abandoned => (FlagStatus.Rejected, "write abandoned"),
            _ => (FlagStatus.Rejected, $"Win32 error {_mem.LastWin32Error}"),
        };
    }

    /// <summary>
    /// Restore every byte captured by the last inject.
    ///
    /// The status reports the READ-BACK, not the write: a Write() that returns
    /// true can still be gone a moment later, so "restored" means the bytes we
    /// wrote are actually there. A failed read-back is reported honestly
    /// rather than being waved through as a success.
    /// </summary>
    public async Task<int> UndoAsync(IProgress<InjectionProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (!IsAttached)
            return 0;
        if (_undo.Count == 0)
            return 0;

        int done = 0;
        var entries = _undo.ToList();
        entries.Reverse();       // LIFO: newest baseline first

        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();

            // The restore goes through the engine's write queue: it clears the
            // re-assert entry and the write is serialised with the worker and
            // sweeper instead of racing them on the caller's thread.
            bool ok = await _engine
                .RestoreAndWaitAsync(entry.Address, entry.Previous,
                    TimeSpan.FromSeconds(10), ct)
                .ConfigureAwait(false) == WriteStatus.Ok;

            if (ok)
                _undo.Remove(entry);
            done++;
            progress?.Report(new InjectionProgress(entry.Name,
                ok ? FlagStatus.Pending : FlagStatus.Rejected,
                done, entries.Count,
                ok ? "restored" : "restore failed — Roblox re-applied the value"));
        }

        _log?.Ok($"undo: restored {done} value(s)");
        return done;
    }

    /// <summary>
    /// Re-read every OK flag and mark the ones Roblox has changed back.
    ///
    /// Reuses <see cref="FlagEntry.Offset"/> when the flag was injected this
    /// session — that is the address the write landed at, and re-resolving
    /// fuzzily can drift to a different candidate. Only falls back to a fresh
    /// resolve when no offset is recorded.
    /// </summary>
    public int VerifyAll(IReadOnlyList<FlagEntry> flags, int boolSize = 4)
    {
        if (!IsAttached)
            return 0;

        int changed = 0;
        foreach (var flag in flags)
        {
            if (flag.Status != FlagStatus.Ok)
                continue;

            ulong? offset = flag.Offset
                ?? (_fuzzy ? _offsets.ResolveFuzzy(flag.Name)
                           : _offsets.Resolve(flag.Name));
            if (offset is null || offset.Value == 0)
            {
                flag.Status = FlagStatus.NoOffset;
                changed++;
                continue;
            }

            nuint address = _mem.BaseAddress + (nuint)offset.Value;
            byte[]? expected = ValueBuffer.ExpectedBytes(flag.Value, flag.Type, boolSize);
            if (expected is null)
                continue;

            // Strings: read one byte past our buffer so the semantic compare
            // can prove the NUL lands at OUR value's end rather than inside a
            // longer live string that merely shares the prefix.
            int readLength = flag.Type == "string" ? expected.Length + 1 : expected.Length;
            byte[]? actual = _mem.Read(address, readLength);
            if (actual is null)
            {
                flag.Status = FlagStatus.Unsafe;
                flag.Detail = "address no longer readable";
                changed++;
                continue;
            }

            if (!ValueBuffer.Matches(actual, expected, flag.Type))
            {
                flag.Status = FlagStatus.Reverted;
                flag.Detail = $"value differs — currently " +
                    $"{ValueBuffer.Describe(actual, flag.Type)}; Roblox overwrote it";
                changed++;
            }
        }

        if (changed > 0)
            _log?.Warn($"verify: {changed} flag(s) no longer match");
        return changed;
    }

    private static InjectionProgress Report(IProgress<InjectionProgress>? progress,
        string name, FlagStatus status, int done, int total, string? detail)
    {
        var p = new InjectionProgress(name, status, done, total, detail);
        progress?.Report(p);
        return p;
    }

    public void Dispose()
    {
        _engine.Dispose();
        if (_ownsMem)
            _mem.Dispose();
    }
}