using Zox.Core.Logging;
using Zox.Core.Memory;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// Scriptable fake: the test controls what reads return, records writes,
/// and can auto-revert writes to simulate Roblox fighting back.
/// </summary>
internal sealed class ScriptedMemory : ProcessMemory
{
    public readonly Dictionary<nuint, byte[]> Cells = new();
    public readonly List<(nuint Address, byte[] Data)> Writes = [];

    /// <summary>When set, every successful write is undone on the next read.</summary>
    public bool AutoRevert { get; set; }

    /// <summary>When set, reads of any address that has been written return
    /// null (simulates a verification read failing on an unmapped page).</summary>
    public bool NullReadsAfterWrite { get; set; }

    private readonly HashSet<nuint> _written = [];

    /// <summary>Fail the first N plain writes (simulates protection).</summary>
    public int FailNextPlainWrites { get; set; }

    /// <summary>How often the engine called the NtProtect fallback, and whether it lands.</summary>
    public int NtProtectCalls { get; private set; }
    public bool NtProtectSucceeds { get; set; }

    /// <summary>How often the engine called the VirtualProtectEx fallback.</summary>
    public int VpexCalls { get; private set; }

    public ScriptedMemory SetCell(nuint address, byte[] data) { Cells[address] = data; return this; }

    public override bool IsAlive() => true;

    public override byte[]? Read(nuint address, int size)
    {
        if (NullReadsAfterWrite && _written.Contains(address))
            return null;
        if (!Cells.TryGetValue(address, out byte[]? cell))
            return null;
        var outBuf = new byte[size];
        Array.Copy(cell, outBuf, Math.Min(size, cell.Length));
        return outBuf;
    }

    public override bool Write(nuint address, ReadOnlySpan<byte> data)
    {
        if (FailNextPlainWrites > 0)
        {
            FailNextPlainWrites--;
            return false;
        }
        Writes.Add((address, data.ToArray()));
        _written.Add(address);
        if (!AutoRevert)
            Cells[address] = data.ToArray();
        return true;
    }

    public override bool WriteWithProtection(nuint address, ReadOnlySpan<byte> data)
    {
        // VPEX path always succeeds in the fake and records distinctly
        VpexCalls++;
        Writes.Add((address, data.ToArray()));
        if (!AutoRevert)
            Cells[address] = data.ToArray();
        return true;
    }

    public override bool WriteWithNtProtect(nuint address, ReadOnlySpan<byte> data)
    {
        NtProtectCalls++;
        if (!NtProtectSucceeds)
            return false;
        Writes.Add((address, data.ToArray()));
        if (!AutoRevert)
            Cells[address] = data.ToArray();
        return true;
    }
}

public class WriteEngineTests : IDisposable
{
    private readonly ScriptedMemory _mem = new();
    private readonly EventSink _log = new();
    private readonly WriteEngine _engine;

    public WriteEngineTests()
    {
        _engine = new WriteEngine(_mem, _log)
        {
            DelayMs = 0,
            ReassertEnabled = false,     // sweeper off unless a test enables it
        };
        _engine.Start();
    }

    public void Dispose() => _engine.Dispose();

    [Fact]
    public async Task Simple_write_succeeds_and_updates_memory()
    {
        _mem.SetCell(0x1000, [0, 0, 0, 0]);
        var job = await _engine.SubmitAndWaitAsync(0x1000, [1]);

        Assert.Equal(WriteStatus.Ok, job.Status);
        Assert.Equal([1], _mem.Cells[0x1000]);
    }

    [Fact]
    public async Task Already_correct_value_reports_ok_without_writing()
    {
        _mem.SetCell(0x1000, [1]);
        var job = await _engine.SubmitAndWaitAsync(0x1000, [1]);

        Assert.Equal(WriteStatus.Ok, job.Status);
        Assert.Empty(_mem.Writes);           // skipped, no write needed
    }

    [Fact]
    public async Task Plain_write_failure_falls_back_to_vpex()
    {
        _mem.SetCell(0x1000, [0, 0, 0, 0]);
        _mem.FailNextPlainWrites = 1;

        var job = await _engine.SubmitAndWaitAsync(0x1000, [9]);

        Assert.Equal(WriteStatus.Ok, job.Status);
        Assert.Equal([9], _mem.Cells[0x1000]);
        Assert.Contains(_mem.Writes, w => w.Data[0] == 9);
        Assert.Equal(1, _mem.NtProtectCalls);     // Auto tries NtProtect before VPEX
        Assert.Equal(1, _mem.VpexCalls);
    }

