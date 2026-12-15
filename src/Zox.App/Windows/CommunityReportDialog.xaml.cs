using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;
using Zox.Core.Community;

namespace Zox.App.Windows;

/// <summary>Why a post is being reported, plus optional details (max 500 chars).</summary>
public partial class CommunityReportDialog : FluentWindow
{
    public string Reason { get; private set; } = "";
    public string Text { get; private set; } = "";

    public CommunityReportDialog()
    {
        InitializeComponent();
        foreach (var reason in CommunityReportReasons.All)
        {
            ReasonCombo.Items.Add(new ComboBoxItem
            {
                Content = reason.Label,
                Tag = reason.Id,
            });
        }
        ReasonCombo.SelectedIndex = 0;
    }

    private void OnSend(object sender, RoutedEventArgs e)
    {
        string reason = (ReasonCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        string text = DetailBox.Text.Trim();

        string? error = CommunityRules.ReportError(reason, text);
        if (error is not null)
        {
            ErrorText.Text = error;
            return;
        }

        Reason = reason;
        Text = text;
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
