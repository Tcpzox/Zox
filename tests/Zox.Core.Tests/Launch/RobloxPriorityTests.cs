using System.Diagnostics;
using Zox.Core.Launch;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// <see cref="RobloxPriorityApplier"/>.
///
/// The setting this implements existed for a while with nothing reading it, so
/// the interesting question is not "does priority class X map to Y" but "does
/// anything happen at all when this is switched" — which is what most of
/// these check.
/// </summary>
public class RobloxPriorityTests
{
    private static RobloxPriorityApplier Build(
        IReadOnlyList<int> pids,
        List<(int Pid, ProcessPriorityClass Priority)> applied,
        HashSet<int>? refuse = null)
    {
        return new RobloxPriorityApplier(
            find: () => pids,
            set: (pid, priority) =>
            {
                if (refuse?.Contains(pid) == true)
                    return false;

                applied.Add((pid, priority));
                return true;
            });
    }

    [Theory]
    [InlineData("High", ProcessPriorityClass.High)]
    [InlineData("Above normal", ProcessPriorityClass.AboveNormal)]
    [InlineData("Normal", ProcessPriorityClass.Normal)]
    [InlineData("Below normal", ProcessPriorityClass.BelowNormal)]
    [InlineData("Low", ProcessPriorityClass.Idle)]
    public void EveryLabelInTheComboMapsToARealWindowsPriority(
        string label, ProcessPriorityClass expected)
    {
        Assert.Equal(expected, RobloxPriorityApplier.ToPriorityClass(label));
    }

    [Theory]
    [InlineData("Realtime")]
    [InlineData("realtime")]
    [InlineData("")]
    [InlineData(null)]
    public void AnythingOutsideTheComboMapsToNothingAndSoChangesNothing(string? label)
    {
        // Realtime is the one that starves the compositor. It must not be
        // reachable by any route, including a hand-edited settings.json.
        Assert.Null(RobloxPriorityApplier.ToPriorityClass(label));
    }

    [Fact]
    public void EveryComboLabelHasAMapping()
    {
        foreach (string label in Storage.RobloxPriorityScale.Labels)
            Assert.NotNull(RobloxPriorityApplier.ToPriorityClass(label));
    }

    [Fact]
    public void EveryRunningRobloxProcessIsSet()
    {
        var applied = new List<(int, ProcessPriorityClass)>();
        var applier = Build([10, 11, 12], applied);

        RobloxPriorityReport report = applier.Apply("High");

        Assert.Equal(3, report.Changed);
        Assert.Equal(0, report.Refused);
        Assert.All(applied, a => Assert.Equal(ProcessPriorityClass.High, a.Item2));
    }

    [Fact]
    public void AProcessWindowsRefusesIsCountedRatherThanThrowing()
    {
        var applied = new List<(int, ProcessPriorityClass)>();
        var applier = Build([10, 11], applied, refuse: [11]);

        RobloxPriorityReport report = applier.Apply("Above normal");

        Assert.Equal(1, report.Changed);
        Assert.Equal(1, report.Refused);
        Assert.Single(applied);
    }

    [Fact]
    public void SettingItBackToNormalIsARealChangeNotANoOp()
    {
        // Otherwise the setting only ever ratchets up and there is no way back.
        var applied = new List<(int, ProcessPriorityClass)>();
        var applier = Build([10], applied);

        applier.Apply("Normal");

        Assert.Equal([(10, ProcessPriorityClass.Normal)], applied);
    }

    [Fact]
    public void NoRobloxRunningIsNotAFailure()
    {
        var applier = Build([], []);

        RobloxPriorityReport report = applier.Apply("High");

        Assert.False(report.DidAnything);
        Assert.Equal("Priority already set.", report.Summary);
    }

    [Fact]
    public void AnUnrecognisedLabelDoesNothingRatherThanGuessing()
    {
        var applied = new List<(int, ProcessPriorityClass)>();
        var applier = Build([10], applied);

        applier.Apply("something a user typed");

        Assert.Empty(applied);
    }
}
