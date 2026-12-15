using Zox.Core.Flags;

namespace Zox.Core.Community;

/// <summary>What one Replace or Merge did to the user's flag list.</summary>
public sealed record CommunityApplyResult(
    int Added,
    int Overwritten,
    int Kept,
    int Total)
{
    /// <summary>Status-line sentence, e.g. "Merge: added 3, overwritten 1, kept 2."</summary>
    public string Describe(CommunityApplyMode mode)
    {
        string verb = mode == CommunityApplyMode.Replace ? "Replaced list" : "Merged";
        if (mode == CommunityApplyMode.Replace)
            return $"Replaced list with {Total} flag(s).";
        return $"{verb}: added {Added}, overwritten {Overwritten}, kept {Kept}.";
    }
}

public enum CommunityApplyMode
{
    Replace,
    Merge,
}

/// <summary>
/// Applies a board post to the user's list (docs/community-board.md section 8).
///
/// Replace makes the list exactly the post's flags. Merge adds new flags and,
/// when <c>overwriteExisting</c> is true, updates conflicting values; false
/// keeps the existing value. The caller saves the store and decides the
/// overwrite answer from <see cref="FlagStore.MergeConflicts"/> (the same
/// prompt preset merge uses).
///
/// These functions do not save: a failed disk save must be reported by the
/// page, not hidden here.
/// </summary>
public static class CommunityApply
{
    /// <summary>First occurrence wins on a repeated name (case-insensitive).</summary>
    public static List<FlagEntry> Dedupe(IEnumerable<FlagEntry> incoming)
    {
        var list = new List<FlagEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in incoming ?? [])
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Name))
                continue;
            if (!seen.Add(entry.Name.Trim()))
                continue;
            list.Add(entry);
        }

        return list;
    }

    /// <summary>Replace the whole flag list with the post's flags.</summary>
    public static CommunityApplyResult Replace(FlagStore store, IEnumerable<FlagEntry> incoming)
    {
        ArgumentNullException.ThrowIfNull(store);

        var unique = Dedupe(incoming);
        store.Import(unique);
        return new CommunityApplyResult(unique.Count, 0, 0, unique.Count);
    }

    /// <summary>
    /// Merge the post's flags into the list. New names are always added.
    /// <paramref name="overwriteExisting"/> true updates conflicting values
    /// (Overwrite); false keeps the existing value (Keep existing).
    /// </summary>
    public static CommunityApplyResult Merge(
        FlagStore store,
        IEnumerable<FlagEntry> incoming,
        bool overwriteExisting)
    {
        ArgumentNullException.ThrowIfNull(store);

        var unique = Dedupe(incoming);

        int added = 0;
        foreach (var entry in unique)
        {
            bool exists = store.Flags.Any(f =>
                string.Equals(f.Name, entry.Name, StringComparison.OrdinalIgnoreCase));
            if (!exists)
                added++;
        }

        int conflicts = store.MergeConflicts(unique).Count;
        store.Merge(unique, overwriteExisting);

        int overwritten = overwriteExisting ? conflicts : 0;
        int kept = overwriteExisting ? 0 : conflicts;
        return new CommunityApplyResult(added, overwritten, kept, unique.Count);
    }
}
