using Microsoft.Win32;
using Zox.Core.Tweaks;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// A fake registry plus a fake shell, so every path through
/// <see cref="TweakApplier"/> is exercised without touching the real machine.
///
/// The fake is a plain dictionary rather than a mock framework because the
/// interesting behaviour is stateful — a tweak applied then reverted, a tweak
/// half written because one value was refused — and a dictionary makes that
/// readable in the assertion.
/// </summary>
internal sealed class FakeTweakHost
{
    public Dictionary<(bool Machine, string Path, string Name), object> Values { get; } = [];

    public List<string> Writes { get; } = [];
    public List<string> Deletes { get; } = [];
    public List<string> Commands { get; } = [];
    public List<string> OpenedPages { get; } = [];

    /// <summary>Value names whose write should fail, to force a partial apply.</summary>
    public HashSet<string> RefuseWrites { get; } = [];

    public int CommandExitCode { get; set; }

    public bool FailToOpen { get; set; }

    public void Seed(bool machine, string path, string name, object value) =>
        Values[(machine, path, name)] = value;

    public TweakApplier Build(int? powerValue = null, string? activePlan = null) => new(
        read: (m, p, n) => Values.TryGetValue((m, p, n), out var v) ? v : null,
        write: (m, p, n, v, _) =>
        {
            if (RefuseWrites.Contains(n))
                return false;

            Values[(m, p, n)] = v;
            Writes.Add($"{n}={v}");
            return true;
        },
        delete: (m, p, n) =>
        {
            Deletes.Add(n);
            return Values.Remove((m, p, n));
        },
        run: cmd =>
        {
            Commands.Add(cmd);
            return CommandExitCode;
        },
        open: uri =>
        {
            OpenedPages.Add(uri);
            return !FailToOpen;
        },
        readPower: (_, _) => powerValue,
        readPlan: () => activePlan);
}

/// <summary>
/// The hard-coded tweak list, <see cref="TweakSet"/>.
///
/// These are invariants about the shipped list rather than about one tweak's
/// behaviour. A person adding a tweak should trip one of these, because each
/// one exists because the mistake it catches is invisible at runtime.
/// </summary>
public class TweakSetTests
{
    [Fact]
    public void TheListIsNotEmptyAndHasNoDuplicateIds()
    {
        Assert.NotEmpty(TweakSet.All);

        var duplicates = TweakSet.All
            .GroupBy(t => t.Id, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        Assert.Empty(duplicates);
    }

    [Fact]
    public void EveryEntryHasAnIdTitleDescriptionAndCategory()
    {
        foreach (TweakDefinition tweak in TweakSet.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(tweak.Id));
            Assert.False(string.IsNullOrWhiteSpace(tweak.Title));
            Assert.False(string.IsNullOrWhiteSpace(tweak.Description));
            Assert.False(string.IsNullOrWhiteSpace(tweak.Category));
        }
    }

    [Fact]
    public void EveryEntryIsExactlyOneOfTheThreeRowKinds()
    {
        foreach (TweakDefinition tweak in TweakSet.All)
        {
            bool aSwitch = tweak.IsRegistry
                || tweak.IsPack
                || tweak.IsPower
                || (tweak.Command.Length > 0 && tweak.CommandRevert is { Length: > 0 });

            Assert.True(aSwitch || tweak.IsAction,
                $"{tweak.Id} is neither a reversible switch nor an action, " +
                "so the page would have nothing to draw for it.");
        }
    }

