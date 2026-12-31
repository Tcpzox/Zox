namespace Zox.Core.Input;

/// <summary>
/// Item desync: while its hotkey is held with Roblox in front, the worker
/// repeatedly taps the selected hotbar slot key. Rapid equip/release makes
/// Roblox throttle the item state, so the client and server disagree about
/// what is held. Ported from Spencer Macro Utilities' Item Desync macro
/// (app/macro_runtime.cpp: processItemDesyncMacro).
///
/// Nothing here talks to Win32. The input sender lives in
/// <c>Zox.App/ItemDesyncService.cs</c>; this type only names the numbers and
/// maps a slot to its number key.
/// </summary>
public static class ItemDesync
{
    /// <summary>F5 - the reference macro's default trigger. Not WASD, not a game action.</summary>
    public const int DefaultHotkey = 0x74;

    /// <summary>Hotbar slot default. 5 is the reference macro's default.</summary>
    public const int DefaultSlot = 5;

    /// <summary>Hotbar keys are 0-9; 0 selects the tenth slot where the game binds it.</summary>
    public const int MinSlot = 0;
    public const int MaxSlot = 9;

    public static int ClampSlot(int slot) => Math.Clamp(slot, MinSlot, MaxSlot);

    /// <summary>
    /// The virtual-key code of a hotbar slot: 0 → '0' (0x30), 5 → '5' (0x35),
    /// 9 → '9' (0x39). Out-of-range values clamp, so a hand-edited settings
    /// file can never send an unrelated key.
    /// </summary>
    public static int SlotKey(int slot) => 0x30 + ClampSlot(slot);
}
