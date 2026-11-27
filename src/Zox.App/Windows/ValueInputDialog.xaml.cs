using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using Wpf.Ui.Controls;

namespace Zox.App.Windows;

/// <summary>
/// Simple dialog for prompting the user to enter a value when adding a flag.
/// Used by the Offset Table page when the user double-clicks or clicks Add.
/// </summary>
public partial class ValueInputDialog : FluentWindow, INotifyPropertyChanged
{
    public ValueInputDialog(string flagName, string typeLabel, string defaultValue)
    {
        InitializeComponent();
        DataContext = this;
        FlagName = flagName;
        TypeLabel = typeLabel;
        Value = defaultValue;

        // Initialize button state
        OkButton.IsEnabled = CanOk;

        // Allow Enter to accept, Escape to cancel
        PreviewKeyDown += OnPreviewKeyDown;
    }

    public string FlagName { get; }
    public string TypeLabel { get; }

    private string _value = "";
    public string Value
    {
        get => _value;
        set
        {
            if (_value != value)
            {
                _value = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanOk));
                OkButton.IsEnabled = CanOk;
            }
        }
    }

    public bool CanOk => !string.IsNullOrWhiteSpace(Value);

    public event PropertyChangedEventHandler? PropertyChanged;

    protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (CanOk)
                DialogResult = true;
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            DialogResult = false;
            e.Handled = true;
        }
    }

    private void OnOkClick(object sender, RoutedEventArgs e)
    {
        if (CanOk)
            DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}