    [Fact]
    public void MachineWideValuesAreTheDeclaredOnes()
    {
        // Every HKLM value has to be a deliberate decision. The list below is
        // that decision written down: a Windows policy or kernel setting, each
        // one with an honest undo. A new one has to be added here, which is
        // what makes the reviewer look at it.
        string[] expected =
        [
            "AllowTelemetry",                 // diagnostic data policy
            "Disabled",                       // Windows Error Reporting
            "DisableUserPresenceQos",         // power throttling
            "GlobalTimerResolutionRequests",  // kernel timer
            "HiberbootEnabled",               // fast startup
            "HwSchMode",                      // GPU scheduling
            "PowerThrottlingOff",             // power throttling
            "NtfsDisableLastAccessUpdate",     // NTFS bookkeeping
            "NtfsDisable8dot3NameCreation",    // NTFS bookkeeping
            "CacheHashTableBucketSize",        // DNS cache tuning
            "CacheHashTableSize",              // DNS cache tuning
            "MaxCacheEntryTtlLimit",           // DNS cache tuning
            "MaxSOACacheEntryTtlLimit",        // DNS cache tuning
        ];

        var names = TweakSet.All
            .SelectMany(t => t.Values)
            .Where(v => v.IsMachineWide)
            .Select(v => v.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(expected.OrderBy(n => n, StringComparer.Ordinal), names);
    }

    [Fact]
    public void EveryPowerTweakNamesItsSettingOrPlan()
    {
        foreach (TweakDefinition tweak in TweakSet.All.Where(t => t.IsPower))
        {
            if (tweak.PowerPlan is { } plan)
            {
                Assert.Matches(
                    "^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$",
                    plan.OnGuid);
                Assert.Matches(
                    "^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$",
                    plan.OffGuid);
            }

            if (tweak.PowerSetting is { } setting)
            {
                Assert.False(string.IsNullOrWhiteSpace(setting.Subgroup));
                Assert.False(string.IsNullOrWhiteSpace(setting.Setting));
                Assert.True(int.TryParse(setting.On, out _));
                Assert.True(int.TryParse(setting.Off, out _));
            }

            // Mixing a power setting with registry values or a command would
            // make the applier pick one path and silently ignore the other.
            Assert.Empty(tweak.Values);
            Assert.Empty(tweak.Command);
        }
    }

    [Fact]
    public void NoEntryTouchesOneOfTheUndocumentedKnobs()
    {
        // The tweak document's "DO NOT IMPLEMENT AS AUTOMATIC TOGGLES" list.
        // These are widely circulated, unvalidated, and several of them make a
        // machine worse rather than faster.
        string[] banned =
        [
            "Win32PrioritySeparation", "NetworkThrottlingIndex", "SystemResponsiveness",
            "TcpAckFrequency", "TCPNoDelay", "SecondLevelDataCache", "LargeSystemCache",
            "DisablePagingExecutive", "IoPageLockLimit",
        ];

        foreach (TweakDefinition tweak in TweakSet.All)
        {
            foreach (TweakValue value in tweak.Values)
            {
                Assert.DoesNotContain(
                    banned,
                    b => value.Name.Contains(b, StringComparison.OrdinalIgnoreCase));
            }
        }
    }

    [Fact]
    public void EveryPackNamesRealRegistryTweaksAndNeverAnotherPack()
    {
        // A pack is a list of ids, so a typo silently shrinks it. These
        // invariants make the shrink loud. The registry-only rule matters most:
        // a pack member that opens a page or runs a one-way command would mean
        // switching the pack OFF does something other than undo.
        foreach (TweakDefinition pack in TweakSet.All.Where(t => t.IsPack))
        {
            Assert.NotEmpty(pack.Includes);
            Assert.Empty(pack.Values);
            Assert.Empty(pack.Command);
            Assert.Null(pack.PowerSetting);
            Assert.Null(pack.PowerPlan);
            Assert.False(pack.OpensPageOnly);

            Assert.Equal(
                pack.Includes.Count,
                pack.Includes.Distinct(StringComparer.OrdinalIgnoreCase).Count());

            foreach (string id in pack.Includes)
            {
                TweakDefinition? member = TweakSet.Find(id);
                Assert.NotNull(member);
                Assert.False(member!.IsPack, $"{pack.Id} includes the pack {member.Id}.");
                Assert.True(member.IsRegistry,
                    $"{pack.Id} includes {member.Id}, which is not a registry tweak.");
            }

            // Members() is what the applier and the page actually use, so it
            // must resolve every declared id and preserve the order.
            Assert.Equal(pack.Includes, TweakSet.Members(pack).Select(m => m.Id));
        }
    }

    [Fact]
    public void NoTweakBelongsToTwoPacks()
    {
        // A shared member would make switching one pack off silently switch a
        // value another pack shows as on. Honest, but confusing; keep packs
        // disjoint while there are only a handful.
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (TweakDefinition pack in TweakSet.All.Where(t => t.IsPack))
        {
            foreach (string id in pack.Includes)
            {
                Assert.False(seen.TryGetValue(id, out string? other),
                    $"{id} is in both {other} and {pack.Id}.");
                seen[id] = pack.Id;
            }
        }
    }

    [Fact]
    public void TheOfficialCttCommandIsTheOneFromTheDocument()
    {
        Assert.Contains("christitus.com/win", TweakSet.OfficialCtt);

        TweakDefinition ctt = TweakSet.All.Single(t => t.Id == "official-ctt");
        Assert.Equal(TweakSet.OfficialCtt, ctt.Command);
    }

    [Fact]
    public void TheCttEntryIsCopyOnlySoZoxNeverRunsTheRemoteScript()
    {
        // Zox executing a downloaded script is the exact pattern AV heuristics
        // flag — and it did get flagged. The row copies the command; running it
        // in an elevated terminal is the user's act, not Zox's.
        TweakDefinition ctt = TweakSet.All.Single(t => t.Id == "official-ctt");

        Assert.True(ctt.CopyCommandOnly);
        Assert.Null(ctt.CommandRevert);
        Assert.True(ctt.IsAction);
        Assert.False(ctt.CanBeTurnedOff);
    }

    [Fact]
    public void EveryRegistryValueNamesAKeyPathAndAValueName()
    {
        foreach (TweakDefinition tweak in TweakSet.All.Where(t => t.IsRegistry))
        {
            foreach (TweakValue value in tweak.Values)
            {
                Assert.False(string.IsNullOrWhiteSpace(value.Path));
                Assert.False(string.IsNullOrWhiteSpace(value.Name));
                Assert.False(string.IsNullOrWhiteSpace(value.On));

                // A value that cannot be parsed into its declared kind would be
                // written as a zero, which is a silent wrong answer.
                if (value.Kind == RegistryValueKind.DWord)
                {
                    Assert.True(int.TryParse(value.On, out _),
                        $"{tweak.Id}/{value.Name} is a DWORD but On is '{value.On}'.");
                }
            }
        }
    }

    [Fact]
    public void SettingsPageEntriesCarryAPageAndNoValues()
    {
        foreach (TweakDefinition tweak in TweakSet.All.Where(t => t.OpensPageOnly))
        {
            Assert.StartsWith("ms-settings:", tweak.OpensSettingsPage);
            Assert.Empty(tweak.Values);
            Assert.Empty(tweak.Command);
        }
    }
}

/// <summary>
/// <see cref="TweakApplier"/>: reading state back, applying, reverting.
///
/// The behaviour under test is the one the design asked for by name — "if it
/// is already on, not by Zox, still show it on, and turning it off reverts it
/// to the Windows default" — so most of these are really that one sentence,
/// from several angles.
/// </summary>
public class TweakApplierTests
{
    private const string Path = @"Software\ZoxTests";
    private const string Name = "Thing";

