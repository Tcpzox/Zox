using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Zox.App.Windows;
using Zox.Core.Community;
using Zox.Core.Flags;

namespace Zox.App.Pages;

/// <summary>
/// The community flags board (docs/community-board.md section 9).
/// Card list, voting, Replace/Merge into the user's list, reports, and the
/// owner panel that only appears when an admin key is set in Settings.
/// </summary>
public partial class CommunityPage : UserControl
{
    /// <summary>One card on the board. Raises change notices when a vote or use lands.</summary>
    private sealed class PostRow : INotifyPropertyChanged
    {
        public CommunityPost Post { get; }
        public bool IsAdmin { get; }
        public bool IsMine { get; }
        public bool HasIdentity { get; }

        public PostRow(CommunityPost post, bool isAdmin, IReadOnlySet<string> myNameKeys, bool hasIdentity)
        {
            Post = post;
            IsAdmin = isAdmin;
            HasIdentity = hasIdentity;
            // Any username saved on this PC owns its post, not only the last
            // one used. Switching names used to hide Edit and Delete on the
            // older posts.
            IsMine = myNameKeys.Contains(CommunityRules.UsernameKey(post.Author));
        }

        public string Title => Post.Title;
        public string AuthorLine => "by " + Post.Author + (Post.AuthorOwner ? "  ·  owner" : "");
        public string Description => Post.Description;
        public bool HasDescription => !string.IsNullOrWhiteSpace(Post.Description);
        public string TagSummary => Post.TagSummary;
        public string MetaLine => $"{Post.FlagCount:N0} flags  ·  {Post.Uses:N0} uses";
        public bool IsPinned => Post.Pinned;
        public bool IsIllegal => Post.IsIllegal;
        public string PinLabel => Post.Pinned ? "Unpin" : "Pin";
        public string ScoreText => Post.Score.ToString();
        public string UpText => $"▲ {Post.Upvotes}";
        public string DownText => $"▼ {Post.Downvotes}";
        public bool UpActive => Post.MyVote == 1;
        public bool DownActive => Post.MyVote == -1;
        public bool CanReport => HasIdentity && !IsMine;

        public event PropertyChangedEventHandler? PropertyChanged;

        public void RefreshVotes()
        {
            OnPropertyChanged(nameof(ScoreText));
            OnPropertyChanged(nameof(UpText));
            OnPropertyChanged(nameof(DownText));
            OnPropertyChanged(nameof(UpActive));
            OnPropertyChanged(nameof(DownActive));
        }

        public void RefreshMeta() => OnPropertyChanged(nameof(MetaLine));

        private void OnPropertyChanged(string name) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>One row in the owner's report queue.</summary>
    private sealed class ReportRow
    {
        public CommunityReport Report { get; }
        public string Headline { get; }
        public string Detail { get; }

        public ReportRow(CommunityReport report)
        {
            Report = report;
            Headline = $"{report.PostTitle}  ·  {CommunityReportReasons.Label(report.Reason)}  ·  report: {report.Status}, post: {report.PostStatus}";
            string text = string.IsNullOrWhiteSpace(report.Text) ? "" : $"  ·  \"{report.Text}\"";
            Detail = $"post by {report.PostAuthor} on {report.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm}  ·  reported by {report.Reporter}{text}";
        }
    }

    private readonly CommunityClient _client;
    private readonly CommunityIdentityStore _identityStore = new();
    private readonly CommunityCache _cache = new();
    private readonly FlagStore _flags = FlagStore.Shared;
    private readonly DispatcherTimer _searchTimer;
    private readonly List<Wpf.Ui.Controls.Button> _chipButtons = [];
    private readonly HashSet<string> _selectedTags = new(StringComparer.Ordinal);

    private CommunityIdentity? _identity;
    private List<CommunityIdentity> _identities = [];
    private string _adminKey = "";
    private CommunitySort _sort = CommunitySort.Latest;
    private int _loadSeq;
    private bool _suppress;

    public CommunityPage()
    {
        InitializeComponent();

        _client = new CommunityClient(App.Settings.CommunityBoardUrl, App.Log);
        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            _ = LoadBoardAsync();
        };

