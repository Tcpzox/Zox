using System.Windows;
using Wpf.Ui.Controls;
using Zox.Core.Injection;

namespace Zox.App.Windows;

/// <summary>
/// Read-only pre-inject diff preview. The caller computes the report with
/// <see cref="InjectionService.InspectDiff"/> (via InjectionHost.DiffAsync);
/// ShowDialog returning true means the user chose "Inject selected".
/// </summary>
public partial class PreviewDialog : FluentWindow
{
    public PreviewDialog()
    {
        InitializeComponent();
    }

    public void SetReport(InjectionDiffReport report)
    {
        SummaryText.Text = report.Message is { Length: > 0 } message
            ? message
            : $"{report.Summary}. Preview only - nothing written yet.";
        DiffGrid.ItemsSource = report.Rows;
        InjectButton.IsEnabled = report.Attached && report.Ready > 0;
        InjectButton.Content = report.Ready > 0
            ? $"Inject selected ({report.Ready})"
            : "Inject selected";
    }

    private void OnInject(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
