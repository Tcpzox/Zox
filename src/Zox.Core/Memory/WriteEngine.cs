using Zox.Core.Logging;

namespace Zox.Core.Memory;

/// <summary>Outcome of a queued write job.</summary>
public enum WriteStatus
{
    Pending,
    Ok,
    Rejected,   // write (and VPEX fallback) refused
    Reverted,   // wrote but the value didn't stick
    Abandoned,  // caller stopped waiting; the job must not touch memory
}

/// <summary>One queued write. Await via WaitCompleted, or poll Status.</summary>
public sealed class WriteJob
{
    private volatile WriteStatus _status = WriteStatus.Pending;
    private volatile bool _abandoned;
    private readonly TaskCompletionSource _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal WriteJob(nuint address, byte[] data)
    {
        Address = address;
        Data = data;
    }

    public nuint Address { get; }
    public byte[] Data { get; }
    public WriteStatus Status { get => _status; internal set => _status = value; }
    public Task Completion => _tcs.Task;

    /// <summary>
    /// True once the caller stopped waiting. The worker checks this before it
    /// touches memory, so a job that timed out on the caller's side is not
    /// silently executed ten seconds later — which is exactly what used to
    /// happen: InjectAsync reported "write timed out", then the queued write
    /// landed anyway, after the run had already moved on.
    /// </summary>
    public bool IsAbandoned => _abandoned;

    /// <summary>
    /// Give up on this job. Safe from any thread; the worker may already be
    /// inside ProcessJob, which re-checks the flag between attempts.
    /// </summary>
    public void Abandon()
    {
        if (_abandoned)
            return;
        _abandoned = true;
        Status = WriteStatus.Abandoned;
        Complete();
    }

    internal void Complete() => _tcs.TrySetResult();
}

/// <summary>
/// Serialised write engine — port of ProxyEngine from vanta_injector.py.
///
/// Own thread processes a write queue: probe -> write (VPEX fallback) ->
/// read-back verify, retry with backoff, restore-on-total-fail. A sweeper
/// re-asserts reverted writes (bounded: 5 tries / 30 s, or forever).
/// All settings are plain fields so the UI can change them live.
/// </summary>
public sealed class WriteEngine : IDisposable
{
    private readonly ProcessMemory _mem;
    private readonly EventSink? _log;
    private readonly object _gate = new();
    private readonly Queue<WriteJob> _queue = new();
    private readonly List<ReassertEntry> _reassert = [];
    private readonly CancellationTokenSource _cts = new();
    private volatile bool _disposed;
    private int _deadProbes;

    // live-tunable settings (mirror ZoxSettings; UI updates these directly)
    public int DelayMs { get; set; } = 3;
    public bool VerifyWrites { get; set; }
    public bool UseVpex { get; set; } = true;
    public bool ReassertEnabled { get; set; } = true;
    public bool ReassertForever { get; set; }
    public int ReassertIntervalMs { get; set; } = 1200;

    /// <summary>
    /// Write attempts before the job is declared failed and the original bytes
    /// are restored. Four matches the proven v3.1 cadence; the property exists
    /// so a slow client can be given more tries without a rebuild.
    /// </summary>
    public int MaxAttempts { get; set; } = 4;

    private sealed class ReassertEntry
    {
        public required nuint Address;
        public required byte[] Data;
        public int Count;
        /// <summary>Immutable registration time. Expiry derives from this, not
        /// from "now", so flipping forever-mode off cannot hand an entry a
        /// fresh 30-second window.</summary>
        public required DateTimeOffset CreatedAt;
        public DateTimeOffset? ExpiresAt;   // null = forever
    }

    public WriteEngine(ProcessMemory mem, EventSink? log = null)
    {
        _mem = mem;
        _log = log;
    }

    // ------------------------------------------------------------ public API

    /// <summary>Queue a write without waiting; observe via job.Completion.
    /// Jobs submitted after Dispose are rejected immediately (never pend forever).</summary>
    public WriteJob Submit(nuint address, byte[] data)
    {
        var job = new WriteJob(address, (byte[])data.Clone());
        lock (_gate)
        {
            if (_disposed)
            {
                job.Status = WriteStatus.Rejected;
                job.Complete();
                return job;
            }
            _queue.Enqueue(job);
            Monitor.Pulse(_gate);
        }
        return job;
    }

