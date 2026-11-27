using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;
using Zox.Core.Flags;

namespace Zox.App.Windows;

/// <summary>
/// The paste-JSON dialog (reference/DESIGN.md "Window P").
///
/// It used to be a bare <see cref="Window"/> with hand-picked hex colours and
/// no preview: Apply ran a strict parse and answered "that didn't parse as a
/// flag list" to any list that was missing a brace, carried a trailing comma,
/// or used single quotes — all of which are what flag lists actually look like
/// once they have been through a config file or a chat window.
///
/// Now the same repair pass that Import and Merge use
/// (<see cref="FlagsImporter.ParseWithReport"/>) runs as you type, and the
/// result is shown before you commit to anything: how many flags were read,
/// and exactly what had to be fixed to read them.
/// </summary>
public partial class PasteFlagsDialog : FluentWindow
{
    /// <summary>Sample content, so the window is never an empty box.</summary>
    private const string Sample =
        """
        {
          "FFlagDebugDisplayFPS": "true",
          "DFIntTaskSchedulerTargetFps": "60"
        }
        """;

    /// <summary>Bumped on every keystroke; the parse result from an older
    /// bump is dropped rather than allowed to overwrite a newer one.</summary>
    private int _parseGeneration;

    public PasteFlagsDialog()
    {
        InitializeComponent();
        InputBox.Text = Sample;
    }

    /// <summary>The pasted JSON, as typed.</summary>
    public string Text
    {
        get => InputBox.Text;
        set => InputBox.Text = value;
    }

    /// <summary>True to add/update instead of replacing the whole list.</summary>
    public bool Merge => MergeCheck.IsChecked == true;

    // ------------------------------------------------------------ preview

    /// <summary>
    /// Reparse on a short delay and show what Apply is about to do.
    ///
    /// The delay is not polish: a 20,000-flag paste is a megabyte of text and
    /// parsing it on every keystroke would make the box feel stuck. One parse
    /// per pause, off the UI thread, with stale results dropped.
    ///
    /// The threading here is deliberate and was wrong once already: the text is
    /// snapshotted on the UI thread, the parse runs on a pool thread, and the
    /// result is hopped back through the DISPATCHER EXPLICITLY. Both halves of
    /// that are load-bearing — reading InputBox.Text from the pool throws
    /// "a different thread owns it", and resuming after an await does NOT
    /// return to the UI thread unless there is a SynchronizationContext to
    /// capture, which there is not everywhere these controls are hosted (the
    /// off-screen capture harness found exactly that).
    /// </summary>
    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        int generation = ++_parseGeneration;

        // snapshot on the UI thread — never re-read the control off-thread
        string text = InputBox.Text;
        ApplyButton.IsEnabled = !string.IsNullOrWhiteSpace(text);

        if (string.IsNullOrWhiteSpace(text))
        {
            PreviewText.Text = "";
            FixText.Visibility = Visibility.Collapsed;
            return;
        }

        var box = InputBox;
        box.Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            new Action(async () =>
            {
                var report = await Task.Run(
                    () => FlagsImporter.ParseWithReport(text));

                // a newer keystroke already started its own parse
                if (generation != _parseGeneration)
                    return;// fire-and-forget ON PURPOSE: the preview is cosmetic and the lambda is
                    // already generation-guarded, so there is nothing to await it
                    // for and nothing to report if the window has since closed.
                    _ = box.Dispatcher.InvokeAsync(() =>
                    {
                    // re-check: time passed between the parse and this hop
                    if (generation != _parseGeneration)
                        return;

                    int count = report.Entries.Count;
                    PreviewText.Text = count == 0
                        ? "No flags found yet."
                        : $"{count:N0} flag{(count == 1 ? "" : "s")} ready.";
                    PreviewIcon.Foreground = count == 0
                        ? (System.Windows.Media.Brush)FindResource(
                            "TextFillColorSecondaryBrush")
                        : (System.Windows.Media.Brush)FindResource(
                            "ZoxAccentLightBrush");

                    if (report.Fixes.Count > 0)
                    {
                        FixText.Text = "Auto-fixed: " +
                                       string.Join("; ", report.Fixes) + ".";
                        FixText.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        FixText.Text = "";
                        FixText.Visibility = Visibility.Collapsed;
                    }
                });
            }));
    }

    // ------------------------------------------------------------ actions

    private void OnApply(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(InputBox.Text))
            return;

        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}