        BuildChips();
        BuildSort();

        Loaded += OnLoaded;
        Unloaded += (_, _) =>
        {
            _searchTimer.Stop();
            _loadSeq++;
        };
    }

    // ------------------------------------------------------------ setup

    private void BuildChips()
    {
        AddChip("all", "All");
        foreach (var tag in CommunityTags.All)
            AddChip(tag.Id, tag.Label);
        UpdateChipStyles();
    }

    private void AddChip(string id, string label)
    {
        var button = new Wpf.Ui.Controls.Button
        {
            Content = label,
            Tag = id,
            Height = 30,
            MinWidth = 58,
            Margin = new Thickness(0, 0, 6, 6),
            Style = (Style)FindResource("ZoxButtonSecondary"),
        };
        button.Click += OnChipClick;
        TagChipsPanel.Children.Add(button);
        _chipButtons.Add(button);
    }

    private void UpdateChipStyles()
    {
        foreach (var button in _chipButtons)
        {
            string id = (string)button.Tag;
            bool on = id == "all"
                ? _selectedTags.Count == 0
                : _selectedTags.Contains(id);
            button.Style = (Style)FindResource(on ? "ZoxButtonPrimary" : "ZoxButtonSecondary");
        }
    }

    private void BuildSort()
    {
        _suppress = true;
        foreach (var sort in CommunitySorts.All)
        {
            SortCombo.Items.Add(new ComboBoxItem
            {
                Content = CommunitySorts.Label(sort),
                Tag = sort,
            });
        }
        SortCombo.SelectedIndex = 0;
        _suppress = false;
    }

    private void ReloadIdentities()
    {
        _identities = _identityStore.LoadAll().ToList();
        _identity = _identities.Count > 0 ? _identities[^1] : null;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ReloadIdentities();
        _adminKey = (App.Settings.CommunityAdminKey ?? "").Trim();
        _client.BaseUrl = App.Settings.CommunityBoardUrl;
        OwnerPanel.Visibility = Visibility.Collapsed;
        UpdateIdentityText();
        UpdateSearchHint();

        _suppress = true;
        MineToggle.IsChecked = false;
        _suppress = false;

        _ = LoadBoardAsync();

        // A key in Settings is only a claim. Ask the board before showing the
        // owner tools, so any text in that field cannot look like admin access.
        if (_adminKey.Length > 0)
            _ = VerifyOwnerAsync();
    }

    private async Task VerifyOwnerAsync()
    {
        var result = await _client.AdminReportsAsync(_adminKey);
        if (!IsLoaded)
            return;

        if (result.Ok)
        {
            OwnerPanel.Visibility = Visibility.Visible;
            if (result.Value is not null)
                ShowReports(result.Value);
            return;
        }

        OwnerPanel.Visibility = Visibility.Collapsed;
        string message = result.ErrorCode == "forbidden"
            ? "The admin key in Settings is not valid. Clear it or enter the owner key."
            : "Could not check the admin key: " + result.Message;
        StatusText.Text = message;
        ToastHost.Show(message, ToastKind.Warn);
        App.Log.Warn($"community: admin key check failed — {result.ErrorCode}: {result.Message}");
    }

    private void UpdateIdentityText()
    {
        IdentityText.Text = _identity is null
            ? "No username yet. Pick one when you post or vote."
            : _identities.Count > 1
                ? $"Posting as {_identity.Username} · {_identities.Count} saved usernames."
                : $"Posting as {_identity.Username}.";
    }