    private static TweakDefinition Registry(params TweakValue[] values) => new()
    {
        Id = "test.registry",
        Title = "Test tweak",
        Description = "A tweak that exists only in tests.",
        Category = "Test",
        Values = values,
    };

    private static TweakValue Value(string on, string? off = null, string name = Name) =>
        new(Path, name, on, off);

    // ------------------------------------------------------------ read back

    [Fact]
    public void ATweakNobodyHasTouchedReadsAsOff()
    {
        var host = new FakeTweakHost();
        TweakState state = host.Build().ReadState(Registry(Value("0")));

        Assert.False(state.Enabled);
        Assert.False(state.Partial);
    }

    [Fact]
    public void AValueZoxDidNotWriteButThatAlreadyMatchesStillReadsAsOn()
    {
        // THE headline rule: somebody else — or the user in regedit — set this.
        // The switch has to agree with Windows, not with Zox's memory of it.
        var host = new FakeTweakHost();
        host.Seed(false, Path, Name, 0);

        TweakState state = host.Build().ReadState(Registry(Value("0")));

        Assert.True(state.Enabled);
    }

    [Fact]
    public void AnIntAndAStringOfTheSameDigitsBothCountAsOn()
    {
        // The registry hands back int, long or string depending on how the
        // value was written and how old it is. "0", 0 and 0L are one state.
        foreach (object stored in new object[] { 0, 0L, "0" })
        {
            var host = new FakeTweakHost();
            host.Seed(false, Path, Name, stored);

            Assert.True(host.Build().ReadState(Registry(Value("0"))).Enabled);
        }
    }

