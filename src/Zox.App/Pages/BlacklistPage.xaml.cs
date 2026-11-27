using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Zox.Core.Flags;

namespace Zox.App.Pages;

/// <summary>
/// The Blacklist tab: every flag Zox refuses to inject, and the one place to
/// take a name back off that list.
///
/// The actual skip happens in <c>InjectionService</c> via
/// <c>BlacklistStore.Contains</c>, so this page never has to be open for the
/// rule to apply — it is a manager for the file, not the enforcement.
/// </summary>
public partial class BlacklistPage : UserControl
{
    private readonly BlacklistStore _store = BlacklistStore.Shared;
    private readonly ObservableCollection<string> _rows = [];

    public BlacklistPage()
    {
        InitializeComponent();
        BlackGrid.ItemsSource = _rows;
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Reload();
        StatusText.Text =
            "Blacklisted flags are skipped by manual, quick and automatic injection.";
    }

    private void Reload()
    {
        _rows.Clear();
        foreach (string name in _store.Names)
            _rows.Add(name);

        UpdateState();
    }

    private void UpdateState()
    {
        int count = _rows.Count;
        bool empty = count == 0;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        // The table header would otherwise sit under the empty message, so the
        // toolbar, its divider and the grid all step aside when there is
        // nothing to show.
        BlackGrid.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        Toolbar.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        ToolbarDivider.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        CountText.Text = count == 0
            ? "Nothing blacklisted."
            : $"{count} flag{(count == 1 ? "" : "s")} blacklisted.";
    }

    private void OnCopyRow(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not string name)
            return;

        SetClipboard(name);
        StatusText.Text = $"Copied {name}.";
    }

    private void OnCopyAll(object sender, RoutedEventArgs e)
    {
        if (_rows.Count == 0)
        {
            StatusText.Text = "Nothing to copy — the blacklist is empty.";
            return;
        }

        SetClipboard(string.Join(Environment.NewLine, _rows));
        StatusText.Text = $"Copied {_rows.Count} blacklisted flag(s).";
        ToastHost.Show(StatusText.Text, ToastKind.Ok);
    }

    /// <summary>
    /// Remove one name and make the matching flag injectable again. Statuses
    /// are transient and not saved, but the Flag Manager may have the very
    /// same <see cref="FlagEntry"/> in memory marked Skipped, so it is reset
    /// here rather than waiting for a restart.
    /// </summary>
    private void OnRemoveRow(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not string name)
            return;

        if (!_store.Remove(name))
            return;

        bool saved = _store.Save();
        if (!saved)
            App.Log.Error("blacklist: blacklist.json could not be written");

        foreach (var flag in FlagStore.Shared.Flags)
        {
            if (!string.Equals(flag.Name, name, StringComparison.OrdinalIgnoreCase))
                continue;

            if (flag.Status == FlagStatus.Skipped)
                flag.Status = FlagStatus.Pending;
            flag.Detail = null;
        }

        Reload();
        StatusText.Text = saved
            ? $"Removed {name} — it will be injected again."
            : $"Removed {name} for this session, but the blacklist file could not be written.";
        App.Log.Info($"blacklist: removed {name}");
        ToastHost.Show(StatusText.Text, saved ? ToastKind.Ok : ToastKind.Warn);
    }

    /// <summary>
    /// Clipboard writes throw COMException when another process has it open;
    /// retry briefly instead of surfacing an error the user cannot act on.
    /// </summary>
    private static void SetClipboard(string text)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return;
            }
            catch (System.Runtime.InteropServices.COMException) when (attempt < 4)
            {
                Thread.Sleep(60);
            }
        }
    }
}
