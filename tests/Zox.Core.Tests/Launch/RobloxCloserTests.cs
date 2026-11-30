using Xunit;
using Zox.Core.Launch;

namespace Zox.Core.Tests;

public class RobloxCloserTests
{
    [Fact]
    public void CloseAll_kills_every_running_client()
    {
        var killed = new List<int>();
        var closer = new RobloxCloser(
            findPids: () => [11, 22],
            kill: pid => { killed.Add(pid); return true; });

        Assert.Equal(2, closer.CloseAll());
        Assert.Equal([11, 22], killed);
    }

    [Fact]
    public void CloseAll_with_nothing_running_does_not_kill()
    {
        bool called = false;
        var closer = new RobloxCloser(
            findPids: () => [],
            kill: _ => { called = true; return true; });

        Assert.Equal(0, closer.CloseAll());
        Assert.False(called);
    }

    [Fact]
    public void CloseAll_keeps_going_and_counts_only_exits()
    {
        // 22 refuses to die; 33 must still be tried, and the count must be the
        // number that actually exited (the caller reports that to the user).
        var closer = new RobloxCloser(
            findPids: () => [11, 22, 33],
            kill: pid => pid != 22);

        Assert.Equal(2, closer.CloseAll());
    }

    [Fact]
    public void CloseAll_survives_a_throwing_kill()
    {
        var closer = new RobloxCloser(
            findPids: () => [11, 22],
            kill: pid => pid == 11 ? true : throw new InvalidOperationException("denied"));

        Assert.Equal(1, closer.CloseAll());
    }

    [Fact]
    public void Running_reports_the_lookup_and_fails_soft()
    {
        Assert.Equal(3, new RobloxCloser(findPids: () => [1, 2, 3]).Running);
        Assert.Equal(0, new RobloxCloser(findPids: () => throw new InvalidOperationException()).Running);
    }
}
