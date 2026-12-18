using Zox.Core.Flags;
using Zox.Core.Logging;
using Zox.Core.Injection;
using Xunit;

namespace Zox.Core.Tests;

public class FlagsImporterTests
{
    [Fact]
    public void Parses_the_object_form()
    {
        var flags = FlagsImporter.Parse("""
            { "FFlagDebugDisplayFPS": "true", "DFIntTaskSchedulerTargetFps": "60" }
            """);

        Assert.Equal(2, flags.Count);
        Assert.Equal("FFlagDebugDisplayFPS", flags[0].Name);
        Assert.Equal("true", flags[0].Value);
        Assert.Equal("bool", flags[0].Type);              // inferred
        Assert.Equal("int", flags[1].Type);
    }

    [Fact]
    public void Parses_our_own_array_form_and_keeps_explicit_types()
    {
        var flags = FlagsImporter.Parse("""
            [{"name":"FFlagA","value":"0","type":"int"},
             {"name":"FFlagB","value":"hello","type":"string"}]
            """);

        Assert.Equal(2, flags.Count);
        Assert.Equal("int", flags[0].Type);
        Assert.Equal("string", flags[1].Type);
    }

    [Fact]
    public void Array_items_without_a_name_are_dropped()
    {
        var flags = FlagsImporter.Parse("""[{"value":"1"},{"name":"OK","value":"2"}]""");

        Assert.Single(flags);
        Assert.Equal("OK", flags[0].Name);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json at all")]
    [InlineData("[1,2,3]")]
    [InlineData("42")]
    public void Unusable_input_yields_an_empty_list(string? json)
    {
        Assert.Empty(FlagsImporter.Parse(json));
    }

    [Fact]
    public void JSON_booleans_and_numbers_stringify()
    {
        var flags = FlagsImporter.Parse("""{"A":true,"B":false,"C":60}""");

        Assert.Equal("true", flags.Single(f => f.Name == "A").Value);
        Assert.Equal("false", flags.Single(f => f.Name == "B").Value);
        Assert.Equal("60", flags.Single(f => f.Name == "C").Value);
    }
}

public sealed class FlagStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(),
        "zox-flags-" + Guid.NewGuid());
    private readonly string _path;

    public FlagStoreTests() => _path = Path.Combine(_dir, "flags.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void Missing_file_loads_empty()
    {
        Assert.Empty(new FlagStore(_path).Flags);
    }

    [Fact]
    public void Save_then_load_round_trips()
    {
        var store = new FlagStore(_path);
        store.Import(FlagsImporter.Parse("""{"FFlagA":"true","DFIntB":"60"}"""));

        Assert.True(store.Save());
        var reloaded = new FlagStore(_path);

        Assert.Equal(2, reloaded.Flags.Count);
        Assert.Equal("FFlagA", reloaded.Flags[0].Name);
    }

    [Fact]
    public void Corrupt_file_loads_empty_rather_than_throwing()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_path, "{ broken");

        Assert.Empty(new FlagStore(_path).Flags);
    }

    [Fact]
    public void Import_replaces_the_whole_list()
    {
        var store = new FlagStore(_path);
        store.Import(FlagsImporter.Parse("""{"A":"1"}"""));

        int n = store.Import(FlagsImporter.Parse("""{"B":"2","C":"3"}"""));

        Assert.Equal(2, n);
        Assert.Equal(["B", "C"], store.Flags.Select(f => f.Name));
    }

    [Fact]
    public void Merge_adds_new_and_updates_existing()
    {
        var store = new FlagStore(_path);
        store.Import(FlagsImporter.Parse("""{"A":"1","B":"2"}"""));

        int changed = store.Merge(FlagsImporter.Parse("""{"B":"99","C":"3"}"""));

        Assert.Equal(2, changed);                       // B updated, C added
        Assert.Equal(3, store.Flags.Count);
        Assert.Equal(["A", "B", "C"], store.Flags.Select(f => f.Name));
        Assert.Equal("99", store.Flags[1].Value);       // order preserved
    }

    [Fact]
    public void Merge_is_idempotent_for_identical_entries()
    {
        var store = new FlagStore(_path);
        store.Import(FlagsImporter.Parse("""{"A":"1"}"""));

        Assert.Equal(0, store.Merge(FlagsImporter.Parse("""{"A":"1"}""")));
    }

    [Fact]
    public void MergeConflicts_lists_only_names_whose_value_would_change()
    {
        var store = new FlagStore(_path);
        store.Import(FlagsImporter.Parse("""{"A":"1","B":"2"}"""));

        // A changes, B is identical, C is new — one conflict, not three.
        var conflicts = store.MergeConflicts(
            FlagsImporter.Parse("""{"A":"9","B":"2","C":"3"}"""));

        Assert.Equal(["A"], conflicts.Select(f => f.Name));
    }

    [Fact]
    public void MergeConflicts_is_empty_when_nothing_collides()
    {
        var store = new FlagStore(_path);
        store.Import(FlagsImporter.Parse("""{"A":"1"}"""));

        Assert.Empty(store.MergeConflicts(FlagsImporter.Parse("""{"C":"3"}""")));
    }

    [Fact]
    public void Merge_without_overwrite_keeps_existing_values_and_still_adds_new_flags()
    {
        var store = new FlagStore(_path);
        store.Import(FlagsImporter.Parse("""{"A":"1"}"""));

        int changed = store.Merge(FlagsImporter.Parse("""{"A":"9","C":"3"}"""),
            overwriteExisting: false);

        Assert.Equal(1, changed);                       // C added, A untouched
        Assert.Equal("1", store.Flags[0].Value);
        Assert.Equal(2, store.Flags.Count);
        Assert.Equal("C", store.Flags[1].Name);
    }

    [Fact]
    public void Merging_a_changed_value_marks_it_pending_for_reinject()
    {
        var store = new FlagStore(_path);
        store.Import(FlagsImporter.Parse("""{"A":"1"}"""));
        store.Flags[0].Status = FlagStatus.Ok;

        store.Merge(FlagsImporter.Parse("""{"A":"2"}"""));

        Assert.Equal(FlagStatus.Pending, store.Flags[0].Status);
    }

    [Fact]
    public void Transient_status_is_not_persisted()
    {
        var store = new FlagStore(_path);
        store.Import(FlagsImporter.Parse("""{"A":"1"}"""));
        store.Flags[0].Status = FlagStatus.Ok;
        store.Flags[0].Offset = 0x1234;
        store.Save();

        Assert.Equal(FlagStatus.Pending, new FlagStore(_path).Flags[0].Status);
    }
}