    [Fact]
    public void AMultiValueTweakThatIsOnlyPartlyAppliedIsReportedAsPartialNotOff()
    {
        var host = new FakeTweakHost();
        host.Seed(false, Path, "A", 0);

        TweakState state = host.Build().ReadState(
            Registry(Value("0", name: "A"), Value("1", name: "B")));

        Assert.False(state.Enabled);
        Assert.True(state.Partial);
        Assert.Contains("B", state.Detail);
    }

    [Fact]
    public void AWindowsManagedFormOfTheSameValueReadsAsOn()
    {
        // NTFS stores "user managed, disabled" as 0x80000001. Treating that as
        // OFF would show a switch that lies on every current Windows install,
        // even though last-access updates are already disabled.
        var host = new FakeTweakHost();
        host.Seed(true, Path, Name, 2147483649L);

        TweakDefinition tweak = Registry(new TweakValue(
            Path, Name, "1", IsMachineWide: true)
        {
            AlsoOn = ["-2147483647", "2147483649"],
        });

        Assert.True(host.Build().ReadState(tweak).Enabled);
    }

    [Fact]
    public void AMachineWideValueIsReadFromTheMachineHive()
    {
        var host = new FakeTweakHost();
        host.Seed(true, Path, Name, 1);

        TweakDefinition tweak = Registry(new TweakValue(
            Path, Name, "1", IsMachineWide: true));

        Assert.True(host.Build().ReadState(tweak).Enabled);
    }

    // --------------------------------------------------------------- apply

    [Fact]
    public void ApplyingWritesTheOnValueAsTheRightKind()
    {
        var host = new FakeTweakHost();
        TweakResult result = host.Build().Apply(Registry(Value("0")), enabled: true);

        Assert.True(result.Ok);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        Assert.Equal(0, host.Values[(false, Path, Name)]);
    }

    [Fact]
    public void TurningOffDeletesTheValueRatherThanWritingAGuessedDefault()
    {
        // The point of Off being null. Writing a made-up "default" is how a
        // cleaner leaves a machine in a state it was never in.
        var host = new FakeTweakHost();
        host.Seed(false, Path, Name, 0);

        TweakResult result = host.Build().Apply(Registry(Value("0")), enabled: false);

        Assert.True(result.Ok);
        Assert.Contains(Name, host.Deletes);
        Assert.DoesNotContain(host.Writes, w => w.StartsWith(Name, StringComparison.Ordinal));
        Assert.False(host.Values.ContainsKey((false, Path, Name)));
    }

    [Fact]
    public void TurningOffWritesTheDeclaredUndoWhenThereIsOne()
    {
        // GameDVR is the real case: Windows ships it at 1, and "off" for that
        // tweak means going back to 1 rather than deleting it.
        var host = new FakeTweakHost();
        host.Seed(false, Path, Name, 0);

        host.Build().Apply(Registry(Value("0", "1")), enabled: false);

        Assert.Equal(1, host.Values[(false, Path, Name)]);
        Assert.Empty(host.Deletes);
    }

    [Fact]
    public void AValueWindowsRefusesIsReportedAndTheOnesThatWorkedAreCounted()
    {
        var host = new FakeTweakHost { RefuseWrites = { "B" } };

        TweakResult result = host.Build().Apply(
            Registry(Value("0", name: "A"), Value("1", name: "B")), enabled: true);

        Assert.False(result.Ok);
        Assert.Contains("B", result.Message);
        Assert.Contains("1 of 2", result.Message);
    }

    [Fact]
    public void ApplyThenRevertEndsWhereItStarted()
    {
        var host = new FakeTweakHost();
        host.Seed(false, Path, Name, 1);

        TweakApplier applier = host.Build();
        TweakDefinition tweak = Registry(Value("0", "1"));

        applier.Apply(tweak, enabled: true);
        Assert.True(applier.ReadState(tweak).Enabled);

        applier.Apply(tweak, enabled: false);
        Assert.False(applier.ReadState(tweak).Enabled);
        Assert.Equal(1, host.Values[(false, Path, Name)]);
    }

    // ------------------------------------------------------------- commands