    private void UpdateSearchHint()
    {
        SearchHint.Visibility = string.IsNullOrEmpty(SearchBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    // ------------------------------------------------------------ list

    private string? Token => _identity?.Token;

    private CommunityQuery BuildQuery() => new()
    {
        Sort = _sort,
        Tags = _selectedTags.ToList(),
        Search = SearchBox.Text ?? "",
        Mine = MineToggle.IsChecked == true,
    };

    private static bool IsDefaultQuery(CommunityQuery query) =>
        query.Sort == CommunitySort.Latest
        && query.Tags.Count == 0
        && string.IsNullOrWhiteSpace(query.Search)
        && !query.Mine;

    private async Task LoadBoardAsync()
    {
        int seq = ++_loadSeq;
        RefreshButton.IsEnabled = false;
        if (PostsList.ItemsSource is null)
            StatusText.Text = "Loading the board…";

        var query = BuildQuery();
        var result = await ListBoardAsync(query);
        if (seq != _loadSeq || !IsLoaded)
            return;

        RefreshButton.IsEnabled = true;

        if (result.Ok && result.Value is not null)
        {
            var posts = result.Value;
            ApplyPosts(posts);
            CachedNotice.Visibility = Visibility.Collapsed;
            if (IsDefaultQuery(query))
                _cache.Save(posts);

            StatusText.Text = $"Loaded {posts.Count} list(s).";
            App.Log.Info($"community: list {posts.Count} post(s) sort={CommunitySorts.Id(query.Sort)} tags=[{string.Join(",", query.Tags)}] q='{query.Search.Trim()}'");
        }
        else
        {
            var snapshot = IsDefaultQuery(query) ? _cache.Load() : null;
            if (snapshot is not null)
            {
                ApplyPosts(snapshot.Posts.ToList());
                CachedNotice.Text = $"Cached list from {snapshot.SavedAt.ToLocalTime():yyyy-MM-dd HH:mm}";
                CachedNotice.Visibility = Visibility.Visible;
                StatusText.Text = result.Message + " Showing the cached list.";
            }
            else
            {
                ApplyPosts([]);
                CachedNotice.Visibility = Visibility.Collapsed;
                EmptyTitle.Text = "Could not load the board";
                EmptyDetail.Text = result.Message;
                StatusText.Text = result.Message;
            }
            App.Log.Warn($"community: list failed — {result.ErrorCode}: {result.Message}");
        }
    }

    /// <summary>
    /// List the board. "My posts" asks the server once per saved username and
    /// merges the answers, so posts from an older username still show up after
    /// the user switches to a new name.
    /// </summary>
    private async Task<CommunityResult<List<CommunityPost>>> ListBoardAsync(CommunityQuery query)
    {
        if (!query.Mine || _identities.Count <= 1)
            return await _client.ListAsync(query, Token);

        var merged = new Dictionary<string, CommunityPost>(StringComparer.Ordinal);
        CommunityResult<List<CommunityPost>>? lastError = null;
        bool anyOk = false;
        foreach (var identity in _identities)
        {
            var part = await _client.ListAsync(query, identity.Token);
            if (!part.Ok || part.Value is null)
            {
                lastError = part;
                continue;
            }
            anyOk = true;
            foreach (var post in part.Value)
                merged[post.Id] = post;
        }

        if (!anyOk)
            return lastError ?? CommunityResult<List<CommunityPost>>.Fail(
                "network", "Could not reach the board. Check your connection and try again.");

        return CommunityResult<List<CommunityPost>>.Success(SortMerged(merged.Values, query.Sort));
    }

    private static List<CommunityPost> SortMerged(IEnumerable<CommunityPost> posts, CommunitySort sort)
    {
        var list = posts.ToList();
        return sort switch
        {
            CommunitySort.Uses => list.OrderByDescending(p => p.Pinned)
                .ThenByDescending(p => p.Uses).ThenByDescending(p => p.UpdatedAt).ToList(),
            CommunitySort.Random => list.OrderByDescending(p => p.Pinned)
                .ThenBy(_ => Random.Shared.Next()).ToList(),
            _ => list.OrderByDescending(p => p.Pinned)
                .ThenByDescending(p => p.UpdatedAt).ToList(),
        };
    }

    private void ApplyPosts(List<CommunityPost> posts)
    {
        var myKeys = _identities
            .Select(id => CommunityRules.UsernameKey(id.Username))
            .ToHashSet(StringComparer.Ordinal);
        var rows = posts
            .Select(post => new PostRow(post, _adminKey.Length > 0, myKeys, _identities.Count > 0))
            .ToList();

        PostsList.ItemsSource = rows;
        bool any = rows.Count > 0;
        PostsList.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = any ? Visibility.Collapsed : Visibility.Visible;

        if (!any)
        {
            var query = BuildQuery();
            bool filtered = !IsDefaultQuery(query);
            EmptyTitle.Text = filtered ? "No matching lists" : "No lists yet";
            EmptyDetail.Text = filtered
                ? "Try another search, tag or sort."
                : "Post your flag list so other players can use it.";
        }
    }

    // ------------------------------------------------------------ filters

    private void OnChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not string id)
            return;

        if (id == "all")
        {
            _selectedTags.Clear();
        }
        else if (!_selectedTags.Add(id))
        {
            _selectedTags.Remove(id);
        }

        UpdateChipStyles();
        _ = LoadBoardAsync();
    }

