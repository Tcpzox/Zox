using Zox.Core.Flags;
using Zox.Core.Injection;
using Xunit;
using Xunit.Abstractions;

namespace Zox.Core.Tests;

/// <summary>
/// LIVE test for <see cref="InjectionService"/> — the Phase 7 orchestrator,
/// exercised end to end against a real Roblox: resolve → guard → write →
/// status, plus Undo and Verify All.
///
/// Skipped unless ZOX_LIVE_ROBLOX=1. Requires a RUNNING Roblox (the launcher
/// can start one: dist/Zox.exe, or RobloxPlayerBeta.exe --app).
///
/// It leaves the injected value in place, then restores the original via Undo
/// so repeated runs stay honest.
/// </summary>
public sealed class LiveInjectionServiceTests
{
    private readonly ITestOutputHelper _out;
    public LiveInjectionServiceTests(ITestOutputHelper o) => _out = o;

    private const string Flag = "DFIntConnectionMTUSize";

    [LiveFact]
    public async Task Inject_then_verify_then_undo()
    {
        using var offsets = new Core.Offsets.OffsetManager(
            http: new HttpClient(), log: null);
        Assert.True((await offsets.FetchAsync()).Ok);

        using var svc = new InjectionService(offsets, log: null);
        svc.ApplySettings(new Core.Storage.ZoxSettings());

        Assert.True(svc.Attach(), "could not attach to Roblox");
        _out.WriteLine($"pid={svc.Pid} base=0x{svc.ModuleBase:X}");

        var flags = FlagsImporter.Parse($$"""{"{{Flag}}":"1412"}""");
        var entry = flags[0];

        // original value, so Undo can be checked against something real
        nuint address = svc.ModuleBase + (nuint)offsets.ResolveFuzzy(Flag)!.Value;
        byte[]? original = ReadBytes(address, 4);
        int originalValue = BitConverter.ToInt32(original!, 0);
        _out.WriteLine($"original {Flag} = {originalValue}");

        var progress = new List<string>();
        var last = await svc.InjectAsync(flags,
            new Progress<Core.Injection.InjectionProgress>(
                p => progress.Add($"{p.Name} {p.Status} {p.Completed}/{p.Total}")));

        _out.WriteLine($"inject -> {last.Status} ({last.Detail})");
        foreach (var line in progress) _out.WriteLine("  " + line);

        Assert.Equal(FlagStatus.Ok, entry.Status);
        Assert.Equal(1412, BitConverter.ToInt32(ReadBytes(address, 4)!));

        // Verify All should agree the value is still there
        int changed = svc.VerifyAll(flags);
        _out.WriteLine($"verifyAll changed={changed} status={entry.Status}");
        Assert.Equal(0, changed);
        Assert.Equal(FlagStatus.Ok, entry.Status);

        // and Undo must put the original back
        int restored = await svc.UndoAsync();
        _out.WriteLine($"undo restored={restored} value now = " +
                       $"{BitConverter.ToInt32(ReadBytes(address, 4)!)}");
        Assert.Equal(1, restored);
        Assert.Equal(originalValue, BitConverter.ToInt32(ReadBytes(address, 4)!));
    }

    [LiveFact]
    public async Task Unknown_flag_reports_no_offset_rather_than_writing()
    {
        using var offsets = new Core.Offsets.OffsetManager(
            http: new HttpClient(), log: null);
        Assert.True((await offsets.FetchAsync()).Ok);

        using var svc = new InjectionService(offsets, log: null);
        if (!svc.Attach())
            return;                         // Roblox not running; nothing to do

        var flags = FlagsImporter.Parse("""
            {"FFlagThisFlagDoesNotExistAnywhere12345":"true"}
            """);

        await svc.InjectAsync(flags);

        _out.WriteLine($"status = {flags[0].Status} ({flags[0].Detail})");
        Assert.Equal(FlagStatus.NoOffset, flags[0].Status);
        Assert.False(svc.HasUndo);           // nothing written, nothing to undo
    }

    private static byte[]? ReadBytes(nuint address, int size)
    {
        using var mem = new Core.Memory.ProcessMemory();
        return mem.IsAttached ? mem.Read(address, size) : null;
    }
}

