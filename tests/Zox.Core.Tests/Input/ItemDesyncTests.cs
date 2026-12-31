using Zox.Core.Input;
using Zox.Core.Storage;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// <see cref="ItemDesync"/> - the slot-to-key mapping and the settings
/// bounds the input worker relies on.
/// </summary>
public class ItemDesyncTests
{
    [Fact]
    public void SlotKey_maps_hotbar_slots_to_number_keys()
    {
        Assert.Equal(0x30, ItemDesync.SlotKey(0));
        Assert.Equal(0x35, ItemDesync.SlotKey(5));
        Assert.Equal(0x39, ItemDesync.SlotKey(9));
    }

    [Fact]
    public void SlotKey_clamps_out_of_range_slots()
    {
        Assert.Equal(0x30, ItemDesync.SlotKey(-4));
        Assert.Equal(0x39, ItemDesync.SlotKey(42));
    }

    [Fact]
    public void Defaults_are_f5_and_slot_five()
    {
        var settings = new ZoxSettings();

        Assert.False(settings.ItemDesyncEnabled);
        Assert.Equal(0x74, settings.ItemDesyncHotkey);
        Assert.Equal(5, settings.ItemDesyncSlot);
        Assert.False(settings.CharacterDesyncEnabled);
    }

    [Fact]
    public void Normalize_clamps_the_item_desync_slot_and_bad_hotkeys()
    {
        var settings = new ZoxSettings
        {
            ItemDesyncSlot = 99,
            ItemDesyncHotkey = 9999,
        };

        settings.Normalize();

        Assert.Equal(9, settings.ItemDesyncSlot);
        Assert.Equal(ItemDesync.DefaultHotkey, settings.ItemDesyncHotkey);
    }

    [Fact]
    public void Normalize_keeps_zero_hotkey_as_no_binding()
    {
        var settings = new ZoxSettings { ItemDesyncHotkey = 0 };

        settings.Normalize();

        Assert.Equal(0, settings.ItemDesyncHotkey);
    }
}
