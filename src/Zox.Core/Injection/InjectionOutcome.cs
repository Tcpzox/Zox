using Zox.Core.Flags;

namespace Zox.Core.Injection;

/// <summary>
/// Turns a finished inject into the one line the status bar shows.
///
/// It used to be <c>"{n} attempted · {k} OK"</c> and nothing else, which is
/// how an affected machine reported "328 attempted · 0 OK" over and over with
/// no clue whether that meant no offsets, no rights, or Roblox fighting back.
/// Four different failures produced the same sentence.
///
/// Now the sentence carries the reason, and the advice follows the dominant
/// one, because each reason has exactly one useful next step.
/// </summary>
public static class InjectionOutcome
{
    /// <summary>Counts per status, in the order the advice prefers them.</summary>
    public static IReadOnlyDictionary<FlagStatus, int> Counts(
        IReadOnlyList<FlagEntry> targets)
    {
        var counts = new Dictionary<FlagStatus, int>();
        foreach (var flag in targets)
        {
            counts[flag.Status] = counts.GetValueOrDefault(flag.Status) + 1;
        }
        return counts;
    }

    /// <summary>
    /// "12 attempted · 3 OK — 9 no offset: the offset table is missing or
    /// stale. Press Update Offsets, then inject again."
    /// </summary>
    /// <param name="attempted">Flags the engine actually processed.</param>
    /// <param name="tableVersion">Build the loaded offset table is for, when
    /// known — a mismatch is the single most common reason nothing lands.</param>
    /// <param name="clientVersion">Build actually installed, when known.</param>
    public static string Describe(
        IReadOnlyList<FlagEntry> targets,
        int attempted,
        string? tableVersion = null,
        string? clientVersion = null)
    {
        int ok = targets.Count(f => f.Status == FlagStatus.Ok);
        string head = $"{attempted} attempted · {ok} OK";

        if (targets.Count == 0)
            return head;

        var reasons = new List<string>();
        int noOffset = Count(targets, FlagStatus.NoOffset);
        int unsafeCount = Count(targets, FlagStatus.Unsafe);
        int rejected = Count(targets, FlagStatus.Rejected);
        int reverted = Count(targets, FlagStatus.Reverted);
        int skipped = Count(targets, FlagStatus.Skipped);

        Add(reasons, noOffset, "no offset");
        Add(reasons, unsafeCount, "unsafe address");
        Add(reasons, rejected, "write refused");
        Add(reasons, reverted, "changed back");
        Add(reasons, skipped, "blacklisted");

        if (reasons.Count == 0)
            return head;

        string line = $"{head} — {string.Join(", ", reasons)}.";

        // The reason that owns the most flags decides what to tell the user.
        // Ordered by count so a mixed run names the one worth acting on.
        if (noOffset >= unsafeCount && noOffset >= rejected && noOffset >= reverted
            && noOffset > 0)
        {
            line += " " + OffsetsAdvice(tableVersion, clientVersion);
        }
        else if (unsafeCount >= rejected && unsafeCount >= reverted && unsafeCount > 0)
        {
            line += " The bytes at those addresses are not this kind of value — " +
                    "the offset table does not match this Roblox build. " +
                    OffsetsAdvice(tableVersion, clientVersion);
        }
        else if (rejected > 0 && rejected >= reverted)
        {
            line += " Windows refused the writes — close Roblox, start Zox as " +
                    "administrator, and inject again.";
        }
        else if (reverted > 0)
        {
            line += " Roblox overwrote them immediately. Injection is working; " +
                    "this build simply resets those flags — try the Re-assert switches.";
        }

        return line;
    }

    /// <summary>The one line that matters when the table is the problem.</summary>
    private static string OffsetsAdvice(string? tableVersion, string? clientVersion)
    {
        string table = tableVersion ?? "";
        string client = clientVersion ?? "";

        if (table.Length == 0)
            return "The offset table is empty — press Update Offsets, then inject again.";

        if (client.Length > 0
            && !string.Equals(table, client, StringComparison.OrdinalIgnoreCase))
        {
            return $"The table is for {table} and your client is {client} — " +
                   "press Update Offsets, then inject again.";
        }

        return $"The table ({table}) is stale for this build — press Update Offsets, " +
               "then inject again.";
    }

    private static int Count(IReadOnlyList<FlagEntry> targets, FlagStatus status)
    {
        int n = 0;
        foreach (var flag in targets)
        {
            if (flag.Status == status)
                n++;
        }
        return n;
    }

    private static void Add(List<string> reasons, int count, string word)
    {
        if (count > 0)
            reasons.Add($"{count} {word}");
    }
}