    [Fact]
    public void AReversibleCommandRunsTheRevertCommandWhenTurnedOff()
    {
        var host = new FakeTweakHost();
        TweakDefinition tweak = new()
        {
            Id = "test.plan",
            Title = "Power plan",
            Description = "Switches power plan.",
            Command = "powercfg /setactive SCHEME_MIN",
            CommandRevert = "powercfg /setactive SCHEME_BALANCED",
        };

        host.Build().Apply(tweak, enabled: false);

        Assert.Equal(["powercfg /setactive SCHEME_BALANCED"], host.Commands);
    }

    [Fact]
    public void AOneWayCommandRefusesToPretendItCanBeUndone()
    {
        var host = new FakeTweakHost();
        TweakDefinition tweak = new()
        {
            Id = "test.flush",
            Title = "Flush DNS",
            Description = "One way.",
            Command = "ipconfig /flushdns",
            CommandRevert = null,
        };

        TweakResult result = host.Build().Apply(tweak, enabled: false);

        Assert.False(result.Ok);
        Assert.Contains("one-way", result.Message);
        Assert.Empty(host.Commands);
    }

    [Fact]
    public void ACopyOnlyCommandIsNeverExecutedEvenIfApplyIsAskedDirectly()
    {
        // The UI offers no Run for these, but the applier is the last line:
        // if a future caller (or a refactor) routes a copy-only tweak into
        // Apply, the remote script still must not execute from Zox.
        var host = new FakeTweakHost();
        TweakDefinition tweak = new()
        {
            Id = "test.copyonly",
            Title = "Remote script",
            Description = "The user runs this, not Zox.",
            Command = "irm example.com/script | iex",
            CommandRevert = null,
            CopyCommandOnly = true,
        };

        TweakResult result = host.Build().Apply(tweak, enabled: true);

        Assert.False(result.Ok);
        Assert.Contains("copy-only", result.Message);
        Assert.Contains("irm example.com/script | iex", result.Message);
        Assert.Empty(host.Commands);
    }

    [Fact]
    public void ANonZeroExitCodeIsAFailureNotASuccess()
    {
        var host = new FakeTweakHost { CommandExitCode = 1 };
        TweakDefinition tweak = new()
        {
            Id = "test.flush",
            Title = "Flush DNS",
            Description = "One way.",
            Command = "ipconfig /flushdns",
            CommandRevert = null,
        };

        TweakResult result = host.Build().Apply(tweak, enabled: true);

        Assert.False(result.Ok);
        Assert.Contains("1", result.Message);
    }

    // --------------------------------------------------------- settings page

    // --------------------------------------------------------------- power

    [Fact]
    public void APowerSettingReadsAsOnWhenWindowsReportsTheOnValue()
    {
        TweakDefinition tweak = new()
        {
            Id = "test.power",
            Title = "Core parking",
            Description = "A power setting that exists only in tests.",
            PowerSetting = new("SUB_PROCESSOR", "CPMINCORES", "100", "0"),
        };

        TweakState state = new FakeTweakHost().Build(powerValue: 100).ReadState(tweak);

        Assert.True(state.Enabled);
        Assert.Contains("CPMINCORES", state.Detail);
    }

    [Fact]
    public void APowerSettingThatCannotBeReadIsReportedRatherThanGuessed()
    {
        TweakDefinition tweak = new()
        {
            Id = "test.power",
            Title = "Core parking",
            Description = "A power setting that exists only in tests.",
            PowerSetting = new("SUB_PROCESSOR", "CPMINCORES", "100", "0"),
        };

        TweakState state = new FakeTweakHost().Build(powerValue: null).ReadState(tweak);

        Assert.False(state.Enabled);
        Assert.Contains("Could not read", state.Detail);
    }

    [Fact]
    public void ApplyingAPowerSettingWritesTheAcValueThenActivatesThePlan()
    {
        var host = new FakeTweakHost();
        TweakDefinition tweak = new()
        {
            Id = "test.power",
            Title = "USB suspend",
            Description = "A power setting that exists only in tests.",
            PowerSetting = new("sub-usb", "usb-suspend", "0", "1"),
        };

        TweakResult result = host.Build().Apply(tweak, enabled: true);

        Assert.True(result.Ok);
        Assert.Equal(
            [
                "powercfg /setacvalueindex SCHEME_CURRENT sub-usb usb-suspend 0",
                "powercfg /setactive SCHEME_CURRENT",
            ],
            host.Commands);
    }

