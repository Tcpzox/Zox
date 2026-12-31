using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;
using Zox.Core.Multi;

namespace Zox.App.Windows;

/// <summary>Bulk paste: one cookie per line, parsed live with a count before import.</summary>
public partial class MultiImportDialog : FluentWindow
{
    public List<string> Cookies { get; private set; } = [];

    public MultiImportDialog()
    {
        InitializeComponent();
        Loaded += (_, _) => InputBox.Focus();
    }

    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        Cookies = MultiAccountParser.ParseLines(InputBox.Text, out int rejected);
        ImportButton.IsEnabled = Cookies.Count > 0;
        if (string.IsNullOrWhiteSpace(InputBox.Text))
        {
            PreviewText.Text = "Paste cookies above.";
            return;
        }
        string text = Cookies.Count == 1
            ? "1 cookie ready to import."
            : $"{Cookies.Count} cookies ready to import.";
        if (rejected > 0)
            text += $" {rejected} line{(rejected == 1 ? "" : "s")} skipped (not a cookie).";
        PreviewText.Text = text;
    }

    private void OnImport(object sender, RoutedEventArgs e)
    {
        if (Cookies.Count == 0)
            return;
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
