using Zox.Core.Launch;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// The housekeeping pass, driven entirely by fakes.
///
/// The important case is the second one: the background-window half used to call
/// the KILL delegate with the PID of RobloxPlayerBeta itself, so switching that
/// setting on would have ended the game. Hiding and killing are separate actions
/// now, and these tests keep them apart.
/// </summary>
public class RobloxHousekeeperTests
{
    /// <summary>Records every process the pass asked to end.</summary>
    private sealed class Recorder
    {
        public List<int> Killed { get; } = [];
        public List<int> HidFor { get; } = [];

        public bool Kill(int pid)
        {
            Killed.Add(pid);
            return true;
        }

        public int Hide(int pid)
        {
            HidFor.Add(pid);
            return 1;
        }
    }

    private static RobloxHousekeeper House(Recorder recorder,
        IReadOnlyList<int>? crashHandlers = null,
        IReadOnlyList<int>? gamePids = null) =>
        new(findPids: name => name == RobloxHousekeeper.CrashHandlerProcess
                ? crashHandlers ?? []
                : gamePids ?? [],
            kill: recorder.Kill,
            hideWindows: recorder.Hide);

    [Fact]
    public void Apply_with_both_switches_off_touches_nothing()
    {
        var recorder = new Recorder();

        var report = House(recorder, [11, 12], [21])
            .Apply(disableCrashHandler: false, disableBackgroundWindow: false);

        Assert.Empty(recorder.Killed);
        Assert.Empty(recorder.HidFor);
        Assert.False(report.DidAnything);
    }

    [Fact]
    public void Apply_hides_the_background_window_and_never_kills_the_game()
    {
        var recorder = new Recorder();

        var report = House(recorder, [11], [21])
            .Apply(disableCrashHandler: false, disableBackgroundWindow: true);

        Assert.Empty(recorder.Killed);          // the bug this guards
        Assert.Equal([21], recorder.HidFor);
        Assert.Equal(1, report.BackgroundWindowsHidden);
        Assert.Equal(0, report.CrashHandlersKilled);
        Assert.True(report.DidAnything);
    }

    [Fact]
    public void Apply_kills_crash_handlers_and_leaves_windows_alone()
    {
        var recorder = new Recorder();

        var report = House(recorder, [11, 12], [21])
            .Apply(disableCrashHandler: true, disableBackgroundWindow: false);

        Assert.Equal([11, 12], recorder.Killed);
        Assert.Empty(recorder.HidFor);
        Assert.Equal(2, report.CrashHandlersKilled);
        Assert.Equal(0, report.BackgroundWindowsHidden);
    }

    [Fact]
    public void Crash_handler_kills_never_touch_the_game_pid()
    {
        var recorder = new Recorder();

        House(recorder, [31], [31, 41])
            .Apply(disableCrashHandler: true, disableBackgroundWindow: true);

        // 31 is a crash-handler pid; 41 is the game and may only be hidden.
        Assert.Equal([31], recorder.Killed);
        Assert.Equal([31, 41], recorder.HidFor);
    }
}