    /// <summary>
    /// Queue a write and wait (bounded) for it to finish. A timeout or
    /// cancellation abandons the job before rethrowing, so the worker skips it
    /// instead of writing after the caller has already reported failure.
    /// </summary>
    public async Task<WriteJob> SubmitAndWaitAsync(nuint address, byte[] data,
        TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var job = Submit(address, data);
        try
        {
            await job.Completion.WaitAsync(timeout ?? TimeSpan.FromSeconds(10), ct)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            job.Abandon();
            throw;
        }
        catch (OperationCanceledException)
        {
            job.Abandon();
            throw;
        }
        return job;
    }

    /// <summary>Drop queued-but-unstarted jobs (marked Rejected); keeps re-assert entries
    /// by default — clearing those would silently disable re-apply.</summary>
    public void Clear(bool keepReassert = true)
    {
        lock (_gate)
        {
            while (_queue.Count > 0)
            {
                var j = _queue.Dequeue();
                j.Status = WriteStatus.Rejected;
                j.Complete();
            }
            if (!keepReassert)
                _reassert.Clear();
        }
    }

    /// <summary>
    /// Stop re-asserting one address and forget it. Undo calls this before
    /// restoring original bytes: without it the sweeper re-applies the
    /// injected value within one interval and silently un-undoes the restore.
    /// </summary>
    public void ForgetReassert(nuint address)
    {
        lock (_gate)
            _reassert.RemoveAll(e => e.Address == address);
    }

    /// <summary>Re-evaluate re-assert expiry when the forever-mode setting flips.</summary>
    public void ApplyForeverMode()
    {
        lock (_gate)
        {
            foreach (var e in _reassert)
                e.ExpiresAt = ReassertForever ? null : e.CreatedAt.AddSeconds(30);
        }
    }

    // ------------------------------------------------------------ worker

    private void ProcessJob(WriteJob job)
    {
        if (!_mem.IsAlive())
        {
            job.Status = WriteStatus.Rejected;
            return;
        }

        int n = job.Data.Length;
        byte[]? previous = _mem.Read(job.Address, n);
        int attempts = Math.Max(1, MaxAttempts);

        bool wroteOk = false;
        double backoffMs = 20;
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            // The caller may have timed out while this job sat in the queue,
            // or while we were between attempts. Either way: no write.
            if (job.IsAbandoned)
                return;

            // Attempt 0 reuses the read we already did. Re-reading the same
            // range immediately can never produce anything new, and on a
            // 500-flag batch it doubled the ReadProcessMemory bill.
            byte[]? cur = attempt == 0 ? previous : _mem.Read(job.Address, n);
            if (cur is not null && cur.AsSpan().SequenceEqual(job.Data))
            {
                job.Status = WriteStatus.Ok;
                break;
            }

            bool ok = _mem.Write(job.Address, job.Data);
            if (!ok && UseVpex)
                ok = _mem.WriteWithProtection(job.Address, job.Data);

            if (ok)
            {
                wroteOk = true;
                Thread.Sleep(VerifyWrites ? 250 : 10);   // settle
                byte[]? back = _mem.Read(job.Address, n);
                if (back is null)
                {
                    // The write itself succeeded; only the verification read
                    // failed. Reporting that as "Roblox changed it back" is a
                    // lie about a process we simply could not read.
                    job.Status = WriteStatus.Ok;
                    break;
                }
                if (back.AsSpan().SequenceEqual(job.Data))
                {
                    job.Status = WriteStatus.Ok;
                    break;
                }
            }

            if (attempt == attempts - 1)
            {
                // Final attempt: restore and stop. Sleeping after the restore
                // only delays the caller for nobody's benefit.
                if (previous is not null && !job.IsAbandoned)
                    _mem.Write(job.Address, previous);   // restore on total fail
            }
            else
            {
                // Jittered backoff. A perfectly regular retry cadence is a
                // fingerprint a behavioural monitor can time; ±15% costs
                // nothing and breaks the rhythm.
                Thread.Sleep((int)(backoffMs * (0.85 + Random.Shared.NextDouble() * 0.30)));
                backoffMs *= 2;
            }
        }

        // An abandon can land during the last sleep; do not overwrite the
        // status the caller already saw, and do not register a re-assert for a
        // write the caller gave up on.
        if (job.IsAbandoned)
            return;

