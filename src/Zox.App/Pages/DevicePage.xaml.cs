using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Zox.Core.Launch;

namespace Zox.App.Pages;

/// <summary>
/// The Device page: your machine, as a message you could paste into a support thread.
///
/// The user's ask: a tab that shows what device you are running and a copy
/// feature so you can tell others WITHOUT sharing sensitive data. So the
/// report contains exactly five kinds of line — Windows, CPU, RAM, GPU,
/// Roblox client — each read from a registry key or one memory-status call,
/// and nothing else. Deliberately absent: the username (no paths at all),
/// serials, MAC addresses, drives, accounts.
///
/// Everything is read on demand on a background thread and only when this
/// page is open — zero cost while the app sits in mini mode. Every read is
/// wrapped, because a device report must degrade to "unknown" rather than
/// take the page down.
/// </summary>
public partial class DevicePage : UserControl
{
    private string _report = "";

    public DevicePage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => Reload();

    private void OnRefresh(object sender, RoutedEventArgs e) => Reload();

    /// <remarks>The continuation is marshalled EXPLICITLY rather than relied
    /// on: <c>await</c> only returns to the UI thread when a Synchronization-
    /// Context is live, which is not guaranteed on every path this page is
    /// loaded from (see the phase notes — gotcha #38).</remarks>
    private async void Reload()
    {
        Summary.Text = "Reading your machine…";
        Rows.Children.Clear();

        var report = await Task.Run(ReadDevice);

        await Dispatcher.InvokeAsync(() =>
        {
            _report = report.Text;
            Summary.Text = $"{report.Rows.Count} lines · paste it anywhere";

            foreach (var row in report.Rows)
                Rows.Children.Add(BuildRow(row.Label, row.Value));
        });
    }

    private static UIElement BuildRow(string label, string value)
    {
        var grid = new Grid { Margin = new Thickness(0, 6, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var labelBlock = new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (System.Windows.Media.Brush)Application.Current.TryFindResource(
                "TextFillColorSecondaryBrush")!,
        };
        var valueBlock = new TextBlock
        {
            Text = value,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (System.Windows.Media.Brush)Application.Current.TryFindResource(
                "TextFillColorPrimaryBrush")!,
        };

        grid.Children.Add(labelBlock);
        System.Windows.Controls.Grid.SetColumn(valueBlock, 1);
        grid.Children.Add(valueBlock);
        return grid;
    }

    // --------------------------------------------------------------- report

    private sealed record DeviceReport(List<(string Label, string Value)> Rows, string Text);

    private DeviceReport ReadDevice()
    {
        var rows = new List<(string Label, string Value)>();

        rows.Add(("Windows", WindowsVersion()));
        rows.Add(("CPU", CpuName()));
        rows.Add(("RAM", TotalRam()));
        string gpu = GpuNames();
        if (gpu.Length > 0)
            rows.Add(("GPU", gpu));

        string client = RobloxClient();
        if (client.Length > 0)
            rows.Add(("Roblox", client));

        rows.Add(("Zox", AppVersion));

        var builder = new StringBuilder("Zox device report\n");
        foreach (var (_, value) in rows)
            builder.AppendLine(value);

        return new DeviceReport(rows, builder.ToString().TrimEnd());
    }

    private static string AppVersion =>
        System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)
            ?? "0.0.0";

    /// <summary>ProductName + DisplayVersion + build.UBR, e.g.
    /// "Windows 11 Pro 24H2 (build 26100.3476)".</summary>
    private static string WindowsVersion()
    {
        const string Key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        string product = ReadString(Key, "ProductName") ?? "";
        string display = ReadString(Key, "DisplayVersion") ?? "";
        string build = ReadString(Key, "CurrentBuildNumber") ?? "";
        string ubr = ReadString(Key, "UBR") ?? "";

        var parts = new List<string>();
        if (product.Length > 0)
            parts.Add(product);
        if (display.Length > 0)
            parts.Add(display);
        string buildPart = build.Length > 0
            ? ubr.Length > 0 ? $"build {build}.{ubr}" : $"build {build}"
            : "";
        if (buildPart.Length > 0)
            parts.Add($"({buildPart})");

        return string.Join(" ", parts) is { Length: > 0 } joined ? joined : "Unknown";
    }

    private static string CpuName()
    {
        string name = ReadString(
            @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0",
            "ProcessorNameString") ?? "";

        int threads = Environment.ProcessorCount;
        return name.Length > 0 ? $"{name} ({threads} threads)" : $"Unknown ({threads} threads)";
    }

    private static string TotalRam()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref status) || status.ullTotalPhys <= 0)
            return "Unknown";

        return $"{status.ullTotalPhys / (1024.0 * 1024.0 * 1024.0):F1} GB";
    }

    /// <summary>Real GPUs from the display-class registry keys, oldest first.
    /// Skips Microsoft's software adapters.</summary>
    private static string GpuNames()
    {
        const string Class =
            @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        var names = new List<string>();

        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Class);
            if (key is null)
                return "";

            foreach (string sub in key.GetSubKeyNames())
            {
                if (!int.TryParse(sub, System.Globalization.NumberStyles.HexNumber,
                        null, out _))
                    continue;

                string desc = ReadString(Class + @"\" + sub, "DriverDesc") ?? "";
                if (desc.Length == 0 || desc.Contains("Microsoft Basic Display", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!names.Contains(desc))
                    names.Add(desc);
            }
        }
        catch
        {
            // A missing or locked key means no GPU line, not a dead page.
        }

        return string.Join(" + ", names);
    }

    /// <summary>The scanned install's name and build — what "which client"
    /// means to another person, with no path (paths carry the username).</summary>
    private static string RobloxClient()
    {
        try
        {
            var install = new BootstrapperScanner().Resolve(
                App.Settings.LaunchSource, App.Settings.CustomRobloxPath);

            if (install is null)
                return "";

            return install.VersionGuid is { Length: > 0 } guid
                ? $"{install.DisplayName} ({guid})"
                : install.DisplayName;
        }
        catch
        {
            return "";
        }
    }

    private static string? ReadString(string keyPath, string name)
    {
        try
        {
            return Microsoft.Win32.Registry.GetValue(keyPath, name, null) as string;
        }
        catch
        {
            return null;
        }
    }

    // --------------------------------------------------------------- copy

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if (_report.Length == 0)
        {
            StatusLine.Text = "Nothing to copy yet — still reading.";
            return;
        }

        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Clipboard.SetText(_report);
                StatusLine.Text = "Copied — safe to paste: no usernames, paths or serials.";
                return;
            }
            catch (System.Runtime.InteropServices.COMException) when (attempt < 4)
            {
                Thread.Sleep(60);
            }
        }
    }

    // ----------------------------------------------------- memory status

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);
}
