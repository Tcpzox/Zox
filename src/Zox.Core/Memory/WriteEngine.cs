using Zox.Core.Logging;

namespace Zox.Core.Memory;

/// <summary>Outcome of a queued write job.</summary>
public enum WriteStatus
{
    Pending,
    Ok,
    Rejected,   // write (and VPEX fallback) refused
    Reverted,   // wrote but the value didn't stick
}

/// <summary>One queued write. Await via WaitCompleted, or poll Status.</summary>
public sealed class WriteJob
{
    private volatile WriteStatus _status = WriteStatus.Pending;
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

    // live-tunable settings (mirror ZoxSettings; UI updates these directly)
    public int DelayMs { get; set; } = 3;
    public bool VerifyWrites { get; set; }
    public bool UseVpex { get; set; } = true;
    public bool ReassertEnabled { get; set; } = true;
    public bool ReassertForever { get; set; }
    public int ReassertIntervalMs { get; set; } = 1200;

    private sealed class ReassertEntry
    {
        public required nuint Address;
        public required byte[] Data;
        public int Count;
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
            if (_cts.IsCancellationRequested)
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

    /// <summary>Queue a write and wait (bounded) for it to finish.</summary>
    public async Task<WriteJob> SubmitAndWaitAsync(nuint address, byte[] data, TimeSpan? timeout = null)
    {
        var job = Submit(address, data);
        await job.Completion.WaitAsync(timeout ?? TimeSpan.FromSeconds(10)).ConfigureAwait(false);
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

    /// <summary>Re-evaluate re-assert expiry when the forever-mode setting flips.</summary>
    public void ApplyForeverMode()
    {
        lock (_gate)
        {
            foreach (var e in _reassert)
                e.ExpiresAt = ReassertForever ? null : DateTimeOffset.UtcNow.AddSeconds(30);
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

        bool wroteOk = false;
        double backoffMs = 20;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            byte[]? cur = _mem.Read(job.Address, n);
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
                if (back is not null && back.AsSpan().SequenceEqual(job.Data))
                {
                    job.Status = WriteStatus.Ok;
                    break;
                }
            }

            if (previous is not null && attempt == 3)
                _mem.Write(job.Address, previous);       // restore on total fail

            Thread.Sleep((int)backoffMs);
            backoffMs *= 2;
        }

        if (job.Status != WriteStatus.Ok)
            job.Status = wroteOk ? WriteStatus.Reverted : WriteStatus.Rejected;
        else if (ReassertEnabled && previous is not null && !previous.AsSpan().SequenceEqual(job.Data))
            RegisterReassert(job.Address, job.Data);
    }

    private void RegisterReassert(nuint address, byte[] data)
    {
        lock (_gate)
        {
            foreach (var e in _reassert)
            {
                if (e.Address == address)
                {
                    e.Data = data;
                    e.ExpiresAt = ReassertForever ? null : DateTimeOffset.UtcNow.AddSeconds(30);
                    return;
                }
            }
            _reassert.Add(new ReassertEntry
            {
                Address = address,
                Data = data,
                ExpiresAt = ReassertForever ? null : DateTimeOffset.UtcNow.AddSeconds(30),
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
        if (!_mem.IsAlive())
        {
            lock (_gate)
                _reassert.Clear();
            return;
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var e in entries)
        {
            lock (_gate)
            {
                if (_reassert.IndexOf(e) < 0)
                    continue;                       // already removed
                if (e.ExpiresAt is not null && (now > e.ExpiresAt || e.Count >= 5))
                {
                    _reassert.Remove(e);
                    continue;
                }
            }

            byte[]? cur = _mem.Read(e.Address, e.Data.Length);
            if (cur is null || cur.AsSpan().SequenceEqual(e.Data))
                continue;

            bool ok = _mem.Write(e.Address, e.Data);
            if (!ok && UseVpex)
                ok = _mem.WriteWithProtection(e.Address, e.Data);
            if (ok)
            {
                e.Count++;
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
        if (_worker is not null)
            return;
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "Zox.WriteEngine" };
        _sweeper = new Thread(SweeperLoop) { IsBackground = true, Name = "Zox.WriteEngine.Sweeper" };
        _worker.Start();
        _sweeper.Start();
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
            try
            {
                ProcessJob(job);
            }
            catch (Exception ex)
            {
                job.Status = WriteStatus.Rejected;
                _log?.Error($"write engine: {ex.Message}");
            }
            if (job.Status != WriteStatus.Ok)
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
        _cts.Cancel();
        Clear(keepReassert: false);
    }
}
