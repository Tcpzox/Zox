using Zox.Core.Input;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// <see cref="SnapTapPolicy"/> — the Snap Tap rule the keyboard hook executes.
///
/// The old hook could not pass these: it never tracked a key-up, never asked
/// whether the opposing key was held, and called its own rule with
/// <c>alreadyHeld: false</c> every single time, so every answer was "let it
/// through". These tests exist to make that impossible to reintroduce
/// silently.
/// </summary>
public class SnapTapPolicyTests
{
    private const int A = 0x41;
    private const int D = 0x44;
    private const int W = 0x57;
    private const int S = 0x53;

    private static SnapTapPolicy SnapTap() =>
        new([[A, D], [W, S]], lastKeyWins: true);

    private static SnapTapPolicy FirstKeyWins() =>
        new([[A, D], [W, S]], lastKeyWins: false);

    [Fact]
    public void OneKeyAloneIsLeftCompletelyAlone()
    {
        var policy = SnapTap();

        Assert.Empty(policy.KeyDown(A));
        Assert.Empty(policy.KeyUp(A));
    }

    [Fact]
    public void OpposingKeyReleasesTheHeldOne()
    {
        var policy = SnapTap();
        policy.KeyDown(A);

        // Hold A, press D: the game has to be told A went up.
        var actions = policy.KeyDown(D);

        var released = Assert.Single(actions);
        Assert.Equal(SnapTapActionKind.Release, released.Kind);
        Assert.Equal(A, released.VirtualKey);
    }

    [Fact]
    public void ReleasingTheNewKeyBringsTheHeldOneBack()
    {
        var policy = SnapTap();
        policy.KeyDown(A);          // A down
        policy.KeyDown(D);          // D down, A released in-game

        // Let D go while A is still physically held: A takes over again.
        var actions = policy.KeyUp(D);

        var pressed = Assert.Single(actions);
        Assert.Equal(SnapTapActionKind.Press, pressed.Kind);
        Assert.Equal(A, pressed.VirtualKey);
    }

    [Fact]
    public void ReleasingTheReleasedKeyRestoresNothing()
    {
        var policy = SnapTap();
        policy.KeyDown(A);
        policy.KeyDown(D);          // A is now "released" in-game

        // The player lets go of the key the game already thinks is up. There
        // is nothing to restore and nothing to send.
        Assert.Empty(policy.KeyUp(A));
    }

    [Fact]
    public void HoldingBothThenReleasingNewestLeavesTheOldestHeld()
    {
        var policy = SnapTap();
        policy.KeyDown(A);
        policy.KeyDown(D);

        // A is still physically down and was re-pressed on D's release.
        var actions = policy.KeyUp(D);
        Assert.Equal(A, Assert.Single(actions).VirtualKey);

        // Now A alone goes up — nothing left to hand back.
        Assert.Empty(policy.KeyUp(A));
    }

    [Fact]
    public void GroupsDoNotInterfere()
    {
        var policy = SnapTap();
        policy.KeyDown(A);

        // W is a different group: pressing it must not touch A.
        Assert.Empty(policy.KeyDown(W));
    }

    [Fact]
    public void AutoRepeatOfAHeldKeyIsIgnored()
    {
        var policy = SnapTap();
        policy.KeyDown(A);
        policy.KeyDown(D);

        // The held key's auto-repeat must not re-release anything, or the
        // player would lose the direction they are actively holding.
        Assert.Empty(policy.KeyDown(D));
    }

    [Fact]
    public void RepeatedTapsWhileHeldEachTakeOverAndHandBack()
    {
        var policy = SnapTap();
        policy.KeyDown(A);

        for (int tap = 0; tap < 3; tap++)
        {
            var down = policy.KeyDown(D);
            Assert.Equal(SnapTapActionKind.Release, Assert.Single(down).Kind);

            var up = policy.KeyUp(D);
            Assert.Equal(SnapTapActionKind.Press, Assert.Single(up).Kind);
        }
    }

    [Fact]
    public void FirstKeyWinsSwallowsTheNewKeyAndHandsOverOnRelease()
    {
        var policy = FirstKeyWins();
        policy.KeyDown(A);

        // The key already held keeps control: the new press never lands.
        var swallowed = policy.KeyDown(D);
        Assert.Equal(SnapTapActionKind.Swallow, Assert.Single(swallowed).Kind);

        // Letting the controlling key go hands over, instead of stranding the
        // player with a key the game never saw.
        var handedOver = policy.KeyUp(A);
        var pressed = Assert.Single(handedOver);
        Assert.Equal(SnapTapActionKind.Press, pressed.Kind);
        Assert.Equal(D, pressed.VirtualKey);
    }

    [Fact]
    public void AKeyOutsideEveryGroupIsNeverTouched()
    {
        var policy = SnapTap();

        Assert.Empty(policy.KeyDown(0x20));      // space
        Assert.Empty(policy.KeyUp(0x20));
    }

    [Fact]
    public void ResetForgetsHeldKeys()
    {
        var policy = SnapTap();
        policy.KeyDown(A);

        policy.Reset();

        // After a reset the next press is a fresh press: no stale "A is held"
        // state may release a key the player is not touching.
        Assert.Empty(policy.KeyDown(D));
    }

    [Fact]
    public void OneKeyGroupsAreRefused()
    {
        // A "pair" with one key cannot cancel anything; installing a hook for
        // it would be a switch that does nothing.
        var policy = new SnapTapPolicy([[A]], lastKeyWins: true);

        Assert.False(policy.IsUsable);
        Assert.Empty(policy.KeyDown(A));
    }

    [Fact]
    public void DuplicateKeysInAGroupAreCollapsed()
    {
        var policy = new SnapTapPolicy([[A, A, D]], lastKeyWins: true);

        Assert.True(policy.IsUsable);
        Assert.Equal(2, policy.Keys.Count);
    }
}
