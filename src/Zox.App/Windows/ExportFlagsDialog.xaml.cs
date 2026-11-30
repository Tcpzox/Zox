using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;
using Zox.Core.Flags;

namespace Zox.App.Windows;

/// <summary>
/// Ask which part of the list to export, with live counts per choice.
///
/// Counts are filled in by the caller (the flag page knows its list) so the
/// dialog never shows a number that disagrees with the table it came from.
/// The "working" hint exists because <see cref="FlagEntry.Status"/> is
/// transient: exporting before any injection run yields an empty "passed"
/// file — the honest answer, but one worth saying in words before the file
/// dialog opens rather than after.
/// </summary>
public partial class ExportFlagsDialog : FluentWindow
{
    /// <summary>What the user asked for. Meaningless unless
    /// <see cref="ShowDialog"/> returned true.</summary>
    public FlagExportKind Kind { get; private set; } = FlagExportKind.Full;

    /// <summary>Which of the two file shapes to write.</summary>
    public FlagExportFormat Format { get; private set; } = FlagExportFormat.TypedList;

    public ExportFlagsDialog()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Fill the three count lines from the list about to be exported.
    /// Called by the flag page before <c>ShowDialog</c>.
    /// </summary>
    public void SetCounts(int full, int working, int notInjected)
    {
        FullCount.Text = full == 1 ? "1 flag." : $"{full} flags.";
        WorkingCount.Text = working == 1
            ? "1 flag Zox confirmed writing."
            : $"{working} flags Zox confirmed writing.";
        NotInjectedCount.Text = notInjected == 1
            ? "1 flag — failed, reverted, or not attempted."
            : $"{notInjected} flags — failed, reverted, or not attempted.";

        // Say the empty-"working" thing in words rather than letting the file
        // that comes out of it be the first notice.
        if (working == 0 && full > 0)
        {
            HintLine.Text = "Nothing is confirmed working yet — inject first if you " +
                            "wanted the passed set. Full list and failed set are unaffected.";
            HintLine.Visibility = Visibility.Visible;
        }
    }

    private void OnExport(object sender, RoutedEventArgs e)
    {
        Kind = WorkingRadio.IsChecked == true ? FlagExportKind.Working
             : NotInjectedRadio.IsChecked == true ? FlagExportKind.NotInjected
             : FlagExportKind.Full;

        Format = NameValueRadio.IsChecked == true
            ? FlagExportFormat.NameValue
            : FlagExportFormat.TypedList;

        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
