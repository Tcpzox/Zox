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
    /// Re-injecting an edited flag must not replace the original baseline.
    /// Undo has to put back the game's own value, not the value our previous
    /// run wrote — the old code cleared _undo at the top of every InjectAsync,
    /// so the second run captured the injected bytes as the "original".
    /// </summary>
    [Fact]
    public async Task Reinjecting_an_edited_flag_keeps_the_original_undo_baseline()
    {
        using var offsets = new Core.Offsets.OffsetManager(
            cachePath: Path.Combine(Path.GetTempPath(),
                "zox-undo-merge-" + Guid.NewGuid() + ".json"));
        Assert.True(offsets.ImportText("""
            uintptr_t FFlagOne = 0x1;
            uintptr_t FFlagTwo = 0x2;
            """, out _));

        var mem = new FakeMemory(@base: (nuint)0x140000000, size: 0x10000)
            .With(0x1, new byte[8])
            .With(0x2, new byte[8]);
        using var svc = new InjectionService(offsets, mem, null, () => 4242);
        var flags = FlagsImporter.Parse("""{"FFlagOne":"true","FFlagTwo":"true"}""");

        await svc.InjectAsync(flags);
        Assert.Equal(FlagStatus.Ok, flags[0].Status);
        Assert.Equal(FlagStatus.Ok, flags[1].Status);

        // Edit FFlagOne and inject just it again.
        flags[0].Value = "false";
        flags[0].Status = FlagStatus.Pending;
        var second = await svc.InjectAsync(flags);
        Assert.Equal(1, second.Completed);
        Assert.Equal(FlagStatus.Ok, flags[0].Status);
        Assert.Equal("false", svc.ReadCurrent(flags[0]));

        // Both baselines survive and both restore to the original 0 bytes.
        int restored = await svc.UndoAsync();
        Assert.Equal(2, restored);
        Assert.Equal("false", svc.ReadCurrent(flags[0]));
        Assert.Equal("false", svc.ReadCurrent(flags[1]));
        Assert.False(svc.HasUndoFor(flags[0]));
        Assert.False(svc.HasUndoFor(flags[1]));
    }

    /// <summary>
    /// VerifyAll on a string flag must reject a live string whose bytes start
    /// with our data+NUL but continue afterwards. Reading only our buffer
    /// length made that look like an exact match.
    /// </summary>
    [Fact]
    public async Task VerifyAll_rejects_a_longer_string_containing_our_terminated_prefix()
    {
        using var offsets = new Core.Offsets.OffsetManager(
            cachePath: Path.Combine(Path.GetTempPath(),
                "zox-str-verify-" + Guid.NewGuid() + ".json"));
        Assert.True(offsets.ImportText("uintptr_t FFlagStr = 0x1;", out _));

        var mem = new FakeMemory(@base: (nuint)0x140000000, size: 0x10000)
            .With(0x1, new byte[8]);
        using var svc = new InjectionService(offsets, mem, null, () => 4242);
        var flags = FlagsImporter.Parse(
            """[{"name":"FFlagStr","value":"true","type":"string"}]""");

        await svc.InjectAsync(flags);
        Assert.Equal(FlagStatus.Ok, flags[0].Status);

        // A longer live string that happens to start with "true\0".
        mem.WriteRaw(0x1, [(byte)'t', (byte)'r', (byte)'u', (byte)'e', 0, (byte)'Z']);

        int changed = svc.VerifyAll(flags);

        Assert.Equal(1, changed);
        Assert.Equal(FlagStatus.Reverted, flags[0].Status);
    }

    [Fact]
    public void InspectDiff_classifies_every_outcome_and_writes_nothing()
    {
        using var offsets = new Core.Offsets.OffsetManager(
            cachePath: Path.Combine(Path.GetTempPath(),
                "zox-diff-" + Guid.NewGuid() + ".json"));
        Assert.True(offsets.ImportText("""
            uintptr_t FFlagChanged = 0x1;
            uintptr_t FFlagSame = 0x2;
            uintptr_t FFlagUnsafe = 0x3;
            uintptr_t FFlagCollide = 0x1;
            uintptr_t FIntTaskSchedulerMaxNumOfJobs = 0x4;
            """, out _));

        var mem = new FakeMemory(@base: (nuint)0x140000000, size: 0x10000)
            .With(0x1, new byte[8])
            .With(0x2, new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 })
            .With(0x3, new byte[] { 0x7F, 0, 0, 0, 0, 0, 0, 0 })
            .With(0x4, new byte[8]);

        using var svc = new InjectionService(offsets, mem, null, () => 4242)
        {
            IsBlacklisted = name => name == "FFlagBlack",
        };

        var flags = FlagsImporter.Parse("""
            [{"name":"FFlagChanged","value":"true","type":"bool"},
             {"name":"FFlagSame","value":"true","type":"bool"},
             {"name":"FFlagUnsafe","value":"true","type":"bool"},
             {"name":"FFlagCollide","value":"false","type":"bool"},
             {"name":"FFlagMissing","value":"true","type":"bool"},
             {"name":"FFlagBlack","value":"true","type":"bool"},
             {"name":"FIntTaskSchedulerMaxNumOfJobs","value":"86","type":"int"}]
            """);

        var report = svc.InspectDiff(flags);

        Assert.True(report.Attached);
        Assert.Equal(7, report.Total);
        Assert.Equal(2, report.Ready);          // Changed + Same
        Assert.Equal(5, report.Blocked);

        Assert.Equal(InjectionDiffKind.Changed, report.Rows[0].Kind);
        Assert.Equal("false", report.Rows[0].Current);
        Assert.Equal("true", report.Rows[0].Proposed);

        Assert.Equal(InjectionDiffKind.Same, report.Rows[1].Kind);
        Assert.Equal("true", report.Rows[1].Current);

        Assert.Equal(InjectionDiffKind.Unsafe, report.Rows[2].Kind);
        Assert.Equal(InjectionDiffKind.Collision, report.Rows[3].Kind);
        Assert.Equal(InjectionDiffKind.NoOffset, report.Rows[4].Kind);
        Assert.Equal(InjectionDiffKind.Blacklisted, report.Rows[5].Kind);
        Assert.Equal(InjectionDiffKind.KnownBad, report.Rows[6].Kind);

        Assert.Empty(mem.Wrote);                // preview/dry run is read-only
        Assert.All(flags, f => Assert.Equal(FlagStatus.Pending, f.Status));
    }

    [Fact]
    public void Diagnose_reports_address_bytes_guard_and_method_without_writing()
    {
        using var offsets = new Core.Offsets.OffsetManager(
            cachePath: Path.Combine(Path.GetTempPath(),
                "zox-diag-" + Guid.NewGuid() + ".json"));
        Assert.True(offsets.ImportText("uintptr_t FFlagDiag = 0x1;", out _));

        var mem = new FakeMemory(@base: (nuint)0x140000000, size: 0x10000)
            .With(0x1, new byte[8]);
        using var svc = new InjectionService(offsets, mem, null, () => 4242);
        svc.ApplySettings(new Core.Storage.ZoxSettings { InjectionMethod = "indirect" });

        var flags = FlagsImporter.Parse("""{"FFlagDiag":"true"}""");
        var d = svc.Diagnose(flags[0], clientVersion: "build-123");

        Assert.True(d.Attached);
        Assert.Equal(0x1UL, d.Offset);
        Assert.Equal((nuint)(0x140000000UL + 1), d.Address);
        Assert.Equal("false", d.CurrentValue);
        Assert.Equal("true", d.ProposedValue);
        Assert.Null(d.GuardIssue);
        Assert.True(d.WouldWrite);
        Assert.False(d.UndoBaselineHeld);
        Assert.Equal(Core.Memory.InjectionMethod.IndirectSyscall, d.Method);
        Assert.Contains("Injection doctor", d.Text);
        Assert.Contains("FFlagDiag", d.Text);
        Assert.Contains("indirect", d.Text.ToLowerInvariant());
        Assert.Empty(mem.Wrote);
    }

    [Fact]
    public async Task RestoreEverythingAsync_restores_all_baselines_and_clears_undo()
    {
        using var offsets = new Core.Offsets.OffsetManager(
            cachePath: Path.Combine(Path.GetTempPath(),
                "zox-restore-all-" + Guid.NewGuid() + ".json"));
        Assert.True(offsets.ImportText("""
            uintptr_t FFlagOne = 0x1;
            uintptr_t FFlagTwo = 0x2;
            """, out _));

        var mem = new FakeMemory(@base: (nuint)0x140000000, size: 0x10000)
            .With(0x1, new byte[8])
            .With(0x2, new byte[8]);
        using var svc = new InjectionService(offsets, mem, null, () => 4242);
        var flags = FlagsImporter.Parse("""{"FFlagOne":"true","FFlagTwo":"true"}""");

        await svc.InjectAsync(flags);
        Assert.True(svc.HasUndo);

        int restored = await svc.RestoreEverythingAsync();

        Assert.Equal(2, restored);
        Assert.Equal("false", svc.ReadCurrent(flags[0]));
        Assert.Equal("false", svc.ReadCurrent(flags[1]));
        Assert.False(svc.HasUndo);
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