public class RobloxWatcherTests
{
    private uint _fakePid;

    private RobloxWatcher Watcher(bool auto = false) =>
        new(findPid: _ => _fakePid) { AutoInjectEnabled = auto };

    [Fact]
    public void First_poll_reports_running_and_raises_the_event()
    {
        _fakePid = 4242;
        int raised = 0;
        var w = Watcher();
        w.StatusChanged += (_, _) => raised++;

        w.Poll();

        Assert.True(w.IsRunning);
        Assert.Equal(4242u, w.Pid);
        Assert.Equal(1, raised);
    }

    [Fact]
    public void Steady_state_does_not_re_raise()
    {
        _fakePid = 4242;
        int raised = 0;
        var w = Watcher();
        w.StatusChanged += (_, _) => raised++;

        w.Poll();
        w.Poll();
        w.Poll();

        Assert.Equal(1, raised);          // transitions only, not every tick
    }

    [Fact]
    public void A_pid_change_is_a_transition()
    {
        _fakePid = 1;
        int raised = 0;
        var w = Watcher();
        w.StatusChanged += (_, _) => raised++;

        w.Poll();
        _fakePid = 2;
        w.Poll();

        Assert.Equal(2, raised);
    }

    [Fact]
    public void Exit_reports_not_running()
    {
        _fakePid = 4242;
        var states = new List<bool>();
        var w = Watcher();
        w.StatusChanged += (running, _) => states.Add(running);

        w.Poll();
        _fakePid = 0;
        w.Poll();

        Assert.Equal([true, false], states);
        Assert.False(w.IsRunning);
    }

    [Fact]
    public async Task Auto_inject_fires_only_on_the_starting_edge()
    {
        _fakePid = 0;
        int fired = 0;
        var w = Watcher(auto: true);
        w.RobloxAppeared += () => { fired++; return Task.CompletedTask; };

        w.Poll();                       // not running — nothing
        _fakePid = 777;
        w.Poll();                       // appeared — fire
        w.Poll();                       // still up — must NOT fire again

        await Task.Delay(150);          // handler runs on a background task
        Assert.Equal(1, fired);
    }

    [Fact]
    public void Auto_inject_does_not_fire_when_disabled()
    {
        _fakePid = 0;
        int fired = 0;
        var w = Watcher(auto: false);
        w.RobloxAppeared += () => { fired++; return Task.CompletedTask; };

        w.Poll();
        _fakePid = 777;
        w.Poll();

        Assert.Equal(0, fired);
    }

    [Fact]
    public void A_throwing_lookup_does_not_kill_the_watch()
    {
        var w = new RobloxWatcher(findPid: _ => throw new InvalidOperationException("boom"));

        w.Poll();       // must not throw

        Assert.False(w.IsRunning);
    }
}

public class InjectionServiceTests : IDisposable
{
    private readonly EventSink _log = new();

    private InjectionService Service() =>
        new(new Zox.Core.Offsets.OffsetManager(
                cachePath: Path.Combine(Path.GetTempPath(),
                    "zox-no-cache-" + Guid.NewGuid() + ".json"),
                log: _log),
            _log);

    public void Dispose() { }

    [Fact]
    public void Attach_fails_cleanly_when_roblox_is_not_running()
    {
        // No Roblox under test: FindPid returns 0, so this must be false, not throw.
        if (Zox.Core.Memory.ProcessLocator.FindPid() != 0)
            return;                       // machine has Roblox; skip the negative

        Assert.False(Service().Attach());
    }

