using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Wpf.Ui.Controls;
using Zox.Core.Community;
using Zox.Core.Flags;

namespace Zox.App.Windows;

/// <summary>
/// Post a new list, or edit one of your own (docs/community-board.md section 9).
/// The dialog claims a free username the first time (and saves the secret token
/// to the identity file), validates locally, then lets the server decide.
/// </summary>
public partial class CommunityPostDialog : FluentWindow
{
    private readonly CommunityClient _client;
    private readonly CommunityIdentityStore _identityStore = new();
    private readonly FlagStore _flags = FlagStore.Shared;
    private readonly PresetStore _presets = new();
    private readonly CommunityPost? _editing;
    private readonly HashSet<string> _selectedTags = new(StringComparer.Ordinal);
    private readonly List<Wpf.Ui.Controls.Button> _tagButtons = [];
    private readonly string _postLabel;

    private bool _loading = true;

    /// <summary>The post returned by the board on success.</summary>
    public CommunityPost? Result { get; private set; }

    public CommunityPostDialog(CommunityClient client) : this(client, null)
    {
    }

    public CommunityPostDialog(CommunityClient client, CommunityPost? editing)
    {
        InitializeComponent();
        _client = client;
        _editing = editing;

        if (_editing is not null)
        {
            HeadingText.Text = "Edit post";
            SubtitleText.Text = "Changes keep the votes and uses of this post.";
            Bar.Title = "Edit post";
            Title = "Edit post";
            _postLabel = "Save changes";
            PostButton.Content = _postLabel;

            UsernameBox.Text = _editing.Author;
            UsernameBox.IsEnabled = false;
            TitleBox.Text = _editing.Title;
            DescBox.Text = _editing.Description;
            foreach (string tag in _editing.Tags)
            {
                if (CommunityTags.IsKnown(tag))
                    _selectedTags.Add(tag.Trim().ToLowerInvariant());
            }
            IdentityHint.Text = $"Editing as {_editing.Author}.";
        }
        else
        {
            _postLabel = "Post";
            var saved = _identityStore.Load();
            if (saved is not null)
            {
                UsernameBox.Text = saved.Username;
                IdentityHint.Text = $"Posting as {saved.Username}. Type a new free name to switch.";
            }
            else
            {
                IdentityHint.Text = "Pick a free username. No account or email needed.";
            }
        }

        BuildTagButtons();
        BuildSourceItems();
        UpdateTagStyles();
        UpdatePreview();
        _loading = false;
    }

    // ------------------------------------------------------------ tags

    private void BuildTagButtons()
    {
        foreach (var tag in CommunityTags.All)
        {
            var button = new Wpf.Ui.Controls.Button
            {
                Content = tag.Label,
                Tag = tag.Id,
                Height = 30,
                MinWidth = 64,
                Margin = new Thickness(0, 0, 6, 6),
                Style = (Style)FindResource("ZoxButtonSecondary"),
                ToolTip = tag.Description,
            };
            button.Click += OnTagClick;
            TagChipsPanel.Children.Add(button);
            _tagButtons.Add(button);
        }
    }

