using System.Runtime.InteropServices;
using System.Text;
using Zox.Core.Launch;

namespace Zox.Core.Diagnostics;

/// <summary>One labelled line of the privacy-conscious device report.</summary>
public sealed record DeviceReportRow(string Label, string Value);

/// <summary>The rows plus the pasteable plain-text form.</summary>
public sealed record DeviceReport(IReadOnlyList<DeviceReportRow> Rows, string Text);

/// <summary>
/// Reads what machine the app is running on: Windows, CPU, RAM, GPU, the
/// scanned Roblox client and the app version. The report contains exactly
/// those kinds of line — no username, no paths, no serials, no MAC addresses,
/// no accounts. Shared by the Device page and the support bundle so both
/// always say the same thing.
///
/// Everything is read on demand and every read is wrapped, because a device
/// report must degrade to "unknown" rather than take a page or a copy button
/// down.
/// </summary>
public static class DeviceReportReader
{
    public static DeviceReport Read(string appVersion, string? launchSource = null,
        string? customRobloxPath = null)
    {
        var rows = new List<DeviceReportRow>
        {
            new("Windows", WindowsVersion()),
            new("CPU", CpuName()),
            new("RAM", TotalRam()),
        };

        string gpu = GpuNames();
        if (gpu.Length > 0)
            rows.Add(new("GPU", gpu));

        string client = RobloxClient(launchSource, customRobloxPath);
        if (client.Length > 0)
            rows.Add(new("Roblox", client));

        rows.Add(new("Zox", string.IsNullOrWhiteSpace(appVersion) ? "0.0.0" : appVersion));

        var builder = new StringBuilder("Zox device report\n");
        foreach (var row in rows)
            builder.AppendLine(row.Value);

        return new DeviceReport(rows, builder.ToString().TrimEnd());
    }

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
            // A missing or locked key means no GPU line, not a dead report.
        }

        return string.Join(" + ", names);
    }

    /// <summary>The scanned install's name and build — what "which client"
    /// means to another person, with no path (paths carry the username).</summary>
    private static string RobloxClient(string? launchSource, string? customRobloxPath)
    {
        try
        {
            var install = new BootstrapperScanner().Resolve(launchSource, customRobloxPath);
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