    [Fact]
    public async Task Auto_uses_ntprotect_plus_ntwrite_before_vpex_when_it_lands()
    {
        _mem.SetCell(0x1000, [0, 0, 0, 0]);
        _mem.FailNextPlainWrites = 1;
        _mem.NtProtectSucceeds = true;
        _engine.Method = InjectionMethod.Auto;
        _engine.UseVpex = true;

        var job = await _engine.SubmitAndWaitAsync(0x1000, [9, 0, 0, 0]);

        Assert.Equal(WriteStatus.Ok, job.Status);
        Assert.Equal([9, 0, 0, 0], _mem.Cells[0x1000]);
        Assert.Equal(1, _mem.NtProtectCalls);
        Assert.Equal(0, _mem.VpexCalls);
    }

    [Fact]
    public async Task Auto_with_vpex_off_does_not_use_protection_fallbacks()
    {
        _mem.SetCell(0x1000, [0, 0, 0, 0]);
        _mem.FailNextPlainWrites = 100;
        _mem.NtProtectSucceeds = true;
        _engine.Method = InjectionMethod.Auto;
        _engine.UseVpex = false;
        _engine.MaxAttempts = 1;

        var job = await _engine.SubmitAndWaitAsync(0x1000, [9, 0, 0, 0]);

        Assert.Equal(WriteStatus.Rejected, job.Status);
        Assert.Equal(0, _mem.NtProtectCalls);
        Assert.Equal(0, _mem.VpexCalls);
    }

    [Fact]
    public async Task Auto_reverting_target_reports_reverted()
    {
        _mem.SetCell(0x1000, [0]);
        _mem.AutoRevert = true;              // Roblox keeps reverting

        var job = await _engine.SubmitAndWaitAsync(0x1000, [1]);

        Assert.Equal(WriteStatus.Reverted, job.Status);
        Assert.False(_mem.Cells.TryGetValue(0x1000, out byte[]? cell)
                     && cell.SequenceEqual(new byte[] { 1 }));
    }

    [Fact]
    public async Task Restore_on_total_failure_attempts_original_bytes()
    {
        byte[] original = [7, 7, 7];
        _mem.SetCell(0x1000, original);
        // exactly the 4 retry attempts fail; the 5th plain write (the restore)
        // succeeds and is recorded. NOTE: like v3.1, the restore covers the
        // job's data length, so the job data must match the cell size.
        _mem.FailNextPlainWrites = 4;
        _engine.UseVpex = false;             // no fallback

        var job = await _engine.SubmitAndWaitAsync(0x1000, [1, 1, 1]);

        Assert.Equal(WriteStatus.Rejected, job.Status);
        // the only successful write recorded is the restore of the original
        var successfulWrites = _mem.Writes.ToList();
        Assert.Single(successfulWrites);
        Assert.True(successfulWrites[0].Data.SequenceEqual(original));
        // and the cell holds the original bytes again
        Assert.True(_mem.Cells[0x1000].SequenceEqual(original));
    }

    [Fact]
    public async Task Failed_verification_read_is_ok_not_reverted()
    {
        _mem.SetCell(0x1000, [0, 0, 0, 0]);
        _mem.NullReadsAfterWrite = true;

        var job = await _engine.SubmitAndWaitAsync(0x1000, [1, 0, 0, 0]);

        Assert.Equal(WriteStatus.Ok, job.Status);
        // The successful write was not rolled back and the read failure was
        // not reported as "Roblox changed it back".
        Assert.Equal([1, 0, 0, 0], _mem.Cells[0x1000]);
        Assert.Single(_mem.Writes);
    }

