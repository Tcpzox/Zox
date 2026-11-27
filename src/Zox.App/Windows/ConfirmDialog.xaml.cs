using System.Windows;
using Wpf.Ui.Controls;

namespace Zox.App.Windows;

/// <summary>
/// The app's own yes/no dialog, replacing <see cref="MessageBox.Show"/>.
///
/// Every "are you sure?" in Zox used to call MessageBox, which renders as a
/// stock Win32 popup — its own chrome, its own title bar, YES/NO in the system
/// font, and a body that ignores the app's dark theme entirely. Inside a Mica
/// window it looks like a different program. This is the same FluentWindow the
/// paste box uses, on the same brushes and radii, so a destructive confirmation
/// looks like part of the app that asked it.
///
/// The one API worth knowing is <see cref="Ask"/>: pass any element and it
/// finds the owning window itself, which is what every call site wants.
/// </summary>
public partial class ConfirmDialog : FluentWindow
{
    /// <summary>
    /// How much is at stake. Drives the glyph, the OK button's colour and its
    /// label — three signals that a person scanning the dialog actually
    /// registers before they read the sentence.
    /// </summary>
    public enum Danger
    {
        /// <summary>Nothing is lost if you get this wrong.</summary>
        None,

        /// <summary>Work is replaced but recoverable / expected.</summary>
        Warning,

        /// <summary>Unrecoverable. The OK button is red and says "Delete".</summary>
        Destructive,
    }

    /// <summary>Ask a yes/no question, themed, over <paramref name="context"/>.</summary>
    public static bool Ask(DependencyObject context, string message, string title,
        Danger danger = Danger.Warning)
    {
        var owner = Window.GetWindow(context);

        var dialog = new ConfirmDialog
        {
            Body = message,
            Heading = title,
            DangerLevel = danger,
        };

        if (owner is not null && !owner.IsLoaded)
        {
            // ShowDialog without an owner centres on the screen, which during
            // page transitions can put the question behind the shell.
            owner = null;
        }

        if (owner is not null)
        {
            dialog.Owner = owner;
        }

        return dialog.ShowDialog() == true;
    }

    private Danger DangerLevel
    {
        get => _danger;
        set
        {
            _danger = value;
            Apply();
        }
    }

    private Danger _danger = Danger.Warning;

    public ConfirmDialog()
    {
        InitializeComponent();
        Apply();
    }

    private void Apply()
    {
        switch (_danger)
        {
            case Danger.Destructive:
                IconGlyph.Symbol = SymbolRegular.Warning24;
                IconGlyph.Foreground = (System.Windows.Media.Brush)FindResource(
                    "SystemFillColorCriticalBrush");
                ConfirmButton.Appearance = ControlAppearance.Danger;
                ConfirmButton.Content = "Delete";
                break;

            case Danger.Warning:
                IconGlyph.Symbol = SymbolRegular.Warning24;
                IconGlyph.Foreground = (System.Windows.Media.Brush)FindResource(
                    "ZoxAccentLightBrush");
                ConfirmButton.Appearance = ControlAppearance.Primary;
                ConfirmButton.Content = "Continue";
                break;

            default:
                IconGlyph.Symbol = SymbolRegular.Info24;
                IconGlyph.Foreground = (System.Windows.Media.Brush)FindResource(
                    "TextFillColorSecondaryBrush");
                ConfirmButton.Appearance = ControlAppearance.Primary;
                ConfirmButton.Content = "Continue";
                break;
        }

        // Set the window Title too: the OS taskbar entry and any accessibility
        // tooling read that, not the body text.
        Title = Heading;
    }

    /// <summary>The question's short title.</summary>
    public string Heading
    {
        get => HeadingText.Text;
        set
        {
            HeadingText.Text = value;
            Title = value;
        }
    }

    /// <summary>The sentence the question actually asks.</summary>
    public string Body
    {
        get => BodyText.Text;
        set => BodyText.Text = value;
    }

    private void OnConfirm(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}