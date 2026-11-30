using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Zox.Core.Flags;
using Wpf.Ui.Controls;

namespace Zox.App.Windows;

/// <summary>
/// The manual "add one flag" path.
///
/// The list could already be built by importing a file or pasting JSON, but
/// there was no way to type a single flag — which is what you do when a
/// someone gives you one name over voice, or you are chasing one specific
/// engine switch. The dialog validates the prefix up front because a name
/// without one has no offset and no type, so accepting it would only produce
/// a row that can never be injected.
/// </summary>
public partial class AddFlagDialog : FluentWindow
{
    public AddFlagDialog()
    {
        InitializeComponent();

        PreviewKeyDown += OnPreviewKeyDown;
        Loaded += (_, _) => NameBox.Focus();
        UpdateValidation();
    }

    /// <summary>The trimmed name the user confirmed.</summary>
    public string FlagName => NameBox.Text.Trim();

    /// <summary>The trimmed value the user confirmed.</summary>
    public string FlagValue => ValueBox.Text.Trim();

    /// <summary>Type derived from the name's prefix.</summary>
    public string FlagType => FlagTypes.InferTypeForName(FlagName, FlagValue);

    private bool CanAdd =>
        FlagTypes.IsKnownFlagName(FlagName) && FlagValue.Length > 0;

    private void OnFieldChanged(object sender, TextChangedEventArgs e) => UpdateValidation();

    private void UpdateValidation()
    {
        string name = FlagName;
        string value = ValueBox.Text.Trim();

        bool nameEmpty = name.Length == 0;
        bool known = FlagTypes.IsKnownFlagName(name);

        if (nameEmpty)
        {
            NameHint.Text = "Example: FFlagDebugDisplayFPS";
            NameHint.Foreground = (System.Windows.Media.Brush)FindResource(
                "TextFillColorSecondaryBrush");
        }
        else if (!known)
        {
            NameHint.Text = "No known prefix — use FFlag/DFFlag/SFFlag, FInt/DFInt/SFInt, " +
                            "FFloat/DFFloat/SFFloat, FString/DFString/SFString or " +
                            "FLog/DFLog/SFLog.";
            NameHint.Foreground = StatusPaletteBrushes.Failure;
        }
        else
        {
            NameHint.Text = $"Type: {FlagTypes.TypeForName(name)}";
            NameHint.Foreground = (System.Windows.Media.Brush)FindResource(
                "TextFillColorSecondaryBrush");
        }

        TypeHint.Text = known && value.Length > 0
            ? $"Will be written as {FlagTypes.InferTypeForName(name, value)}."
            : "The type follows the name's prefix.";

        AddButton.IsEnabled = CanAdd;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (CanAdd)
                DialogResult = true;
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            DialogResult = false;
            e.Handled = true;
        }
    }

    private void OnAddClick(object sender, RoutedEventArgs e)
    {
        if (CanAdd)
            DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) =>
        DialogResult = false;
}

/// <summary>
/// The dialog's one failure colour. Read from the theme so the error line, the
/// table's Rejected chip and every other error tone are the same red; the
/// literal here used to be a private GitHub red that matched none of them.
/// </summary>
internal static class StatusPaletteBrushes
{
    public static readonly System.Windows.Media.Brush Failure =
        (System.Windows.Application.Current?.TryFindResource("StatusErrorBrush")
            as System.Windows.Media.Brush)
        ?? Frozen("#FF6B6B");

    private static System.Windows.Media.Brush Frozen(string hex)
    {
        var brush = new System.Windows.Media.SolidColorBrush(
            (System.Windows.Media.Color)
            System.Windows.Media.ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
