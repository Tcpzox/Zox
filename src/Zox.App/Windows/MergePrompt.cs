using System.Windows;
using Zox.Core.Flags;

namespace Zox.App.Windows;

/// <summary>
/// The "some of these flags already exist" question, asked by every merge path
/// (file merge, paste merge, preset merge, pack merge).
///
/// Merging used to overwrite a same-named flag's value without saying so, so a
/// pasted list could silently replace a value the user had tuned. New flags are
/// still added either way; this asks only about the names whose value would
/// actually change, and offers Overwrite / Keep existing / Cancel.
/// </summary>
internal static class MergePrompt
{
    /// <summary>
    /// Ask whether colliding values may be overwritten.
    /// Returns false when the merge should not happen at all (Cancel).
    /// </summary>
    public static bool Confirm(
        DependencyObject context,
        FlagStore store,
        IReadOnlyList<FlagEntry> incoming,
        out bool overwrite,
        out IReadOnlyList<FlagEntry> conflicts)
    {
        overwrite = true;
        conflicts = store.MergeConflicts(incoming);

        if (conflicts.Count == 0)
            return true;                       // nothing to lose — no question

        // Three names plus a count is enough to recognise the list without
        // turning the dialog into a wall of flag names.
        string names = string.Join(", ", conflicts.Take(3).Select(f => f.Name));
        if (conflicts.Count > 3)
            names += $", and {conflicts.Count - 3} more";

        var choice = ConfirmDialog.AskOverride(context,
            $"{conflicts.Count} of these flag(s) are already in your list with a " +
            $"different value:{Environment.NewLine}{Environment.NewLine}{names}" +
            $"{Environment.NewLine}{Environment.NewLine}" +
            "Overwrite them with the incoming values? New flags are added either way.",
            "Flags already exist");

        overwrite = choice == ConfirmDialog.MergeChoice.Overwrite;
        return choice != ConfirmDialog.MergeChoice.Cancel;
    }

    /// <summary>Status-line suffix for a merge that kept the existing values.</summary>
    public static string DescribeKept(bool overwrite, IReadOnlyList<FlagEntry> conflicts) =>
        overwrite || conflicts.Count == 0
            ? ""
            : $" Kept the existing value of {conflicts.Count} flag(s).";
}
