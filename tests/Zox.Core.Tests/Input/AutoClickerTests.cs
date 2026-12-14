using Zox.Core.Input;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// <see cref="ClickerState"/> — the hotkey rule the click service executes.
///
/// Three behaviours matter and each one is a bug when it is wrong: toggle flips
/// once per real press, hold clicks only while the key is down, and Windows'
/// auto-repeat while a key is held must not be mistaken for more presses.
/// </summary>
public class ClickerStateTests
{
    [Fact]
    public void Toggle_starts_idle()
    {
        var state = new ClickerState(holdMode: false);

        Assert.False(state.IsActive);
    }

    [Fact]
    public void Toggle_flips_on_each_press_and_ignores_the_release()
    {
        var state = new ClickerState(holdMode: false);

        Assert.True(state.OnKeyDown());
        Assert.True(state.OnKeyUp());      // releasing must not stop it
        Assert.False(state.OnKeyDown());
    }

    [Fact]
    public void Toggle_ignores_auto_repeat_while_the_key_is_held()
    {
        var state = new ClickerState(holdMode: false);

        Assert.True(state.OnKeyDown());
        for (int repeat = 0; repeat < 10; repeat++)
            Assert.True(state.OnKeyDown());

        Assert.True(state.IsActive);

        // One release and one fresh press: now it may stop.
        state.OnKeyUp();
        Assert.False(state.OnKeyDown());
    }

    [Fact]
    public void Hold_clicks_only_between_press_and_release()
    {
        var state = new ClickerState(holdMode: true);

        Assert.False(state.IsActive);
        Assert.True(state.OnKeyDown());
        Assert.True(state.IsActive);
        Assert.False(state.OnKeyUp());
        Assert.False(state.IsActive);
    }

    [Fact]
    public void Hold_ignores_auto_repeat_and_a_stray_release()
    {
        var state = new ClickerState(holdMode: true);

        Assert.False(state.OnKeyUp());     // never pressed
        Assert.True(state.OnKeyDown());
        Assert.True(state.OnKeyDown());    // auto-repeat keeps it on
        Assert.True(state.IsActive);
    }

    [Fact]
    public void Reset_forgets_a_held_key_and_leaves_it_idle()
    {
        var state = new ClickerState(holdMode: true);
        state.OnKeyDown();

        state.Reset();

        Assert.False(state.IsActive);
        // Re-arming after Reset still works: the key counts as a new press.
        Assert.True(state.OnKeyDown());
    }
}

/// <summary>The clock and the hotkey's name.</summary>
public class AutoClickerTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(8, 8)]
    [InlineData(20, 20)]
    [InlineData(100, 100)]
    [InlineData(500, 100)]
    [InlineData(-4, 1)]
    public void Clicks_per_second_are_clamped(int asked, int stored) =>
        Assert.Equal(stored, AutoClicker.ClampCps(asked));

    [Theory]
    [InlineData(1, 1000)]
    [InlineData(8, 125)]
    [InlineData(20, 50)]
    [InlineData(0, 1000)]      // clamped to 1 cps, not a divide by zero
    public void Interval_is_never_zero_and_never_faster_than_asked(int cps, int ms) =>
        Assert.Equal(ms, AutoClicker.IntervalMs(cps));

    [Theory]
    [InlineData(0, "None")]
    [InlineData(0x75, "F6")]
    [InlineData(0x70, "F1")]
    [InlineData(0x87, "F24")]
    [InlineData(0x45, "E")]
    [InlineData(0x37, "7")]
    [InlineData(0x20, "Space")]
    [InlineData(0x1B, "Esc")]
    [InlineData(0xA2, "Ctrl")]
    [InlineData(0x2E, "Delete")]
    public void Keys_are_named_readably(int virtualKey, string name) =>
        Assert.Equal(name, AutoClicker.KeyName(virtualKey));

    [Fact]
    public void Unknown_keys_fall_back_to_hex_so_two_bindings_still_differ() =>
        Assert.Equal("0xE2", AutoClicker.KeyName(0xE2));

    [Fact]
    public void Default_hotkey_is_named() =>
        Assert.Equal("F6", AutoClicker.KeyName(AutoClicker.DefaultHotkey));
}
