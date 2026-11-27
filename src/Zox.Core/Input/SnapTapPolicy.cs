namespace Zox.Core.Input;

/// <summary>What the keyboard hook should do about one key event.</summary>
public enum SnapTapActionKind
{
    /// <summary>Swallow the event: the game must not see this key change.</summary>
    Swallow,

    /// <summary>Inject a key-up for this key — it is physically held, but the
    /// game is told it was let go.</summary>
    Release,

    /// <summary>Inject a key-down for this key — it is physically held and was
    /// released in-game earlier, so it takes over again.</summary>
    Press,
}

/// <summary>One instruction for the hook layer.</summary>
public readonly record struct SnapTapAction(SnapTapActionKind Kind, int VirtualKey);

/// <summary>
/// The Snap Tap rule, as a pure state machine.
///
/// This is what cafali/SnapKey does — the tool the owner actually uses, and
/// the behaviour the Settings page has been promising all along:
///
///   hold A, press D  ->  A is RELEASED for you, D carries
///   release D        ->  A is PRESSED again, because you are still holding it
///   groups are independent: A/D and W/S never see each other
///
/// The previous implementation could not do any of that. It handed
/// <c>alreadyHeld: false</c> to its own rule on every event, never tracked a
/// key-up, and never consulted the held-key set it was busy filling in — so
/// the answer was always "let it through" and the hook swallowed nothing. It
/// was a switch that saved a setting and changed no input, which is exactly
/// the class of bug the owner asked to have hunted down.
///
/// Keeping the rule here, away from Win32, is what makes it testable: the hook
/// is a few lines of P/Invoke around these methods.
/// </summary>
public sealed class SnapTapPolicy
{
    private sealed class Group(int[] keys)
    {
        public readonly int[] Keys = keys;

        /// <summary>Keys of this group currently held, oldest first.</summary>
        public readonly List<int> Held = [];

        /// <summary>The key this group told the game to let go of, or -1. It
        /// can still be physically held — that is the whole point.</summary>
        public int Suspended = -1;

        /// <summary>Keys the game was never told about (first-key-wins).</summary>
        public readonly HashSet<int> Swallowed = [];

        public bool Owns(int virtualKey) => Array.IndexOf(Keys, virtualKey) >= 0;

        public bool IsHeld(int virtualKey) => Held.Contains(virtualKey);
    }

    private readonly Group[] _groups;
    private readonly bool _lastKeyWins;

    /// <param name="groups">Virtual-key codes, one array per group (A/D, W/S).</param>
    /// <param name="lastKeyWins">True for Snap Tap behaviour; false for
    /// "first key wins", which lets the key already held keep control.</param>
    public SnapTapPolicy(IEnumerable<int[]> groups, bool lastKeyWins)
    {
        _groups = [.. groups
            .Where(g => g.Length >= 2)
            .Select(g => new Group([.. g.Distinct()]))];
        _lastKeyWins = lastKeyWins;
    }

    /// <summary>A hook with no usable group does nothing, so it is not worth
    /// installing — the caller checks this before SetWindowsHookEx.</summary>
    public bool IsUsable => _groups.Length > 0;

    /// <summary>Every key any group listens for.</summary>
    public IReadOnlyList<int> Keys => [.. _groups.SelectMany(g => g.Keys)];

    /// <summary>Forget everything. A reinstalled hook must never inherit a
    /// stale held-key set from the session before it.</summary>
    public void Reset()
    {
        foreach (var group in _groups)
        {
            group.Held.Clear();
            group.Suspended = -1;
            group.Swallowed.Clear();
        }
    }

    /// <summary>
    /// A physical key went down. Returns what the hook must do BEFORE it lets
    /// the event through; an empty list means "pass it through, change
    /// nothing".
    /// </summary>
    public IReadOnlyList<SnapTapAction> KeyDown(int virtualKey)
    {
        var (group, owns) = Find(virtualKey);
        if (group is null || !owns)
            return [];

        if (group.IsHeld(virtualKey))
            return [];                       // auto-repeat: nothing new to do

        var others = group.Held.Where(k => k != virtualKey).ToList();
        group.Held.Add(virtualKey);

        if (others.Count == 0)
            return [];

        if (!_lastKeyWins)
        {
            // First key wins (classic): the key already held keeps control and
            // this press never reaches the game. It is remembered so that
            // letting the held key go hands control over instead of leaving
            // the player with nothing.
            group.Swallowed.Add(virtualKey);
            return [new SnapTapAction(SnapTapActionKind.Swallow, virtualKey)];
        }

        // Last key wins: the newest key carries, so the one that had control
        // is released in-game. It stays in Held — the player is still holding
        // it, which is what lets it come back on the way up.
        int previous = others[^1];
        group.Suspended = previous;
        return [new SnapTapAction(SnapTapActionKind.Release, previous)];
    }

    /// <summary>
    /// A physical key came up. Returns what the hook must do in addition to
    /// passing the key-up through, which always happens.
    /// </summary>
    public IReadOnlyList<SnapTapAction> KeyUp(int virtualKey)
    {
        var (group, owns) = Find(virtualKey);
        if (group is null || !owns)
            return [];

        group.Held.Remove(virtualKey);
        group.Swallowed.Remove(virtualKey);

        if (!_lastKeyWins)
            return HandOverOnRelease(group);

        // The key we told the game to drop is being let go for real: the game
        // is already right about it and there is nothing to restore.
        if (group.Suspended == virtualKey)
        {
            group.Suspended = -1;
            return [];
        }

        // Releasing the newest key hands the input back to a key that is still
        // held — SnapKey's "sticky keys". Skipped when the player let the
        // suspended key go themselves in the meantime.
        if (group.Suspended >= 0 && group.IsHeld(group.Suspended))
        {
            int resume = group.Suspended;
            group.Suspended = -1;
            return [new SnapTapAction(SnapTapActionKind.Press, resume)];
        }

        return [];
    }

    /// <summary>
    /// First-key-wins hand-over: on letting the controlling key go, the key
    /// that was swallowed while it was held takes over.
    /// </summary>
    private static IReadOnlyList<SnapTapAction> HandOverOnRelease(Group group)
    {
        if (group.Swallowed.Count == 0)
            return [];

        foreach (int candidate in group.Held)
        {
            if (!group.Swallowed.Remove(candidate))
                continue;

            return [new SnapTapAction(SnapTapActionKind.Press, candidate)];
        }

        return [];
    }

    private (Group? Group, bool Owns) Find(int virtualKey)
    {
        foreach (var group in _groups)
        {
            if (group.Owns(virtualKey))
                return (group, true);
        }
        return (null, false);
    }
}
