using Zox.Core.Flags;
using Zox.Core.Logging;
using Zox.Core.Memory;
using Zox.Core.Offsets;
using Xunit;
using Xunit.Abstractions;

namespace Zox.Core.Tests;

/// <summary>
/// LIVE tests: attach to a running RobloxPlayerBeta and inject through the
/// real WriteEngine. Skipped unless ZOX_LIVE_ROBLOX=1.
///
/// This is the first and only exercise of the P/Invoke layer (OpenProcess,
/// Read/WriteProcessMemory, VirtualProtectEx, module base lookup) against a
/// real process — every other test uses a fake. Addresses are composed as
/// moduleBase + offset from the table, and ValueBuffer re-checks the live
/// bytes before anything is written.
///
/// Run:  ZOX_LIVE_ROBLOX=1 dotnet test --filter "FullyQualifiedName~Live"
/// </summary>
public sealed class LiveRobloxWriteTests
{
    private readonly ITestOutputHelper _out;

    public LiveRobloxWriteTests(ITestOutputHelper output) => _out = output;

    /// <summary>The flags requested for this trial run.</summary>
    private static readonly (string Name, string Value)[] Targets =
    [
        ("DFIntConnectionMTUSize", "1412"),
        ("DFIntCrossPlatformMinMTUSize", "1412"),
        ("DFIntRakNetMtuValue1InBytes", "1412"),
        ("DFIntRakNetMtuValue2InBytes", "1412"),
        ("DFIntRakNetMtuValue3InBytes", "1412"),
    ];

    [LiveFact]
    public async Task Inject_mtu_flags_into_running_roblox()
    {
        // ---- 1. locate + attach -------------------------------------------
        uint pid = ProcessLocator.FindPid();
        Assert.NotEqual(0u, pid);            // "start Roblox first"

        var log = new EventSink(historyCapacity: 50);
        using var mem = new ProcessMemory(log);

        Assert.True(mem.Attach(pid), $"could not attach to pid {pid}");
        _out.WriteLine($"pid={pid}  moduleBase=0x{mem.BaseAddress:X}  " +
                       $"moduleSize=0x{mem.ModuleSize:X}");

        Assert.True(mem.IsAlive());

        // ---- 2. offsets (live network, union of sources) -------------------
        using var offsets = new OffsetManager(http: new HttpClient(), log: log);
        var (fetched, fetchMessage) = await offsets.FetchAsync(force: true);
        _out.WriteLine($"offsets: {fetchMessage}  (Count={offsets.Count})");
        Assert.True(fetched, $"offset fetch failed: {fetchMessage}");

        // ---- 3. inject ------------------------------------------------------
        using var engine = new WriteEngine(mem, log) { DelayMs = 0, ReassertEnabled = false };
        engine.Start();

        _out.WriteLine("");
        _out.WriteLine($"{"FLAG",-32} {"OFFSET",-12} {"ADDRESS",-14} {"BEFORE",-10} {"AFTER",-8} RESULT");
        _out.WriteLine(new string('-', 100));

        int succeeded = 0;
        var unresolved = new List<string>();
        var unsafeTargets = new List<string>();

        foreach (var (name, value) in Targets)
        {
            ulong? offset = offsets.ResolveFuzzy(name);
            if (offset is null)
            {
                unresolved.Add(name);
                _out.WriteLine($"{name,-32} {"-",-12} {"-",-14} {"-",-10} {"-",-8} NO OFFSET");
                continue;
            }

            nuint address = mem.BaseAddress + (nuint)offset.Value;

            // what is actually in there right now
            byte[]? probeBefore = mem.Read(address, 8);
            int before = probeBefore is { Length: >= 4 }
                ? BitConverter.ToInt32(probeBefore, 0)
                : int.MinValue;

            // safety gate: refuses unless the live bytes look like a small int
            var buffer = ValueBuffer.Build(mem, address, value, "int", boolSize: 1);
            if (buffer is null)
            {
                unsafeTargets.Add(name);
                _out.WriteLine($"{name,-32} {"0x" + offset.Value.ToString("x"),-12} " +
                               $"{address.ToString("X"),-14} {before,-10} {"-",-8} UNSAFE (guard refused)");
                continue;
            }

            var job = await engine.SubmitAndWaitAsync(address, buffer.Value.Data,
                TimeSpan.FromSeconds(10));

            byte[]? probeAfter = mem.Read(address, 8);
            int after = probeAfter is { Length: >= 4 }
                ? BitConverter.ToInt32(probeAfter, 0)
                : int.MinValue;

            string verdict = job.Status switch
            {
                WriteStatus.Ok => after == 1412 ? "OK" : $"OK (readback={after})",
                WriteStatus.Reverted => "REVERTED (Roblox changed it back)",
                WriteStatus.Rejected => "REJECTED",
                _ => job.Status.ToString(),
            };
            if (job.Status == WriteStatus.Ok)
                succeeded++;

            _out.WriteLine($"{name,-32} {"0x" + offset.Value.ToString("x"),-12} " +
                           $"{address.ToString("X"),-14} {before,-10} {after,-8} {verdict}");
        }

        _out.WriteLine("");
        _out.WriteLine($"injected={succeeded}/{Targets.Length}  " +
                       $"unresolved={unresolved.Count}  refusedByGuard={unsafeTargets.Count}");
        if (unresolved.Count > 0)
            _out.WriteLine("  no offset: " + string.Join(", ", unresolved));
        if (unsafeTargets.Count > 0)
            _out.WriteLine("  guard refused: " + string.Join(", ", unsafeTargets));

        Assert.True(succeeded > 0,
            "no flag was written — offsets unresolved, guard refused everything, " +
            "or the writes were rejected. See the table above.");
    }

    [LiveFact]
    public void Can_read_the_roblox_module_without_writing()
    {
        // Pure read-only probe. If this fails, the whole attach path is broken
        // and nothing else in this file is worth trusting.
        uint pid = ProcessLocator.FindPid();
        Assert.NotEqual(0u, pid);

        using var mem = new ProcessMemory();
        Assert.True(mem.Attach(pid));
        Assert.NotEqual(nuint.Zero, mem.BaseAddress);
        Assert.True(mem.ModuleSize > 0);

        // the DOS header magic must read back as 'MZ'
        byte[]? header = mem.Read(mem.BaseAddress, 2);
        Assert.NotNull(header);
        Assert.Equal((byte)'M', header![0]);
        Assert.Equal((byte)'Z', header[1]);

        _out.WriteLine($"pid={pid} base=0x{mem.BaseAddress:X} size=0x{mem.ModuleSize:X} MZ=ok");
    }
}