    [Fact]
    public void TurningAPowerSettingOffWritesTheDeclaredWindowsDefault()
    {
        var host = new FakeTweakHost();
        TweakDefinition tweak = new()
        {
            Id = "test.power",
            Title = "USB suspend",
            Description = "A power setting that exists only in tests.",
            PowerSetting = new("sub-usb", "usb-suspend", "0", "1"),
        };

        host.Build().Apply(tweak, enabled: false);

        Assert.Contains(
            "powercfg /setacvalueindex SCHEME_CURRENT sub-usb usb-suspend 1",
            host.Commands);
    }

    /// <summary>
    /// Real <c>powercfg /qh SCHEME_CURRENT SUB_PROCESSOR CPMINCORES</c> output,
    /// trimmed to the part the parser reads. The setting is HIDDEN, which is
    /// why plain <c>powercfg /query</c> answers with the scheme header and no
    /// index: "Keep all CPU cores awake" read itself as unreadable and clicked
    /// itself back off (owner report, 2026-12-14).
    /// </summary>
    [Fact]
    public void TheAcIndexIsReadFromHiddenPowerSettingsOutput()
    {
        const string output =
            "Power Scheme GUID: 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c  (High performance)\r\n" +
            "  GUID Alias: SCHEME_MIN\r\n" +
            "  Subgroup GUID: 54533251-82be-4824-96c1-47b60b740d00  (Processor power management)\r\n" +
            "    Power Setting GUID: 0cc5b647-c1df-4637-891a-dec35c318583  (Processor performance core parking min cores)\r\n" +
            "    Current AC Power Setting Index: 0x00000064\r\n" +
            "    Current DC Power Setting Index: 0x00000000\r\n";

        Assert.Equal(100, TweakApplier.ParseAcIndex(output));
    }

    /// <summary>
    /// The DC line must never be mistaken for the AC one: on a laptop they
    /// differ, and this app writes AC only.
    /// </summary>
    [Fact]
    public void TheDcIndexIsNotReadAsTheAcIndex()
    {
        const string output =
            "    Current DC Power Setting Index: 0x00000064\r\n";

        Assert.Null(TweakApplier.ParseAcIndex(output));
    }

    /// <summary>The visible-setting case still parses, and a scheme header alone
    /// (the old failure) is null rather than a guessed zero.</summary>
    [Fact]
    public void APowercfgAnswerWithoutAnAcIndexIsNull()
    {
        const string headerOnly =
            "Power Scheme GUID: 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c  (High performance)\r\n" +
            "  GUID Alias: SCHEME_MIN\r\n";

        Assert.Null(TweakApplier.ParseAcIndex(headerOnly));
        Assert.Null(TweakApplier.ParseAcIndex(""));
        Assert.Equal(0, TweakApplier.ParseAcIndex(
            "    Current AC Power Setting Index: 0x00000000\r\n"));
    }

    [Fact]
    public void APowerPlanReadsAsOnOnlyWhenItIsTheActivePlan()
    {
        const string high = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
        const string balanced = "381b4222-f694-41f0-9685-ff5bb260df2e";

        TweakDefinition tweak = new()
        {
            Id = "test.plan",
            Title = "High performance",
            Description = "A plan switch that exists only in tests.",
            PowerPlan = new(high, balanced),
        };

        Assert.True(new FakeTweakHost().Build(activePlan: high).ReadState(tweak).Enabled);
        Assert.False(new FakeTweakHost().Build(activePlan: balanced).ReadState(tweak).Enabled);
    }

    [Fact]
    public void ApplyingAPowerPlanRunsPowercfgWithTheDeclaredGuid()
    {
        const string high = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
        const string balanced = "381b4222-f694-41f0-9685-ff5bb260df2e";

        var host = new FakeTweakHost();
        TweakDefinition tweak = new()
        {
            Id = "test.plan",
            Title = "High performance",
            Description = "A plan switch that exists only in tests.",
            PowerPlan = new(high, balanced),
        };

        host.Build().Apply(tweak, enabled: true);
        host.Build().Apply(tweak, enabled: false);

        Assert.Equal(
            [$"powercfg /setactive {high}", $"powercfg /setactive {balanced}"],
            host.Commands);
    }