    [Fact]
    public async Task Restore_job_clears_reassert_and_is_not_reapplied()
    {
        var sweeper = new WriteEngine(_mem, _log)
        {
            DelayMs = 0,
            ReassertEnabled = true,
            ReassertForever = true,
            ReassertIntervalMs = 200,
        };
        _mem.SetCell(0x3000, [0, 0, 0, 0]);
        sweeper.Start();
        try
        {
            var job = await sweeper.SubmitAndWaitAsync(0x3000, [1, 0, 0, 0]);
            Assert.Equal(WriteStatus.Ok, job.Status);

            var status = await sweeper.RestoreAndWaitAsync(0x3000, [0, 0, 0, 0]);
            Assert.Equal(WriteStatus.Ok, status);
            Assert.Equal([0, 0, 0, 0], _mem.Cells[0x3000]);

            // Give the sweeper several intervals. Before the restore job went
            // through the queue and cleared its own entry, the next tick put
            // the injected value straight back.
            await Task.Delay(700);
            Assert.Equal([0, 0, 0, 0], _mem.Cells[0x3000]);
        }
        finally
        {
            sweeper.Dispose();
        }
    }

    [Fact]
    public async Task Restore_job_reports_reverted_when_read_back_differs()
    {
        _mem.SetCell(0x4000, [0, 0, 0, 0]);
        _mem.AutoRevert = true;              // the restore write itself won't stick

        var status = await _engine.RestoreAndWaitAsync(0x4000, [7, 7, 7, 7]);

        Assert.Equal(WriteStatus.Reverted, status);
    }

    [Fact]
    public void Method_setting_is_mirrored_onto_the_process_handle()
    {
        _engine.Method = InjectionMethod.WriteProcessMemory;
        Assert.Equal(InjectionMethod.WriteProcessMemory, _mem.Method);
        Assert.False(_mem.UsesProtectionFirst);

        _engine.Method = InjectionMethod.VirtualProtectEx;
        Assert.Equal(InjectionMethod.VirtualProtectEx, _mem.Method);
        Assert.True(_mem.UsesProtectionFirst);
    }

    [Fact]
    public async Task Protection_first_method_skips_redundant_vpex_fallback()
    {
        _mem.SetCell(0x1000, [0, 0, 0, 0]);
        _mem.FailNextPlainWrites = 10;

        _engine.Method = InjectionMethod.VirtualProtectEx;
        _engine.UseVpex = true;
        var job = await _engine.SubmitAndWaitAsync(0x1000, [1, 0, 0, 0]);

        Assert.Equal(WriteStatus.Rejected, job.Status);
        // ScriptedMemory.WriteWithProtection records a write; skipping the
        // fallback for a protection-first method leaves the list empty.
        Assert.Empty(_mem.Writes);
    }

    [Fact]
    public void Clear_rejects_queued_jobs_and_reports_them()
    {
        _mem.SetCell(0x1000, [0]);
        var job = _engine.Submit(0x1000, [1]);
        _engine.Clear(keepReassert: false);

        Assert.Equal(WriteStatus.Rejected, job.Status);
        Assert.True(job.Completion.IsCompleted);
    }

    [Fact]
    public async Task Reassert_rewrites_reverted_cells_within_window()
    {
        var sweeper = new WriteEngine(_mem, _log)
        {
            DelayMs = 0,
            ReassertEnabled = true,
            ReassertForever = true,          // no expiry -> deterministic
            ReassertIntervalMs = 200,        // minimum
        };
        _mem.SetCell(0x2000, [0]);
        sweeper.Start();
        var job = await sweeper.SubmitAndWaitAsync(0x2000, [1]);
        Assert.Equal(WriteStatus.Ok, job.Status);

        // simulate Roblox reverting the cell after our write
        _mem.Cells[0x2000] = [0];

        // sweeper runs every 200ms; give it up to ~2.5s
        for (int i = 0; i < 25 && !Enumerable.SequenceEqual(_mem.Cells[0x2000], new byte[] { 1 }); i++)
            await Task.Delay(100);

        Assert.Equal([1], _mem.Cells[0x2000]);
        sweeper.Dispose();
    }

    [Fact]
    public async Task Engine_survives_dispose_and_rejects_afterwards()
    {
        _mem.SetCell(0x1000, [0]);
        var job = await _engine.SubmitAndWaitAsync(0x1000, [1]);
        Assert.Equal(WriteStatus.Ok, job.Status);

        _engine.Dispose();
        // after dispose the queue is drained; further jobs complete as rejected
        var late = _engine.Submit(0x1000, [2]);
        await Task.Delay(150);
        Assert.Equal(WriteStatus.Rejected, late.Status);
    }
}
