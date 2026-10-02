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
}