/// <summary>
/// Non-live check of the same orchestration against the scripted fake, so the
/// status ladder is covered even with no Roblox around.
/// </summary>
public class InjectionStatusLadderTests
{
    [Fact]
    public async Task With_no_roblox_running_the_run_is_rejected_and_flags_stay_pending()
    {
        // Deliberate design point: a closed Roblox must NOT mark flags
        // NoOffset. Their offsets may be perfectly fine; we simply could not
        // check. Marking them would send users chasing a non-existent problem.
        if (Core.Memory.ProcessLocator.FindPid() != 0)
            return;                                  // Roblox is up; not this test

        using var offsets = new Core.Offsets.OffsetManager(
            cachePath: Path.Combine(Path.GetTempPath(),
                "zox-empty-" + Guid.NewGuid() + ".json"));

        using var svc = new InjectionService(offsets);
        var flags = FlagsImporter.Parse("""{"FFlagAnything":"true"}""");

        var last = await svc.InjectAsync(flags);

        Assert.Equal(FlagStatus.Rejected, last.Status);
        Assert.Contains("not running", last.Detail ?? "");
        Assert.Equal(FlagStatus.Pending, flags[0].Status);
        Assert.False(svc.HasUndo);
    }

    /// <summary>
    /// A table dumped for a different build can hold addresses past the end of
    /// THIS client's module. The guard refuses them before any write — without
    /// it a stale dump reads as forty "unsafe address" reports that say nothing.
    /// </summary>
    [Fact]
    public async Task An_offset_past_the_module_is_reported_stale_not_written()
    {
        using var offsets = new Core.Offsets.OffsetManager(
            cachePath: Path.Combine(Path.GetTempPath(),
                "zox-stale-" + Guid.NewGuid() + ".json"));
        Assert.True(offsets.ImportText(
            "uintptr_t FFlagStale = 0xDEADBEEF;", out _));

        var mem = new FakeMemory(@base: (nuint)0x140000000, size: 0x1000);
        using var svc = new InjectionService(offsets, mem, null, () => 4242);
        var flags = FlagsImporter.Parse("""{"FFlagStale":"true"}""");

        var last = await svc.InjectAsync(flags);

        Assert.Equal(FlagStatus.NoOffset, flags[0].Status);
        Assert.Contains("stale", flags[0].Detail ?? "");
        Assert.False(mem.Wrote.Count > 0, "a stale offset must never be written");
        Assert.False(svc.HasUndo);
    }

    /// <summary>
    /// Fuzzy resolution is a user setting, not a given: with it off, a name
    /// that only the rescue ladder would find reports NO OFFSET instead of
    /// guessing a match. "fflagknown" is not an exact key — only the
    /// case-insensitive step of the ladder finds FFlagKnown.
    /// </summary>
    [Fact]
    public async Task Fuzzy_off_makes_a_ladder_only_name_report_no_offset()
    {
        using var offsets = new Core.Offsets.OffsetManager(
            cachePath: Path.Combine(Path.GetTempPath(),
                "zox-fuzzy-" + Guid.NewGuid() + ".json"));
        Assert.True(offsets.ImportText(
            "uintptr_t FFlagKnown = 0x1;", out _));

        // With fuzzy OFF: case-insensitive name should NOT resolve
        var mem1 = new FakeMemory(@base: (nuint)0x140000000, size: 0x10000);
        using var svc1 = new InjectionService(offsets, mem1, null, () => 4242);
        svc1.ApplySettings(new Core.Storage.ZoxSettings { FuzzyOffsets = false });
        var flags1 = FlagsImporter.Parse("""{"fflagknown":"true"}""");

        var last = await svc1.InjectAsync(flags1);

        Assert.Equal(FlagStatus.NoOffset, flags1[0].Status);
        Assert.Empty(mem1.Wrote);

        // With fuzzy ON: the same name should resolve and write. The offset is
        // 0x1, so the guard reads 8 bytes at base + 0x1 — seed a plausible
        // bool (0) there so the guard passes and the write lands.
        var mem2 = new FakeMemory(@base: (nuint)0x140000000, size: 0x10000)
            .With(0x1, new byte[] { 0, 0, 0, 0, 0, 0, 0, 0 });
        using var svc2 = new InjectionService(offsets, mem2, null, () => 4242);
        svc2.ApplySettings(new Core.Storage.ZoxSettings { FuzzyOffsets = true });
        var flags2 = FlagsImporter.Parse("""{"fflagknown":"true"}""");

        last = await svc2.InjectAsync(flags2);

        Assert.Equal(FlagStatus.Ok, flags2[0].Status);
        Assert.Single(mem2.Wrote);
    }

