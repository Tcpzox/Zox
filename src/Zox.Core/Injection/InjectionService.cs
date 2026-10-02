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
    private readonly List<UndoEntry> _undo = [];

    private sealed record UndoEntry(nuint Address, byte[] Previous, string Name);

    public InjectionService(OffsetManager offsets, EventSink? log = null)
    {
        _offsets = offsets;
        _log = log;
        _mem = new ProcessMemory(log);
        _engine = new WriteEngine(_mem, log);
    }

    public bool IsAttached => _mem.IsAttached && _mem.IsAlive();
    public uint Pid => _mem.Pid;
    public nuint ModuleBase => _mem.BaseAddress;
    public bool HasUndo => _undo.Count > 0;

    /// <summary>Push UI settings into the engine so toggles apply immediately.</summary>
    public void ApplySettings(ZoxSettings s)
    {
        _engine.DelayMs = s.ProxyDelayMs;
        _engine.VerifyWrites = s.VerifyWrites;
        _engine.UseVpex = s.VpexBypass;
        _engine.ReassertEnabled = s.ReassertEnabled;
        _engine.ReassertForever = s.ReassertForever;
        _engine.ReassertIntervalMs = s.ReassertIntervalMs;
    }

    /// <summary>Attach to the running Roblox. False when it isn't running.</summary>
    public bool Attach()
    {
        uint pid = ProcessLocator.FindPid();
        if (pid == 0)
            return false;
        if (!IsAttached || pid != _mem.Pid)
        {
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
        int boolSize = 1,
        CancellationToken ct = default)
    {
        if (!IsAttached && !Attach())
            return Report(progress, "", FlagStatus.Rejected, 0, 0, "Roblox is not running");

        var work = flags.Where(f => f.Status == FlagStatus.Pending).ToList();
        if (work.Count == 0)
            return Report(progress, "", FlagStatus.Pending, 0, 0, "Nothing pending");

        // Undo state is per-run: a new inject starts a fresh baseline.
        _undo.Clear();

        int done = 0;
        var last = new InjectionProgress("", FlagStatus.Pending, 0, work.Count);

        foreach (var flag in work)
        {
            if (ct.IsCancellationRequested)
            {
                flag.Status = FlagStatus.Pending;
                last = Report(progress, flag.Name, FlagStatus.Pending, done, work.Count,
                              "Cancelled");
                break;
            }

            (FlagStatus status, string? detail) = InjectOne(flag, boolSize);
            flag.Status = status;
            flag.Detail = detail;

            done++;
            last = Report(progress, flag.Name, status, done, work.Count, detail);
        }

        _log?.Ok($"inject: {done}/{work.Count} attempted");
        return last;
    }

    /// <summary>Resolve, guard, write. Returns the outcome for one flag.</summary>
    private (FlagStatus, string?) InjectOne(FlagEntry flag, int boolSize)
    {
        // 1. offset
        ulong? offset = _offsets.ResolveFuzzy(flag.Name);
        flag.Offset = offset;
        if (offset is null)
            return (FlagStatus.NoOffset, "no offset — try Update Offsets");

        nuint address = _mem.BaseAddress + (nuint)offset.Value;

        // 2. guard — ValueBuffer reads the live bytes and refuses anything that
        //    doesn't plausibly match the declared type. Runs BEFORE any write.
        var buffer = ValueBuffer.Build(_mem, address, flag.Value, flag.Type, boolSize);
        if (buffer is null)
            return (FlagStatus.Unsafe, "address doesn't look like this type");

        // 3. remember the original for Undo
        byte[]? previous = _mem.Read(address, buffer.Value.Data.Length);
        if (previous is not null)
        {
            _undo.Add(new UndoEntry(address, previous, flag.Name));
        }

        // 4. write through the engine (verify + VPEX + retry happen inside)
        WriteJob job = _engine
            .SubmitAndWaitAsync(address, buffer.Value.Data, TimeSpan.FromSeconds(10))
            .GetAwaiter().GetResult();

        return job.Status switch
        {
            WriteStatus.Ok => (FlagStatus.Ok, null),
            WriteStatus.Reverted => (FlagStatus.Reverted, "Roblox changed it back"),
            _ => (FlagStatus.Rejected, $"Win32 error {_mem.LastWin32Error}"),
        };
    }

    /// <summary>Restore every byte captured by the last inject.</summary>
    public async Task<int> UndoAsync(IProgress<InjectionProgress>? progress = null)
    {
        if (!IsAttached)
            return 0;
        if (_undo.Count == 0)
            return 0;

        int done = 0;
        var entries = _undo.ToList();
        foreach (var entry in entries)
        {
            bool ok = _mem.Write(entry.Address, entry.Previous);
            if (!ok && _engine.UseVpex)
                ok = _mem.WriteWithProtection(entry.Address, entry.Previous);

            done++;
            progress?.Report(new InjectionProgress(entry.Name,
                ok ? FlagStatus.Pending : FlagStatus.Rejected,
                done, entries.Count,
                ok ? "restored" : "restore failed"));
        }

        _undo.Clear();
        _log?.Ok($"undo: restored {done} value(s)");
        return done;
    }

    /// <summary>
    /// Re-read every OK flag and mark the ones Roblox has changed back.
    /// Synchronous and cheap — reads only, never writes.
    /// </summary>
    public int VerifyAll(IReadOnlyList<FlagEntry> flags, int boolSize = 1)
    {
        if (!IsAttached)
            return 0;

        int changed = 0;
        foreach (var flag in flags)
        {
            if (flag.Status != FlagStatus.Ok)
                continue;

            ulong? offset = _offsets.ResolveFuzzy(flag.Name);
            if (offset is null)
            {
                flag.Status = FlagStatus.NoOffset;
                changed++;
                continue;
            }

            nuint address = _mem.BaseAddress + (nuint)offset.Value;
            byte[]? expected = ValueBuffer.ExpectedBytes(flag.Value, flag.Type, boolSize);
            if (expected is null)
                continue;

            byte[]? actual = _mem.Read(address, expected.Length);
            if (actual is null)
            {
                flag.Status = FlagStatus.Unsafe;
                flag.Detail = "address no longer readable";
                changed++;
                continue;
            }

            if (!actual.AsSpan().SequenceEqual(expected))
            {
                flag.Status = FlagStatus.Reverted;
                flag.Detail = "value differs — Roblox overwrote it";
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
        _mem.Dispose();
    }
}