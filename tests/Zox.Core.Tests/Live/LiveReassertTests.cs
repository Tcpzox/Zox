using Zox.Core.Logging;
using Zox.Core.Memory;
using Zox.Core.Offsets;
using Xunit;
using Xunit.Abstractions;

namespace Zox.Core.Tests;

/// <summary>
/// LIVE test for the re-assert sweeper — the one Phase 2 component that was
/// still unproven after the injection run (which used ReassertEnabled = false).
///
/// Roblox won't revert a flag on demand, so the TEST plays Roblox: after the
/// engine writes the value, the test overwrites the address directly (bypassing
/// the engine) to simulate the game changing it back. If the sweeper thread is
/// doing its job on a real process, the value comes back on its own.
///
/// Skipped unless ZOX_LIVE_ROBLOX=1.
/// </summary>
public sealed class LiveReassertTests
{
    private readonly ITestOutputHelper _out;
    public LiveReassertTests(ITestOutputHelper o) => _out = o;

    private const string Flag = "DFIntConnectionMTUSize";
    private const int Wanted = 1412;        // what the user asked to be injected
    private const int Staged = 1400;        // a DIFFERENT value, so the engine
                                            // registers it for re-assert
    private const int SimulatedRevert = 1412;   // "Roblox" changes it back to this

    private static int ReadInt(ProcessMemory mem, nuint addr)
    {
        byte[]? b = mem.Read(addr, 4);
        return b is { Length: >= 4 } ? BitConverter.ToInt32(b, 0) : int.MinValue;
    }

    [LiveFact]
    public async Task Sweeper_restores_a_write_that_something_else_reverts()
    {
        uint pid = ProcessLocator.FindPid();
        Assert.NotEqual(0u, pid);

        var log = new EventSink();
        using var mem = new ProcessMemory(log);
        Assert.True(mem.Attach(pid));

        using var offsets = new OffsetManager(http: new HttpClient(), log: log);
        var (ok, msg) = await offsets.FetchAsync();
        Assert.True(ok, msg);

        ulong? off = offsets.ResolveFuzzy(Flag);
        Assert.NotNull(off);
        nuint addr = mem.BaseAddress + (nuint)off!.Value;

        // what did the earlier injection leave behind, minutes later?
        _out.WriteLine($"current {Flag} = {ReadInt(mem, addr)} " +
                       $"(injected {Wanted} earlier; lower => Roblox reverted it)");

        // ReassertForever so the 30 s expiry can't end the experiment early.
        using var engine = new WriteEngine(mem, log)
        {
            DelayMs = 0,
            ReassertEnabled = true,
            ReassertForever = true,
            ReassertIntervalMs = 200,      // engine minimum
        };
        engine.Start();

        // 1. engine writes a DIFFERENT value than what is there now — this is what
        //    registers the address for re-assert. Writing the value it already
        //    holds is a no-op by design and would register nothing.
        var job = await engine.SubmitAndWaitAsync(addr,
            BitConverter.GetBytes(Staged), TimeSpan.FromSeconds(10));
        Assert.Equal(WriteStatus.Ok, job.Status);
        Assert.Equal(Staged, ReadInt(mem, addr));
        _out.WriteLine($"after engine write      = {ReadInt(mem, addr)} (registered)");

        // 2. let the sweeper arm itself
        await Task.Delay(400);

        // 3. simulate Roblox reverting it — direct write, engine not involved
        Assert.True(mem.Write(addr, BitConverter.GetBytes(SimulatedRevert)));
        _out.WriteLine($"after simulated revert  = {ReadInt(mem, addr)} " +
                       $"(wrote {SimulatedRevert} behind the engine's back)");

        // 4. the sweeper should notice and put Staged back
        int restored = ReadInt(mem, addr);
        for (int i = 0; i < 30 && restored != Staged; i++)
        {
            await Task.Delay(100);
            restored = ReadInt(mem, addr);
        }

        _out.WriteLine($"after sweeper settle    = {restored}");
        Assert.Equal(Staged, restored);

        // 5. leave the flag the way the user asked for it
        await engine.SubmitAndWaitAsync(addr, BitConverter.GetBytes(Wanted),
                                         TimeSpan.FromSeconds(10));
        _out.WriteLine($"restored to wanted      = {ReadInt(mem, addr)}");
        Assert.Equal(Wanted, ReadInt(mem, addr));
    }

    [LiveFact]
    public async Task Verify_write_mode_works_on_a_real_process()
    {
        // exercises the settle-and-recheck branch (VerifyWrites = true), which
        // the scripted-memory tests can only simulate. Deliberately targets a
        // real flag address, NEVER the module base — that is the PE header.
        uint pid = ProcessLocator.FindPid();
        Assert.NotEqual(0u, pid);

        using var mem = new ProcessMemory();
        Assert.True(mem.Attach(pid));

        using var offsets = new OffsetManager();
        Assert.True((await offsets.FetchAsync()).Ok);
        ulong? off = offsets.ResolveFuzzy(Flag);
        Assert.NotNull(off);
        nuint addr = mem.BaseAddress + (nuint)off!.Value;

        int original = ReadInt(mem, addr);

        using var engine = new WriteEngine(mem)
        {
            DelayMs = 0,
            VerifyWrites = true,      // strict path: 250 ms settle + recheck
            ReassertEnabled = false,
        };
        engine.Start();

        // write a value that DIFFERS from current, so VerifyWrites actually has
        // to settle-and-recheck a real change rather than short-circuit
        int target = original == Staged ? 1390 : Staged;
        var job = await engine.SubmitAndWaitAsync(addr,
            BitConverter.GetBytes(target), TimeSpan.FromSeconds(10));

        _out.WriteLine($"verify-mode: {original} -> {ReadInt(mem, addr)} ({job.Status})");
        Assert.Equal(WriteStatus.Ok, job.Status);
        Assert.Equal(target, ReadInt(mem, addr));

        // leave the flag the way the user asked for it (1412)
        await engine.SubmitAndWaitAsync(addr, BitConverter.GetBytes(Wanted),
                                         TimeSpan.FromSeconds(10));
        _out.WriteLine($"final value = {ReadInt(mem, addr)}");
        Assert.Equal(Wanted, ReadInt(mem, addr));
    }
}