    private void OnSortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress)
            return;
        if ((SortCombo.SelectedItem as ComboBoxItem)?.Tag is not CommunitySort sort)
            return;
        if (sort == _sort)
            return;
        _sort = sort;
        _ = LoadBoardAsync();
    }

    private void OnMineChanged(object sender, RoutedEventArgs e)
    {
        if (_suppress)
            return;

        if (MineToggle.IsChecked == true && _identities.Count == 0)
        {
            _suppress = true;
            MineToggle.IsChecked = false;
            _suppress = false;
            StatusText.Text = "Pick a username by posting a list first. My posts needs one.";
            return;
        }

        _ = LoadBoardAsync();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        UpdateSearchHint();
        if (!IsLoaded)
            return;
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        _searchTimer.Stop();
        _ = LoadBoardAsync();
        e.Handled = true;
    }

    private void OnRefresh(object sender, RoutedEventArgs e)
    {
        ReloadIdentities();
        UpdateIdentityText();
        _ = LoadBoardAsync();
    }

    // ------------------------------------------------------------ post / edit

    private void OnPostList(object sender, RoutedEventArgs e)
    {
        var dialog = new CommunityPostDialog(_client) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true)
            return;

        ReloadIdentities();
        UpdateIdentityText();
        StatusText.Text = dialog.Result is not null
            ? $"Posted \"{dialog.Result.Title}\"."
            : "Posted.";
        ToastHost.Show(StatusText.Text, ToastKind.Ok);
        _ = LoadBoardAsync();
    }

    private async void OnEdit(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not PostRow row)
            return;

               var detail = await FetchDetailAsync(row);
        if (detail is null)
            return;

        var dialog = new CommunityPostDialog(_client, detail) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true)
            return;

        ReloadIdentities();
        UpdateIdentityText();
        StatusText.Text = "Post updated.";
        ToastHost.Show(StatusText.Text, ToastKind.Ok);
        await LoadBoardAsync();
    }

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not PostRow row)
            return;

        // Use the token of the username that OWNS this post, not the last
        // username used on this PC. Older posts stay deletable after a switch.
        var token = _identityStore.Find(row.Post.Author)?.Token;
        if (token is null)
        {
            StatusText.Text = $"This PC has no saved username for {row.Post.Author}. Cannot delete this post.";
            ToastHost.Show(StatusText.Text, ToastKind.Warn);
            return;
        }

        if (!ConfirmDialog.Ask(
                this,
                $"Delete \"{row.Post.Title}\"? Other players will no longer see it.",
                "Delete post",
                ConfirmDialog.Danger.Destructive))
            return;

        var result = await _client.DeleteAsync(token, row.Post.Id);
        if (!result.Ok)
        {
            StatusText.Text = result.Message;
            ToastHost.Show(result.Message, ToastKind.Warn);
            return;
        }

        StatusText.Text = $"Deleted \"{row.Post.Title}\".";
        ToastHost.Show(StatusText.Text, ToastKind.Ok);
        App.Log.Info($"community: deleted '{row.Post.Id}'");
        await LoadBoardAsync();
    }

    // ------------------------------------------------------------ apply

    private async Task<CommunityPost?> FetchDetailAsync(PostRow row)
    {
        var result = await _client.GetAsync(row.Post.Id, Token);
        if (!result.Ok || result.Value is null)
        {
            StatusText.Text = result.Message;
            ToastHost.Show(result.Message, ToastKind.Warn);
            return null;
        }
        return result.Value;
    }

    private async void OnReplace(object sender, RoutedEventArgs e) =>
        await ApplyAsync(sender, CommunityApplyMode.Replace);

    private async void OnMerge(object sender, RoutedEventArgs e) =>
        await ApplyAsync(sender, CommunityApplyMode.Merge);

    private async Task ApplyAsync(object sender, CommunityApplyMode mode)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not PostRow row)
            return;

        var detail = await FetchDetailAsync(row);
        if (detail is null)
            return;

        var entries = detail.FlagEntries;
        if (entries.Count == 0)
        {
            StatusText.Text = "That post has no flags.";
            return;
        }

        if (detail.IsIllegal && !ConfirmDialog.Ask(
                this,
                $"\"{detail.Title}\" is marked Illegal — it may break Roblox rules.{Environment.NewLine}{Environment.NewLine}Apply it anyway?",
                "Illegal list"))
        {
            StatusText.Text = "Cancelled. Your flag list is unchanged.";
            return;
        }

        bool overwrite = true;
        if (mode == CommunityApplyMode.Replace)
        {
            if (!ConfirmDialog.Ask(
                    this,
                    $"Replace all {_flags.Flags.Count:N0} flag(s) in your list with the {entries.Count:N0} flag(s) from \"{detail.Title}\"?",
                    "Replace your list"))
            {
                StatusText.Text = "Cancelled. Your flag list is unchanged.";
                return;
            }
        }
        else if (!MergePrompt.Confirm(this, _flags, entries, out overwrite, out _))
        {
            StatusText.Text = "Cancelled. Your flag list is unchanged.";
            return;
        }

        var applied = mode == CommunityApplyMode.Replace
            ? CommunityApply.Replace(_flags, entries)
            : CommunityApply.Merge(_flags, entries, overwrite);

        if (!_flags.Save())
        {
            StatusText.Text = "The list changed in memory, but flags.json could not be written.";
            App.Log.Error($"community: apply {mode} from '{detail.Id}' saved failed");
            ToastHost.Show(StatusText.Text, ToastKind.Error);
            return;
        }

        StatusText.Text = applied.Describe(mode);
        ToastHost.Show(StatusText.Text, ToastKind.Ok);
        App.Log.Info($"community: {mode} '{detail.Id}' -> {applied.Describe(mode)}");

        _ = PingUseAsync(detail.Id, row);
    }

    private async Task PingUseAsync(string id, PostRow row)
    {
        var token = Token;
        if (token is null)
            return;

        var result = await _client.UseAsync(token, id);
        if (result.Ok && result.Value is not null)
        {
            row.Post.Uses = result.Value.Uses;
            row.RefreshMeta();
        }
    }

    // ------------------------------------------------------------ votes

    private async void OnVoteUp(object sender, RoutedEventArgs e) =>
        await VoteAsync(sender, 1);

    private async void OnVoteDown(object sender, RoutedEventArgs e) =>
        await VoteAsync(sender, -1);

    private async Task VoteAsync(object sender, int direction)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not PostRow row)
            return;

        var token = Token;
        if (token is null)
        {
            StatusText.Text = "Pick a username by posting a list first. Voting needs one.";
            ToastHost.Show(StatusText.Text, ToastKind.Warn);
            return;
        }

        int value = row.Post.MyVote == direction ? 0 : direction;
        var result = await _client.VoteAsync(token, row.Post.Id, value);
        if (!result.Ok || result.Value is null)
        {
            StatusText.Text = result.Message;
            ToastHost.Show(result.Message, ToastKind.Warn);
            return;
        }

        row.Post.Upvotes = result.Value.Upvotes;
        row.Post.Downvotes = result.Value.Downvotes;
        row.Post.Score = result.Value.Score;
        row.Post.MyVote = result.Value.MyVote;
        row.RefreshVotes();

        StatusText.Text = value == 0 ? "Vote cleared." : value > 0 ? "Upvoted." : "Downvoted.";
        App.Log.Info($"community: vote '{row.Post.Id}' = {value}");
    }

    // ------------------------------------------------------------ report

    private async void OnReport(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not PostRow row)
            return;

        var token = Token;
        if (token is null)
        {
            StatusText.Text = "Pick a username by posting a list first. Reports need one.";
            return;
        }

        var dialog = new CommunityReportDialog { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true)
            return;

        var result = await _client.ReportAsync(token, row.Post.Id, dialog.Reason, dialog.Text);
        if (!result.Ok)
        {
            StatusText.Text = result.Message;
            ToastHost.Show(result.Message, ToastKind.Warn);
            return;
        }

        StatusText.Text = "Report sent. The owner will review it.";
        ToastHost.Show(StatusText.Text, ToastKind.Ok);
        App.Log.Info($"community: reported '{row.Post.Id}' ({dialog.Reason})");
    }

    // ------------------------------------------------------------ owner tools

    private string OwnerName => (OwnerNameBox.Text ?? "").Trim();

    private bool RequireOwnerName()
    {
        if (OwnerName.Length > 0)
            return true;
        OwnerStatus.Text = "Type a name or prefix first.";
        return false;
    }

    private async void OnPin(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not PostRow row)
            return;
        if (_adminKey.Length == 0)
            return;

        bool target = !row.Post.Pinned;
        var result = await _client.AdminPinAsync(_adminKey, row.Post.Id, target);
        if (!result.Ok)
        {
            OwnerStatus.Text = result.Message;
            StatusText.Text = result.Message;
            ToastHost.Show(result.Message, ToastKind.Warn);
            return;
        }

        StatusText.Text = target ? $"Pinned \"{row.Post.Title}\"." : $"Unpinned \"{row.Post.Title}\".";
        App.Log.Info($"community: pin '{row.Post.Id}' = {target}");
        await LoadBoardAsync();
    }

    private async void OnHide(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not PostRow row)
            return;
        if (_adminKey.Length == 0)
            return;

        if (!ConfirmDialog.Ask(
                this,
                $"Hide \"{row.Post.Title}\" from the board? It disappears from every list.",
                "Hide post"))
            return;

        await SetPostStatusAsync(row.Post.Id, "hidden", $"Hidden \"{row.Post.Title}\".");
    }

    private async void OnRemove(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not PostRow row)
            return;
        if (_adminKey.Length == 0)
            return;

        if (!ConfirmDialog.Ask(
                this,
                $"Remove \"{row.Post.Title}\" from the board? Only you can put it back.",
                "Remove post",
                ConfirmDialog.Danger.Destructive))
            return;

        await SetPostStatusAsync(row.Post.Id, "removed", $"Removed \"{row.Post.Title}\".");
    }

    private async Task SetPostStatusAsync(string id, string status, string doneMessage)
    {
        var result = await _client.AdminSetStatusAsync(_adminKey, id, status);
        if (!result.Ok)
        {
            OwnerStatus.Text = result.Message;
            StatusText.Text = result.Message;
            ToastHost.Show(result.Message, ToastKind.Warn);
            return;
        }

        OwnerStatus.Text = doneMessage;
        StatusText.Text = doneMessage;
        ToastHost.Show(doneMessage, ToastKind.Ok);
        App.Log.Info($"community: status '{id}' = {status}");
        await LoadBoardAsync();
    }

    private async void OnReserveExact(object sender, RoutedEventArgs e)
    {
        if (!RequireOwnerName())
            return;
        await OwnerCallAsync(
            $"Reserved name \"{OwnerName}\".",
            key => _client.AdminReserveNameAsync(key, OwnerName, "exact"));
    }

    private async void OnReservePrefix(object sender, RoutedEventArgs e)
    {
        if (!RequireOwnerName())
            return;
        await OwnerCallAsync(
            $"Reserved prefix \"{OwnerName}\".",
            key => _client.AdminReserveNameAsync(key, OwnerName, "prefix"));
    }

    private async void OnUnreserve(object sender, RoutedEventArgs e)
    {
        if (!RequireOwnerName())
            return;
        await OwnerCallAsync(
            $"Removed the reservation for \"{OwnerName}\".",
            key => _client.AdminReserveNameAsync(key, OwnerName, "exact", remove: true));
    }

    private async void OnResetName(object sender, RoutedEventArgs e)
    {
        if (!RequireOwnerName())
            return;
        if (!ConfirmDialog.Ask(
                this,
                $"Reset username \"{OwnerName}\"? The name becomes free and its old token stops working. Its old posts stay, but the next player to claim the name cannot edit them.",
                "Reset username"))
            return;

        await OwnerCallAsync(
            $"Reset username \"{OwnerName}\".",
            key => _client.AdminResetNameAsync(key, OwnerName));
    }

    private async void OnClaimReserved(object sender, RoutedEventArgs e)
    {
        if (!RequireOwnerName())
            return;

        var result = await _client.AdminClaimReservedAsync(_adminKey, OwnerName);
        if (!result.Ok || result.Value is null)
        {
            OwnerStatus.Text = result.Message;
            StatusText.Text = result.Message;
            ToastHost.Show(result.Message, ToastKind.Warn);
            return;
        }

        var identity = new CommunityIdentity(result.Value.Username, result.Value.Token);
        bool stored = _identityStore.Save(identity);
        if (stored)
        {
            ReloadIdentities();
            UpdateIdentityText();
        }

        string message = stored
            ? $"Now posting as {result.Value.Username}."
            : $"Claimed {result.Value.Username}, but the identity file could not be written.";
        OwnerStatus.Text = message;
        StatusText.Text = message;
        ToastHost.Show(message, stored ? ToastKind.Ok : ToastKind.Warn);
        App.Log.Info($"community: claimed reserved name '{result.Value.Username}' saved={stored}");
        await LoadBoardAsync();
    }

    private async Task OwnerCallAsync(
        string doneMessage,
        Func<string, Task<CommunityResult<bool>>> call)
    {
        if (_adminKey.Length == 0)
            return;

        var result = await call(_adminKey);
        if (!result.Ok)
        {
            OwnerStatus.Text = result.Message;
            StatusText.Text = result.Message;
            ToastHost.Show(result.Message, ToastKind.Warn);
            return;
        }

        OwnerStatus.Text = doneMessage;
        StatusText.Text = doneMessage;
        ToastHost.Show(doneMessage, ToastKind.Ok);
        App.Log.Info($"community: owner call — {doneMessage}");
    }

    private async void OnLoadReports(object sender, RoutedEventArgs e)
    {
        if (_adminKey.Length == 0)
            return;

        var result = await _client.AdminReportsAsync(_adminKey);
        if (!result.Ok || result.Value is null)
        {
            OwnerStatus.Text = result.Message;
            return;
        }

        ShowReports(result.Value);
    }

    private void ShowReports(List<CommunityReport> reports)
    {
        var rows = reports.Select(r => new ReportRow(r)).ToList();
        ReportsList.ItemsSource = rows;
        OwnerStatus.Text = rows.Count == 0
            ? "No reports."
            : $"{rows.Count} report(s).";
    }

    private async void OnReportHide(object sender, RoutedEventArgs e) =>
        await ReportActionAsync(sender, "hidden");

    private async void OnReportRemove(object sender, RoutedEventArgs e) =>
        await ReportActionAsync(sender, "removed");

    private async void OnReportRestore(object sender, RoutedEventArgs e) =>
        await ReportActionAsync(sender, "live");

    private async Task ReportActionAsync(object sender, string status)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not ReportRow row)
            return;
        if (_adminKey.Length == 0)
            return;

        string done = status switch
        {
            "live" => $"Restored \"{row.Report.PostTitle}\".",
            "hidden" => $"Hidden \"{row.Report.PostTitle}\".",
            _ => $"Removed \"{row.Report.PostTitle}\".",
        };

        await SetPostStatusAsync(row.Report.PostId, status, done);
        var result = await _client.AdminReportsAsync(_adminKey);
        if (result.Ok && result.Value is not null)
            ShowReports(result.Value);
    }
}
