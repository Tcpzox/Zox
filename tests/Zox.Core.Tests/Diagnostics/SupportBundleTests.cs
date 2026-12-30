using Zox.Core.Diagnostics;
using Xunit;

namespace Zox.Core.Tests;

public class SupportBundleTests
{
    private static SupportBundleInput Sample(int logLines = 3, int max = 200) => new()
    {
        AppVersion = "0.1.13",
        Now = new DateTimeOffset(2026, 12, 30, 14, 5, 9, TimeSpan.Zero),
        RobloxRunning = true,
        ClientVersion = "version-88aaf40a21dd48a5",
        FlagOffsetCount = 512,
        FlagOffsetSource = "community",
        FlagOffsetTableVersion = "version-88aaf40a21dd48a5",
        StructOffsetCount = 64,
        StructOffsetVersion = "version-88aaf40a21dd48a5",
        StructOffsetsFreshness = "",
        DeviceReport = "Zox device report\nWindows 11 Pro\nZox 0.1.13",
        LogLines = Enumerable.Range(1, logLines).Select(i => $"line {i}").ToList(),
        MaxLogLines = max,
    };

    [Fact]
    public void Bundle_contains_build_offsets_device_and_log_tail()
    {
        string bundle = SupportBundle.Build(Sample());

        Assert.Contains("App: 0.1.13", bundle);
        Assert.Contains("Roblox: running · client version-88aaf40a21dd48a5", bundle);
        Assert.Contains("Flag offsets: 512 entries · source community", bundle);
        Assert.Contains("Struct offsets: 64 keys", bundle);
        Assert.Contains("· fresh", bundle);
        Assert.Contains("--- device ---", bundle);
        Assert.Contains("Windows 11 Pro", bundle);
        Assert.Contains("--- log tail (last 200 lines) ---", bundle);
        Assert.Contains("line 1", bundle);
        Assert.Contains("line 3", bundle);
    }

    [Fact]
    public void Log_tail_is_bounded_to_the_last_N_lines()
    {
        string bundle = SupportBundle.Build(Sample(logLines: 50, max: 10));

        Assert.DoesNotContain("line 40", bundle);
        Assert.Contains("line 41", bundle);
        Assert.Contains("line 50", bundle);
    }

    [Fact]
    public void Missing_values_degrade_to_unknown_and_freshness_note_is_printed()
    {
        string bundle = SupportBundle.Build(new SupportBundleInput
        {
            AppVersion = "",
            RobloxRunning = false,
            ClientVersion = "",
            FlagOffsetSource = "",
            FlagOffsetTableVersion = "",
            StructOffsetVersion = "version-old",
            StructOffsetsFreshness = "Offsets are for version-old, but your client is version-new.",
            DeviceReport = "",
            LogLines = [],
        });

        Assert.Contains("App: unknown", bundle);
        Assert.Contains("Roblox: not running · client unknown", bundle);
        Assert.Contains("Offsets are for version-old, but your client is version-new.", bundle);
        Assert.Contains("(unavailable)", bundle);
        Assert.Contains("(no log lines)", bundle);
    }

    [Fact]
    public void Log_tail_cap_is_clamped()
    {
        string bundle = SupportBundle.Build(Sample(logLines: 5, max: 10_000));
        Assert.Contains($"last {SupportBundle.MaxLogLinesCap} lines", bundle);
    }

    [Fact]
    public void Device_report_has_the_expected_sections_and_no_username()
    {
        DeviceReport report = DeviceReportReader.Read("9.9.9");

        Assert.Contains(report.Rows, r => r.Label == "Windows");
        Assert.Contains(report.Rows, r => r.Label == "CPU");
        Assert.Contains(report.Rows, r => r.Label == "RAM");
        Assert.Contains(report.Rows, r => r.Label == "Zox" && r.Value == "9.9.9");
        Assert.DoesNotContain(Environment.UserName, report.Text,
            StringComparison.OrdinalIgnoreCase);
    }
}