    [Fact]
    public void ASettingsPageEntryOpensThePageAndWritesNothing()
    {
        var host = new FakeTweakHost();
        TweakDefinition tweak = new()
        {
            Id = "test.gamemode",
            Title = "Game Mode",
            Description = "Windows decides.",
            OpensSettingsPage = "ms-settings:gaming-gamemode",
        };

        TweakResult result = host.Build().Apply(tweak, enabled: true);

        Assert.True(result.Ok);
        Assert.Equal(["ms-settings:gaming-gamemode"], host.OpenedPages);
        Assert.Empty(host.Writes);
    }

    [Fact]
    public void APageWindowsRefusesToOpenIsReportedRatherThanClaimed()
    {
        var host = new FakeTweakHost { FailToOpen = true };
        TweakDefinition tweak = new()
        {
            Id = "test.gamemode",
            Title = "Game Mode",
            Description = "Windows decides.",
            OpensSettingsPage = "ms-settings:gaming-gamemode",
        };

        TweakResult result = host.Build().Apply(tweak, enabled: true);

        Assert.False(result.Ok);
        Assert.Contains("ms-settings:gaming-gamemode", result.Message);
    }

    // ------------------------------------------------------------- row kinds

    [Theory]
    [InlineData(true, false, false)]   // registry tweak
    [InlineData(false, false, false)]  // command with an undo
    [InlineData(false, true, false)]   // one-way command
    [InlineData(false, false, true)]   // settings page
    public void TheRowKindFlagsAgreeWithEachOther(
        bool registry, bool action, bool opensPage)
    {
        TweakDefinition tweak = new()
        {
            Id = "test.kind",
            Title = "Kind",
            Description = "A tweak that exists only in tests.",
            Values = registry ? [Value("0")] : [],
            Command = action || (!registry && !opensPage) ? "echo on" : "",
            // A real, non-empty revert for the reversible case. An empty
            // string is "no undo declared", which is the action case.
            CommandRevert = action ? null : "echo off",
            OpensSettingsPage = opensPage ? "ms-settings:gaming-gamemode" : null,
        };

        Assert.Equal(registry, tweak.IsRegistry);
        Assert.Equal(opensPage, tweak.OpensPageOnly);
        Assert.Equal(action || opensPage, tweak.IsAction);
    }

    [Fact]
    public void TheRealSetHasATweakForEveryRowKind()
    {
        // If the shipped set ever lost, say, every one-way command, the Run
        // button code would still compile and nobody would notice until a
        // user asked where the flush-DNS button went.
        Assert.Contains(TweakSet.All, t => t.IsRegistry);
        Assert.Contains(TweakSet.All, t => t.IsPack);
        Assert.Contains(TweakSet.All, t => t.OpensPageOnly);
        Assert.Contains(TweakSet.All, t => t.IsAction && !t.OpensPageOnly);
    }

    // ---------------------------------------------------------------- packs

    [Fact]
    public void APackIsOnOnlyWhenEveryMemberIsOn()
    {
        var host = new FakeTweakHost();
        TweakApplier applier = host.Build();
        TweakDefinition pack = TweakSet.Find("perf-gpu-profile")!;

        Assert.False(applier.ReadState(pack).Enabled);

        applier.Apply(pack, enabled: true);

        Assert.True(applier.ReadState(pack).Enabled);
        Assert.True(applier.ReadState(TweakSet.Find("hags")!).Enabled);

        applier.Apply(pack, enabled: false);

        Assert.False(applier.ReadState(pack).Enabled);
    }

    [Fact]
    public void APackWithSomeMembersOnIsPartialRatherThanOff()
    {
        var host = new FakeTweakHost();
        TweakApplier applier = host.Build();

        // One member only, as if the user had flipped that row themselves.
        applier.Apply(TweakSet.Find("transparency")!, enabled: true);

        TweakState state = applier.ReadState(TweakSet.Find("perf-frame-rate")!);

        Assert.False(state.Enabled);
        Assert.True(state.Partial);
        Assert.Contains("1 of", state.Detail);
    }

    [Fact]
    public void APackReportsAMemberWindowsRefusedButStillSwitchesTheRest()
    {
        var host = new FakeTweakHost { RefuseWrites = { "GameDVR_Enabled" } };

        TweakResult result = host.Build().Apply(
            TweakSet.Find("perf-frame-rate")!, enabled: true);

        Assert.False(result.Ok);
        Assert.Contains("failed", result.Message);
        Assert.Contains("Game DVR", result.Message);
    }
}
