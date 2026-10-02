using System.ComponentModel;
using System.Runtime.CompilerServices;
using Zox.Core.Flags;

namespace Zox.App.Pages;

/// <summary>
/// Presentation wrapper for <see cref="FlagEntry"/>. Keeps selection and the
/// status/offset label in the view layer so Zox.Core stays a plain model, and
/// raises change notifications so the table updates live during an inject.
/// </summary>
public sealed class FlagRow : INotifyPropertyChanged
{
    public FlagRow(FlagEntry entry) => Entry = entry;

    public FlagEntry Entry { get; }

    public string Name => Entry.Name;
    public string Value => Entry.Value;
    public string Type => Entry.Type;

    public string StatusLabel => FlagStatusText.Label(Entry.Status);

    public string OffsetLabel => Entry.Offset is { } o
        ? "0x" + o.ToString("x")
        : (Entry.Status == FlagStatus.NoOffset ? "—" : "");

    public string Detail => Entry.Detail ?? "";

    private bool _selected = true;
    public bool Selected
    {
        get => _selected;
        set { if (_selected != value) { _selected = value; Raise(); } }
    }

    /// <summary>Pull the transient fields back out of the model after an inject.</summary>
    public void RefreshFromModel()
    {
        Raise(nameof(StatusLabel));
        Raise(nameof(OffsetLabel));
        Raise(nameof(Detail));
        Raise(nameof(Value));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}