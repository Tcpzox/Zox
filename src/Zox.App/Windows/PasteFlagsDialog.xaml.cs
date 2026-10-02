using System.ComponentModel;
using System.Windows;

namespace Zox.App.Windows;

/// <summary>Minimal paste-JSON dialog. Deliberately plain WPF: it has no
/// dependency on any resource dictionary, so it cannot fail to open because
/// of a missing theme key.</summary>
public partial class PasteFlagsDialog : Window, INotifyPropertyChanged
{
    private string _text = """{"FFlagDebugDisplayFPS": "true", "DFIntTaskSchedulerTargetFps": "60"}""";

    public PasteFlagsDialog()
    {
        InitializeComponent();
        DataContext = this;
    }

    public string Text
    {
        get => _text;
        set
        {
            _text = value;
            PropertyChanged?.Invoke(this,
                new PropertyChangedEventArgs(nameof(Text)));
        }
    }

    public bool Merge => MergeCheck.IsChecked == true;

    private void OnApply(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}