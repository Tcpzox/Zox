using Zox.Core.Flags;

namespace Zox.Core.Offsets;

/// <summary>
/// Name -> offset lookup, port of OffsetManager.resolve / resolve_fuzzy.
///
/// The table is held as an immutable snapshot swapped atomically, so a fetch
/// finishing on a worker thread can never be observed half-applied by the UI.
/// (v3.1 mutated its dict in place and invalidated a lowercase cache
/// separately — that pair of bugs can't happen with a single immutable swap.)
/// </summary>
public sealed class OffsetResolver
{
    /// <summary>Minimum length before the substring step is attempted. Shorter
    /// names match too much to be meaningful — ported from v3.1.</summary>
    private const int MinSubstringLength = 6;

    private sealed class Table
    {
        public static readonly Table Empty = new(
            new Dictionary<string, ulong>(StringComparer.Ordinal),
            new Dictionary<string, ulong>(StringComparer.Ordinal));

        public readonly Dictionary<string, ulong> Exact;
        public readonly Dictionary<string, ulong> Lower;

        public Table(Dictionary<string, ulong> exact,
                     Dictionary<string, ulong> lower)
        {
            Exact = exact;
            Lower = lower;
        }
    }

    private volatile Table _snapshot = Table.Empty;

    public int Count => _snapshot.Exact.Count;

    /// <summary>
    /// Atomically replace the table. Readers keep using the old snapshot until
    /// this returns; both indexes are built up front so no cache can go stale.
    /// </summary>
    public void Replace(IReadOnlyDictionary<string, ulong>? offsets)
    {
        var exact = new Dictionary<string, ulong>(StringComparer.Ordinal);
        var lower = new Dictionary<string, ulong>(StringComparer.Ordinal);

        if (offsets is not null)
        {
            foreach (var (name, value) in offsets)
            {
                exact[name] = value;
                // last writer wins, same as a python dict comprehension
                lower[name.ToLowerInvariant()] = value;
            }
        }
        _snapshot = new Table(exact, lower);
    }

    public void Clear() => Replace(null);

    /// <summary>
    /// A mutable copy of the exact-match table, for callers that want to merge
    /// into it before handing it back to <see cref="Replace"/>.
    /// </summary>
    public Dictionary<string, ulong> Snapshot()
    {
        var table = _snapshot;
        return new Dictionary<string, ulong>(table.Exact, StringComparer.Ordinal);
    }

    /// <summary>
    /// Merge new offsets into the existing table. New entries are added,
    /// existing entries are overwritten. Useful for combining online fetches
    /// with local bundled offsets.
    /// </summary>
    public void Merge(IReadOnlyDictionary<string, ulong>? offsets)
    {
        if (offsets is null || offsets.Count == 0)
            return;

        var merged = Snapshot();
        foreach (var (key, value) in offsets)
        {
            if (value != 0)
            {
                merged[key] = value;
                // Also add the prefix-stripped alias
                merged[FlagTypes.CleanPrefix(key)] = value;
            }
        }
        Replace(merged);
    }

    /// <summary>
    /// Exact lookup, then the prefix-stripped spelling.
    /// Returns null when the flag is unknown — or when the stored offset is 0,
    /// which is never a real flag (0 is the module base, i.e. the PE header).
    /// v3.1 relies on python's falsy-0 for the same thing.
    /// </summary>
    public ulong? Resolve(string flagName)
    {
        if (string.IsNullOrEmpty(flagName))
            return null;
        var table = _snapshot;

        if (table.Exact.TryGetValue(flagName, out ulong v) && v != 0)
            return v;
        if (table.Exact.TryGetValue(FlagTypes.CleanPrefix(flagName), out v) && v != 0)
            return v;
        return null;
    }

    /// <summary>
    /// The rescue ladder. Each step is strictly weaker than the last:
    ///   1. exact (either spelling)
    ///   2. case-insensitive
    ///   3. re-prefixed variants (a bare name matched against FFlag/DFFlag/…)
    ///   4. unique substring match, only when the name is long enough
    ///
    /// Step 4 deduplicates by VALUE, not by key — ported from v3.1's
    /// `hits = {val for ...}`. Two spellings sharing one offset are one hit and
    /// therefore still resolve; two different offsets are ambiguous and refuse.
    /// </summary>
    public ulong? ResolveFuzzy(string flagName)
    {
        if (string.IsNullOrEmpty(flagName))
            return null;

        if (Resolve(flagName) is ulong exact)
            return exact;

        var table = _snapshot;
        string norm = FlagTypes.CleanPrefix(flagName);
        string nl = norm.ToLowerInvariant();

        // 2. case-insensitive
        if (table.Lower.TryGetValue(flagName.ToLowerInvariant(), out ulong v) && v != 0)
            return v;
        if (table.Lower.TryGetValue(nl, out v) && v != 0)
            return v;

        // 3. try every known prefix in front of the bare name
        foreach (string p in FlagTypes.Prefixes)
        {
            string candidate = p + norm;
            if (table.Exact.TryGetValue(candidate, out v) && v != 0)
                return v;
            if (table.Lower.TryGetValue(candidate.ToLowerInvariant(), out v) && v != 0)
                return v;
        }

        // 4. unique substring — rescues renamed/differently-cased flags
        if (nl.Length >= MinSubstringLength)
        {
            var hits = new HashSet<ulong>();
            foreach (var (key, val) in table.Lower)
            {
                if (key.Contains(nl, StringComparison.Ordinal)
                    || nl.Contains(key, StringComparison.Ordinal))
                    hits.Add(val);
            }
            if (hits.Count == 1)
            {
                ulong only = hits.First();
                return only != 0 ? only : null;
            }
        }
        return null;
    }
}