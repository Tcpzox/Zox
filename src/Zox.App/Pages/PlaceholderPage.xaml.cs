using System.Windows.Controls;

namespace Zox.App.Pages;

/// <summary>
/// Stand-in for the pages that arrive in Phases 7–8. One type serves every
/// not-yet-built destination; <see cref="Configure"/> decides what it claims
/// to be, so the sidebar is fully navigable without writing five stubs.
/// </summary>
public partial class PlaceholderPage : UserControl
{
    public PlaceholderPage()
    {
        InitializeComponent();
    }

    public void Configure(string tag)
    {
        (string title, string subtitle, string phase, string detail) = tag switch
        {
            "FastFlags" => (
                "+ FastFlags",
                "Import, edit and inject FFlags into a running Roblox.",
                "Phase 7",
                "The engine behind this page is finished and live-tested: offset " +
                "resolution, the safe value-buffer guards, the write engine and the " +
                "re-assert sweeper. What is missing is the table, the inject flow " +
                "and the progress UI."),

            "FlagEditor" => (
                "+ Flag Editor",
                "Browse the official Roblox flag list and add flags to your set.",
                "Phase 7",
                "Will fetch MaximumADHD/Roblox-FFlag-Tracker, cache it locally " +
                "and offer live search over the full list."),

            "Presets" => (
                "+ Presets",
                "Save and load named flag sets.",
                "Phase 8",
                "Presets are stored as files under %LOCALAPPDATA%\\Zox\\presets; " +
                "the storage path is already implemented."),

            "Settings" => (
                "+ Settings",
                "Engine toggles, delays and the launch source.",
                "Phase 8",
                "Every setting shown here already exists in ZoxSettings and is " +
                "loaded at startup — this page will just edit them."),

            "About" => (
                "+ About",
                "Version and third-party attributions.",
                "Phase 8",
                "WPF-UI, Inter, Lucide and the Bloxstrap deployment mechanics " +
                "(MIT) all need crediting here."),

            _ => ("+ Page", "Not built yet.", "Planned", "Nothing scheduled."),
        };

        Heading.Text = title;
        Subtitle.Text = subtitle;
        PhaseText.Text = phase;
        DetailText.Text = detail;
    }
}