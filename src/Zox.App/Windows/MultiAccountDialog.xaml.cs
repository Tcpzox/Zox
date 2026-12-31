using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;
using Zox.Core.Multi;

namespace Zox.App.Windows;

/// <summary>
/// Add or edit a saved Roblox account. Add mode validates the cookie against
/// users.roblox.com so the list gets a real username instead of a guess; edit
/// mode keeps the stored cookie unless a new one is pasted.
/// </summary>
public partial class MultiAccountDialog : FluentWindow
{
    private readonly MultiAccount? _existing;
    private readonly RobloxTicketClient _tickets = new();
    private bool _busy;

    public MultiAccount? ResultAccount { get; private set; }

    public MultiAccountDialog()
    {
        InitializeComponent();
        ApplyButton.IsEnabled = false;
        Loaded += (_, _) => CookieBox.Focus();
    }

    public MultiAccountDialog(MultiAccount existing) : this()
    {
        _existing = existing;
        Title = "Edit account";
        Bar.Title = "Edit account";
        HeadingText.Text = "Edit " + existing.Label;
        SubtitleText.Text = "Change the alias, or paste a fresh cookie if the session expired.";
        CookieBox.Text = "";
        CookieBox.ToolTip = "Leave empty to keep the saved cookie";
        AliasBox.Text = existing.Alias;
        HintText.Text = "The saved cookie stays as it is unless you paste a new one here.";
        ApplyButton.Content = "Save";
        ApplyButton.IsEnabled = true;
        StatusText.Text = existing.Username.Length > 0
            ? $"Signed in as @{existing.Username}" + (existing.UserId > 0 ? $" · id {existing.UserId}" : "")
            : "Username not checked yet.";
        Loaded += (_, _) => AliasBox.Focus();
    }

    private void OnCookieChanged(object sender, TextChangedEventArgs e)
    {
        if (_busy)
            return;
        string raw = CookieBox.Text.Trim();
        string clean = MultiAccountParser.SanitizeCookie(raw);
        if (_existing is null)
        {
            ApplyButton.IsEnabled = clean.Length > 0;
            StatusText.Text = raw.Length == 0
                ? ""
                : clean.Length == 0
                    ? "That does not look like a Roblox cookie yet."
                    : "Cookie looks valid — Add account will check it with Roblox.";
        }
        else
        {
            ApplyButton.IsEnabled = true;
            if (raw.Length > 0)
                StatusText.Text = clean.Length == 0
                    ? "That does not look like a Roblox cookie yet."
                    : "New cookie will be checked when you save.";
        }
    }

    private async void OnApply(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        string pasted = CookieBox.Text;
        string cookie = MultiAccountParser.SanitizeCookie(pasted);

        if (_existing is null)
        {
            if (cookie.Length == 0)
            {
                StatusText.Text = "Paste a valid .ROBLOSECURITY cookie first.";
                return;
            }
        }
        else if (!string.IsNullOrWhiteSpace(pasted) && cookie.Length == 0)
        {
            StatusText.Text = "That does not look like a Roblox cookie.";
            return;
        }

        string alias = AliasBox.Text.Trim();

        // Edit with no new cookie is just a rename — no network needed, and it
        // keeps working offline.
        if (_existing is not null && cookie.Length == 0)
        {
            ResultAccount = new MultiAccount
            {
                Id = _existing.Id,
                Alias = alias,
                Username = _existing.Username,
                DisplayName = _existing.DisplayName,
                UserId = _existing.UserId,
                Cookie = _existing.Cookie,
                AddedUtc = _existing.AddedUtc,
            };
            DialogResult = true;
            return;
        }

        string cookieToCheck = cookie;
        SetBusy(true, "Checking the cookie with Roblox…");
        AuthenticatedUser? user;
        try
        {
            user = await _tickets.GetAuthenticatedUserAsync(cookieToCheck);
        }
        catch
        {
            user = null;
        }

        if (user is null)
        {
            SetBusy(false, "Roblox did not accept this cookie. It may be expired, logged out, or the connection failed.");
            return;
        }

        var account = new MultiAccount
        {
            Id = _existing?.Id ?? Guid.NewGuid().ToString("N"),
            Alias = alias,
            Username = user.Name,
            DisplayName = user.DisplayName,
            UserId = user.Id,
            Cookie = cookieToCheck,
            AddedUtc = _existing?.AddedUtc ?? DateTime.UtcNow,
        };
        ResultAccount = account;
        DialogResult = true;
    }

    private void SetBusy(bool busy, string status)
    {
        _busy = busy;
        ApplyButton.IsEnabled = !busy;
        CookieBox.IsEnabled = !busy;
        AliasBox.IsEnabled = !busy;
        StatusText.Text = status;
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        DialogResult = false;
    }
}