        if (job.Status != WriteStatus.Ok)
            job.Status = wroteOk ? WriteStatus.Reverted : WriteStatus.Rejected;
        else if (ReassertEnabled && previous is not null && !previous.AsSpan().SequenceEqual(job.Data))
            RegisterReassert(job.Address, job.Data);
    }

    private void RegisterReassert(nuint address, byte[] data)
    {
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var e in _reassert)
            {
                if (e.Address == address)
                {
                    // A fresh write starts a fresh window; that is different
                    // from toggling forever-mode off, which ApplyForeverMode
                    // deliberately does NOT renew.
                    e.Data = data;
                    e.CreatedAt = now;
                    e.ExpiresAt = ReassertForever ? null : now.AddSeconds(30);
                    return;
                }
            }
            _reassert.Add(new ReassertEntry
            {
                Address = address,
                Data = data,
                CreatedAt = now,
                ExpiresAt = ReassertForever ? null : now.AddSeconds(30),
            });
        }
    }

    // ------------------------------------------------------------ sweeper

    private void SweepOnce()
    {
        List<ReassertEntry> entries;
        lock (_gate)
        {
            if (!ReassertEnabled)
                return;
            entries = [.. _reassert];
        }

        if (entries.Count == 0)
            return;

        // One failed liveness probe (handle contention, a suspended client
        // during a loading screen) is not a dead process. Requiring three in
        // a row keeps a transient failure from throwing away every entry.
        if (!_mem.IsAlive())
        {
            if (++_deadProbes >= 3)
            {
                lock (_gate)
                    _reassert.Clear();
                _log?.Warn("re-assert: Roblox is gone — cleared targets");
            }
            return;
        }
        _deadProbes = 0;

        var now = DateTimeOffset.UtcNow;
        foreach (var e in entries)
        {
            byte[] data;
            lock (_gate)
            {
                if (_reassert.IndexOf(e) < 0)
                    continue;                       // already removed
                if (e.ExpiresAt is not null && (now > e.ExpiresAt || e.Count >= 5))
                {
                    _reassert.Remove(e);
                    continue;
                }
                // Snapshot under the lock: RegisterReassert can swap the
                // array while this loop is outside it.
                data = e.Data;
            }

            byte[]? cur = _mem.Read(e.Address, data.Length);
            if (cur is null || cur.AsSpan().SequenceEqual(data))
                continue;

            bool ok = _mem.Write(e.Address, data);
            if (!ok && UseVpex)
                ok = _mem.WriteWithProtection(e.Address, data);
            if (ok)
            {
                lock (_gate)
                    e.Count++;                      // read-modify-write, so locked
                _log?.Info($"re-assert @ {e.Address:X}");
            }
        }
    }

    // ------------------------------------------------------------ loops (started lazily)

    private Thread? _worker;
    private Thread? _sweeper;

    /// <summary>Start the worker + sweeper threads. Idempotent.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _worker is not null)
                return;
            _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "Zox.WriteEngine" };
            _sweeper = new Thread(SweeperLoop) { IsBackground = true, Name = "Zox.WriteEngine.Sweeper" };
            _worker.Start();
            _sweeper.Start();
        }
    }

    private void WorkerLoop()
    {
        CancellationToken ct = _cts.Token;
        while (!ct.IsCancellationRequested)
        {
            WriteJob? job;
            lock (_gate)
            {
                while (_queue.Count == 0 && !ct.IsCancellationRequested)
                    Monitor.Wait(_gate, 200);
                if (ct.IsCancellationRequested)
                    return;
                job = _queue.Dequeue();
            }
            if (job.IsAbandoned)
            {
                // Already completed by Abandon(); never touch memory for it.
                job.Complete();
                continue;
            }

            try
            {
                ProcessJob(job);
            }
            catch (Exception ex)
            {
                job.Status = WriteStatus.Rejected;
                _log?.Error($"write engine: {ex.Message}");
            }
            if (job.Status != WriteStatus.Ok && !job.IsAbandoned)
            {
                int err = _mem.LastWin32Error;
                _log?.Warn($"write failed @ {job.Address:X}"
                           + (err != 0 ? $" (Win32 error {err})" : ""));
            }
            job.Complete();
            Thread.Sleep(Math.Max(0, DelayMs));
        }
    }

    private void SweeperLoop()
    {
        CancellationToken ct = _cts.Token;
        while (!ct.IsCancellationRequested)
        {
            // re-read the interval every pass so settings changes apply live
            int interval = Math.Max(200, ReassertIntervalMs);
            if (ct.WaitHandle.WaitOne(interval))
                return;
            try
            {
                SweepOnce();
            }
            catch (Exception ex)
            {
                _log?.Warn($"sweeper: {ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _cts.Cancel();

        // Cancellation alone leaves the worker inside Monitor.Wait for up to
        // 200 ms and the sweeper inside its interval wait. Pulse the queue and
        // join both before releasing the token source, so no write can still
        // be in flight against a process that is shutting down.
        lock (_gate)
            Monitor.PulseAll(_gate);
        Clear(keepReassert: false);
        _worker?.Join(2000);
        _sweeper?.Join(2000);
        _cts.Dispose();
    }
}