    [Fact]
    public async Task Injecting_without_roblox_reports_rejected()
    {
        if (Zox.Core.Memory.ProcessLocator.FindPid() != 0)
            return;

        var svc = Service();
        var flags = FlagsImporter.Parse("""{"FFlagA":"true"}""");

        var last = await svc.InjectAsync(flags);

        Assert.Equal(FlagStatus.Rejected, last.Status);
        Assert.Contains("not running", last.Detail ?? "");
    }

    [Fact]
    public void VerifyAll_without_roblox_is_a_no_op()
    {
        if (Zox.Core.Memory.ProcessLocator.FindPid() != 0)
            return;

        var svc = Service();
        var flags = FlagsImporter.Parse("""{"FFlagA":"true"}""");

        Assert.Equal(0, svc.VerifyAll(flags));
    }

    [Theory]
    [InlineData("DFIntSignalRHubConnectionBaseRetryTimeMs", "100", "int")]
    [InlineData("FIntTaskSchedulerMaxNumOfJobs", "86", "int")]
    public async Task Known_bad_flags_are_skipped_and_never_written(
        string name, string value, string type)
    {
        // The downloaded table can point a flag at the wrong cell; writing the
        // SignalR flag's address enlarged the Roblox UI ~3x. The guard must
        // refuse before any byte reaches the process.
        var offsets = new Zox.Core.Offsets.OffsetManager(
            cachePath: Path.Combine(Path.GetTempPath(),
                "zox-no-cache-" + Guid.NewGuid() + ".json"),
            log: _log);
        offsets.Resolver.Replace(new Dictionary<string, ulong>
        {
            [Zox.Core.Flags.FlagTypes.CleanPrefix(name)] = 0x1234,
        });
        var mem = new RecordingMemory();
        var svc = new InjectionService(offsets, mem, _log, findPid: () => 4242);
        var flags = new List<FlagEntry> { new(name, value, type) };

        var last = await svc.InjectAsync(flags);

        Assert.Equal(FlagStatus.Unsafe, flags[0].Status);
        Assert.Contains("skipped", flags[0].Detail ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, mem.Writes);
        Assert.Equal(FlagStatus.Unsafe, last.Status);
    }

    /// <summary>Fake client memory: reads zeros and counts every write.</summary>
    private sealed class RecordingMemory : Zox.Core.Memory.ProcessMemory
    {
        public int Writes { get; private set; }
        public override uint Pid => 4242;
        public override nuint BaseAddress => 0x10000;
        public override uint ModuleSize => 0x100000;
        public override bool IsAttached => true;
        public override bool IsAlive() => true;
        public override bool Attach(uint pid, int retries = 4) => true;
        public override byte[]? Read(nuint address, int size) => new byte[size];
        public override bool Write(nuint address, ReadOnlySpan<byte> data) { Writes++; return true; }
    }

    [Fact]
    public void Status_labels_match_the_v3_1_vocabulary()
    {
        Assert.Equal("OK", FlagStatusText.Label(FlagStatus.Ok));
        Assert.Equal("REJECTED", FlagStatusText.Label(FlagStatus.Rejected));
        Assert.Equal("REVERTED", FlagStatusText.Label(FlagStatus.Reverted));
        Assert.Equal("UNSAFE", FlagStatusText.Label(FlagStatus.Unsafe));
        Assert.Equal("NO OFFSET", FlagStatusText.Label(FlagStatus.NoOffset));
        Assert.Equal("BLACKLISTED", FlagStatusText.Label(FlagStatus.Skipped));
        Assert.Equal("—", FlagStatusText.Label(FlagStatus.Pending));
    }

    [Fact]
    public async Task A_blacklisted_flag_is_skipped_before_attaching()
    {
        // The run has nothing to do, so this must not depend on Roblox being
        // present: no attach, no offset lookup, just the visible skip.
        var svc = Service();
        svc.IsBlacklisted = name => name.Equals("FFlagA", StringComparison.OrdinalIgnoreCase);
        var flags = FlagsImporter.Parse("""{"FFlagA":"true"}""");

        var last = await svc.InjectAsync(flags);

        Assert.Equal(FlagStatus.Skipped, flags[0].Status);
        Assert.Equal(BlacklistStore.SkipDetail, flags[0].Detail);
        Assert.Equal(FlagStatus.Skipped, last.Status);
        Assert.Contains("blacklist", last.Detail ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_blacklist_only_skips_the_names_it_contains()
    {
        if (Zox.Core.Memory.ProcessLocator.FindPid() != 0)
            return;                       // machine has Roblox; skip the negative

        var svc = Service();
        svc.IsBlacklisted = name => name == "FFlagA";
        var flags = FlagsImporter.Parse("""{"FFlagA":"true","FFlagB":"true"}""");

        var last = await svc.InjectAsync(flags);

        Assert.Equal(FlagStatus.Skipped, flags[0].Status);
        // The other flag was still queued — the attach then failed for the
        // honest reason (no Roblox process), so it stays Pending and the run
        // reports rejected. A blacklisted flag is the only one marked Skipped.
        Assert.Equal(FlagStatus.Pending, flags[1].Status);
        Assert.Equal(FlagStatus.Rejected, last.Status);
        Assert.Contains("not running", last.Detail ?? "");
    }
}