    /// <summary>
    /// A flag already holding the requested value is reported OK without a
    /// pointless write — fewer writes is the whole point of the guard ladder.
    /// </summary>
    [Fact]
    public async Task An_already_set_flag_is_reported_ok_without_writing()
    {
        using var offsets = new Core.Offsets.OffsetManager(
            cachePath: Path.Combine(Path.GetTempPath(),
                "zox-set-" + Guid.NewGuid() + ".json"));
        Assert.True(offsets.ImportText(
            "uintptr_t FFlagSet = 0x1;", out _));

        // The guard reads 8 bytes at the address; the live byte is already 1,
        // so the value is exactly what the user asked for.
        var mem = new FakeMemory(@base: (nuint)0x140000000, size: 0x10000)
            .With(0x1, new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 });
        using var svc = new InjectionService(offsets, mem, null, () => 4242);
        var flags = FlagsImporter.Parse("""{"FFlagSet":"true"}""");

        var last = await svc.InjectAsync(flags);

        Assert.Equal(FlagStatus.Ok, flags[0].Status);
        Assert.Equal(0, mem.Wrote.Count);
        Assert.False(svc.HasUndo);
    }

    /// <summary>
    /// Statuses are per client. After Roblox restarts, the old run's OK must
    /// not filter the same flags out of the new run — that made Inject and
    /// auto-inject silently write nothing into a freshly opened game.
    /// A second run against the SAME pid must still skip an already-OK flag.
    /// </summary>
    [Fact]
    public async Task A_new_client_resets_stale_ok_statuses_and_writes_again()
    {
        using var offsets = new Core.Offsets.OffsetManager(
            cachePath: Path.Combine(Path.GetTempPath(),
                "zox-reboot-" + Guid.NewGuid() + ".json"));
        Assert.True(offsets.ImportText(
            "uintptr_t FFlagReboot = 0x1;", out _));

        var mem = new FakeMemory(@base: (nuint)0x140000000, size: 0x10000)
            .With(0x1, new byte[8]);
        using var svc = new InjectionService(offsets, mem, null, () => mem.CurrentPid);
        var flags = FlagsImporter.Parse("""{"FFlagReboot":"true"}""");

        var first = await svc.InjectAsync(flags);
        Assert.Equal(FlagStatus.Ok, flags[0].Status);
        Assert.Equal(1, first.Completed);
        Assert.Single(mem.Wrote);

        // Same client: nothing to do, so no second write.
        var again = await svc.InjectAsync(flags);
        Assert.Equal(0, again.Completed);
        Assert.Single(mem.Wrote);

        // New client, fresh memory (the value is gone), but the entry still
        // says OK from the old process.
        mem.CurrentPid = 2;
        mem.WriteRaw(0x1, new byte[8]);

        var restarted = await svc.InjectAsync(flags);

        Assert.Equal(FlagStatus.Ok, flags[0].Status);
        Assert.Equal(1, restarted.Completed);
        Assert.Equal(2, mem.Wrote.Count);
    }

    [Fact]
    public void Preflight_counts_ready_blacklisted_no_offset_and_collisions_without_writing()
    {
        using var offsets = new Core.Offsets.OffsetManager(
            cachePath: Path.Combine(Path.GetTempPath(),
                "zox-preflight-" + Guid.NewGuid() + ".json"));
        Assert.True(offsets.ImportText("""
            uintptr_t FFlagA = 0x1;
            uintptr_t FFlagB = 0x2;
            uintptr_t FFlagC = 0x3;
            uintptr_t FFlagCollide = 0x1;
            """, out _));

        var mem = new FakeMemory(@base: (nuint)0x140000000, size: 0x10000)
            .With(0x1, new byte[8])
            .With(0x2, new byte[8])
            .With(0x3, new byte[8]);
        using var svc = new InjectionService(offsets, mem, null, () => 4242)
        {
            IsBlacklisted = name => name == "FFlagB",
        };

        var flags = FlagsImporter.Parse("""
            [{"name":"FFlagA","value":"true","type":"bool"},
             {"name":"FFlagB","value":"true","type":"bool"},
             {"name":"FFlagC","value":"true","type":"bool"},
             {"name":"FFlagCollide","value":"false","type":"bool"},
             {"name":"FFlagMissing","value":"true","type":"bool"}]
            """);

        var report = svc.Inspect(flags);

        Assert.True(report.Attached);
        Assert.Equal(5, report.Total);
        Assert.Equal(2, report.Ready);
        Assert.Equal(1, report.Blacklisted);
        Assert.Equal(1, report.NoOffset);
        Assert.Equal(1, report.Collision);
        Assert.Empty(mem.Wrote);          // preflight is read-only
    }

    [Fact]
    public async Task ReadCurrent_reports_the_value_actually_in_memory()
    {
        using var offsets = new Core.Offsets.OffsetManager(
            cachePath: Path.Combine(Path.GetTempPath(),
                "zox-read-" + Guid.NewGuid() + ".json"));
        Assert.True(offsets.ImportText("uintptr_t FFlagRead = 0x1;", out _));

        var mem = new FakeMemory(@base: (nuint)0x140000000, size: 0x10000)
            .With(0x1, new byte[8]);
        using var svc = new InjectionService(offsets, mem, null, () => 4242);
        var flags = FlagsImporter.Parse("""{"FFlagRead":"true"}""");

        await svc.InjectAsync(flags);

        Assert.Equal("true", svc.ReadCurrent(flags[0]));
    }

    [Fact]
    public async Task UndoOne_restores_only_the_selected_flag_and_keeps_the_other_baseline()
    {
        using var offsets = new Core.Offsets.OffsetManager(
            cachePath: Path.Combine(Path.GetTempPath(),
                "zox-one-undo-" + Guid.NewGuid() + ".json"));
        Assert.True(offsets.ImportText("""
            uintptr_t FFlagOne = 0x1;
            uintptr_t FFlagTwo = 0x2;
            """, out _));

        var mem = new FakeMemory(@base: (nuint)0x140000000, size: 0x10000)
            .With(0x1, new byte[8])
            .With(0x2, new byte[8]);
        using var svc = new InjectionService(offsets, mem, null, () => 4242);
        var flags = FlagsImporter.Parse("""
            {"FFlagOne":"true","FFlagTwo":"true"}
            """);

        await svc.InjectAsync(flags);
        Assert.True(svc.HasUndoFor(flags[0]));
        Assert.True(svc.HasUndoFor(flags[1]));

        Assert.True(await svc.UndoOneAsync(flags[0]));

        Assert.Equal("false", svc.ReadCurrent(flags[0]));
        Assert.Equal("true", svc.ReadCurrent(flags[1]));
        Assert.False(svc.HasUndoFor(flags[0]));
        Assert.True(svc.HasUndoFor(flags[1]));
    }

    /// <summary>
    /// A fake ProcessMemory so the service's attach/guard/write ladder runs
    /// without a real Roblox under test.
    /// </summary>
    private sealed class FakeMemory : Core.Memory.ProcessMemory
    {
        private readonly nuint _base;
        private readonly uint _size;
        private readonly Dictionary<nuint, byte[]> _mem = new();
        private bool _attached;

        public List<(nuint addr, byte[] data)> Wrote { get; } = new();

        /// <summary>Mutable so a test can simulate Roblox exiting and a new
        /// client taking its place without a real process table.</summary>
        public uint CurrentPid { get; set; } = 1;

        public FakeMemory(nuint @base, uint size)
        {
            _base = @base;
            _size = size;
        }

        public FakeMemory With(nuint offset, byte[] bytes)
        {
            _mem[_base + offset] = bytes;
            return this;
        }

        /// <summary>Overwrite bytes as if a new client started with its own memory.</summary>
        public void WriteRaw(nuint offset, byte[] bytes) =>
            _mem[_base + offset] = bytes;

        public override bool Attach(uint pid, int retries = 3)
        {
            _attached = true;
            return true;
        }

        public override nuint BaseAddress => _base;

        public override uint ModuleSize => _size;

        public override bool IsAttached => _attached;

        public override bool IsAlive() => true;

        public override uint Pid => CurrentPid;

        public override byte[]? Read(nuint address, int size)
        {
            if (!_mem.TryGetValue(address, out byte[]? b))
                return null;
            var slice = new byte[Math.Min(b.Length, size)];
            Array.Copy(b, slice, slice.Length);
            return slice;
        }

        public override bool Write(nuint address, ReadOnlySpan<byte> data)
        {
            Wrote.Add((address, data.ToArray()));
            _mem[address] = data.ToArray();
            return true;
        }
    }
}