    private void OnTagClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not string id)
            return;

        if (_selectedTags.Contains(id))
        {
            _selectedTags.Remove(id);
        }
        else
        {
            if (CommunityTags.IsRisk(id) && _selectedTags.Any(CommunityTags.IsRisk))
            {
                ShowError("Choose one risk tag: illegal or safe.");
                return;
            }
            if (_selectedTags.Count >= CommunityRules.MaxTags)
            {
                ShowError("Choose at most 4 tags.");
                return;
            }
            _selectedTags.Add(id);
        }

        ErrorText.Text = "";
        UpdateTagStyles();
    }

    private void UpdateTagStyles()
    {
        foreach (var button in _tagButtons)
        {
            string id = (string)button.Tag;
            button.Style = (Style)FindResource(
                _selectedTags.Contains(id) ? "ZoxButtonPrimary" : "ZoxButtonSecondary");
        }
        TagsHint.Text = $"{_selectedTags.Count} of {CommunityRules.MaxTags} selected  ·  pick 1–4 tags, at most one risk tag.";
    }

    // ------------------------------------------------------------ source

    private void BuildSourceItems()
    {
        if (_editing is not null)
        {
            SourceCombo.Items.Add(new ComboBoxItem
            {
                Content = $"This post's flags ({_editing.FlagCount} flags)",
                Tag = "post",
            });
        }

        SourceCombo.Items.Add(new ComboBoxItem
        {
            Content = $"My flag list ({_flags.Flags.Count} flags)",
            Tag = "list",
        });

        foreach (string name in _presets.List())
        {
            SourceCombo.Items.Add(new ComboBoxItem
            {
                Content = $"Preset: {name}",
                Tag = "preset:" + name,
            });
        }

        SourceCombo.Items.Add(new ComboBoxItem
        {
            Content = "Paste flags",
            Tag = "paste",
        });

        SourceCombo.SelectedIndex = 0;
    }

    private string SelectedTag =>
        (SourceCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    private void OnSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
            return;
        UpdatePreview();
    }

    private void OnPasteChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading)
            return;
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        string tag = SelectedTag;
        PastePanel.Visibility = tag == "paste" ? Visibility.Visible : Visibility.Collapsed;

        var (entries, note) = ReadSource(tag);
        var prepared = CommunityFlagLists.PrepareForPosting(entries);
        string fixes = prepared.DescribeFixes();
        string extra = string.Join(" ", new[] { note, fixes }.Where(s => s.Length > 0));
        int count = prepared.Flags.Count;
        if (count > 0)
        {
            FlagPreviewLine.Text = $"{count:N0} flag(s) from {SourceLabel(tag)}." +
                                   (extra.Length > 0 ? " " + extra : "");
            if (tag == "paste")
                FlagPreview.Text = $"{count:N0} flag(s) read." + (extra.Length > 0 ? " " + extra : "");
        }
        else
        {
            FlagPreviewLine.Text = "No flags selected yet.";
            if (tag == "paste")
                FlagPreview.Text = "Nothing to read yet.";
        }
    }

    private static string SourceLabel(string tag)
    {
        if (tag == "post") return "this post";
        if (tag == "list") return "your flag list";
        if (tag.StartsWith("preset:", StringComparison.Ordinal)) return "the preset";
        if (tag == "paste") return "the pasted text";
        return "the source";
    }

    private (List<FlagEntry> Entries, string Note) ReadSource(string tag)
    {
        if (tag == "post")
            return (_editing?.FlagEntries ?? [], "");

        if (tag == "list")
            return (_flags.Flags.ToList(), "");

        if (tag.StartsWith("preset:", StringComparison.Ordinal))
            return (_presets.Load(tag["preset:".Length..]), "");

        if (tag == "paste")
        {
            var report = FlagsImporter.ParseLenient(PasteBox.Text);
            string note = report.Fixes.Count > 0
                ? $"({string.Join("; ", report.Fixes)})"
                : "";
            return (report.Entries, note);
        }

        return ([], "");
    }

    private void OnPickFile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a flag list",
            Filter = "Flag lists (*.json;*.txt)|*.json;*.txt|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            PasteBox.Text = File.ReadAllText(dialog.FileName);
            ErrorText.Text = "";
        }
        catch (Exception ex)
        {
            ShowError($"Could not read that file: {ex.Message}");
        }
    }

    // ------------------------------------------------------------ submit

    private void ShowError(string message)
    {
        ErrorText.Text = message;
    }

    private void RestoreButton()
    {
        PostButton.IsEnabled = true;
        PostButton.Content = _postLabel;
    }

    private async void OnPost(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = "";
        string tag = SelectedTag;
        if (tag.Length == 0)
        {
            ShowError("Choose where the flags come from.");
            return;
        }

        var (entries, _) = ReadSource(tag);
        var wire = CommunityFlagLists.PrepareForPosting(entries).Flags;
        var tags = CommunityTags.Ids
            .Where(id => _selectedTags.Contains(id))
            .ToList();

        string? error = null;
        if (_editing is null)
            error = CommunityRules.UsernameError(UsernameBox.Text);
        error ??= CommunityRules.TitleError(TitleBox.Text);
        error ??= CommunityRules.DescriptionError(DescBox.Text);
        error ??= CommunityRules.TagsError(tags);
        error ??= CommunityRules.FlagsError(wire);
        if (error is not null)
        {
            ShowError(error);
            return;
        }

        PostButton.IsEnabled = false;
        PostButton.Content = _editing is null ? "Posting…" : "Saving…";

        string token;
        if (_editing is not null)
        {
            var saved = _identityStore.Load();
            if (saved is null)
            {
                RestoreButton();
                ShowError("Your saved username is missing on this PC. Post a list once to claim a username, then edit this post.");
                return;
            }
            if (!string.Equals(
                    CommunityRules.UsernameKey(saved.Username),
                    CommunityRules.UsernameKey(_editing.Author),
                    StringComparison.Ordinal))
            {
                RestoreButton();
                ShowError($"This post belongs to {_editing.Author}. Saved username is {saved.Username}.");
                return;
            }
            token = saved.Token;
        }
        else
        {
            string username = UsernameBox.Text.Trim();
            var saved = _identityStore.Load();
            if (saved is not null && string.Equals(
                    CommunityRules.UsernameKey(saved.Username),
                    CommunityRules.UsernameKey(username),
                    StringComparison.Ordinal))
            {
                token = saved.Token;
            }
            else
            {
                var claim = await _client.ClaimNameAsync(username);
                if (!claim.Ok || claim.Value is null)
                {
                    RestoreButton();
                    ShowError(claim.Message);
                    return;
                }

                token = claim.Value.Token;
                bool stored = _identityStore.Save(new CommunityIdentity(claim.Value.Username, claim.Value.Token));
                IdentityHint.Text = stored
                    ? $"Posting as {claim.Value.Username}."
                    : $"Posting as {claim.Value.Username}. (Could not save the username on this PC.)";
            }
        }

        CommunityResult<CommunityPost> result;
        if (_editing is not null)
        {
            result = await _client.EditAsync(token, _editing.Id, new CommunityEdit
            {
                Title = TitleBox.Text.Trim(),
                Description = DescBox.Text.Trim(),
                Tags = tags,
                Flags = wire,
            });
        }
        else
        {
            result = await _client.CreateAsync(
                token,
                TitleBox.Text.Trim(),
                DescBox.Text.Trim(),
                tags,
                wire);
        }

        if (!result.Ok || result.Value is null)
        {
            RestoreButton();
            ShowError(result.ErrorCode == "timeout"
                ? _editing is null
                    ? "The board did not answer in time. Your post may still be on the board. Close this dialog and press Refresh before you try again."
                    : "The board did not answer in time. Your changes may be saved. Close this dialog and press Refresh before you try again."
                : result.Message);
            return;
        }

        Result = result.Value;
        RestoreButton();
        App.Log.Info(_editing is null
            ? $"community: created '{Result.Id}' with {wire.Count} flag(s)"
            : $"community: edited '{Result.Id}' with {wire.Count} flag(s)");
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
