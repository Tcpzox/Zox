namespace Zox.Core.Flags;

/// <summary>
/// Splits one flag list into fixed-size parts so a crashing configuration can
/// be narrowed down by injecting a batch at a time.
///
/// This is deliberately pure: it returns views of the caller's entries in their
/// existing order and changes nothing. The page decides which entries go in
/// (blacklisted ones are left out — they are never written, so they cannot be
/// the cause) and keeps the verdicts separately, by flag name, so the marks
/// survive a different part size or a re-ordered list.
/// </summary>
public static class ListFix
{
    /// <summary>Part size used the first time the page opens.</summary>
    public const int DefaultFlagsPerPart = 10;

    /// <summary>A part of zero would never advance; one flag is the floor.</summary>
    public const int MinFlagsPerPart = 1;

    /// <summary>Coerce whatever a number box produced into a usable part size.</summary>
    public static int NormalizeFlagsPerPart(int requested) =>
        Math.Max(MinFlagsPerPart, requested);

    /// <summary>How many parts a list of this size makes. Empty list → zero.</summary>
    public static int PartCount(int flagCount, int flagsPerPart)
    {
        if (flagCount <= 0)
            return 0;

        int size = NormalizeFlagsPerPart(flagsPerPart);
        return (flagCount + size - 1) / size;
    }

    /// <summary>
    /// Slice the list into consecutive parts of at most <paramref name="flagsPerPart"/>.
    /// The last part holds the remainder, so no flag is dropped and none appears
    /// in two parts.
    /// </summary>
    public static List<List<T>> Split<T>(
        IReadOnlyList<T> entries, int flagsPerPart)
    {
        int size = NormalizeFlagsPerPart(flagsPerPart);
        var parts = new List<List<T>>();

        for (int start = 0; start < entries.Count; start += size)
        {
            int count = Math.Min(size, entries.Count - start);
            var part = new List<T>(count);
            for (int i = 0; i < count; i++)
                part.Add(entries[start + i]);
            parts.Add(part);
        }

        return parts;
    }

    /// <summary>
    /// The 1-based, inclusive flag range a part covers, for "Flags 11–20 of 46".
    /// <paramref name="partIndex"/> is zero-based; an out-of-range index yields
    /// an empty range rather than a number that cannot exist.
    /// </summary>
    public static (int First, int Last) Range(
        int partIndex, int flagCount, int flagsPerPart)
    {
        if (partIndex < 0 || flagCount <= 0
            || partIndex >= PartCount(flagCount, flagsPerPart))
            return (0, 0);

        int size = NormalizeFlagsPerPart(flagsPerPart);
        int first = partIndex * size + 1;
        return (first, Math.Min(flagCount, first + size - 1));
    }
}
