using System.Text;

namespace Zox.Core.Diagnostics;

/// <summary>Everything the support bundle prints. Built by the caller so the
/// formatter stays pure and testable without a live Roblox or WPF app.</summary>
public sealed record SupportBundleInput
{
    public string AppVersion { get; init; } = "?";
    public DateTimeOffset Now { get; init; } = DateTimeOffset.Now;
    public bool RobloxRunning { get; init; }
    public string ClientVersion { get; init; } = "";
    public int FlagOffsetCount { get; init; }
    public string FlagOffsetSource { get; init; } = "";
    public string FlagOffsetTableVersion { get; init; } = "";
    public int StructOffsetCount { get; init; }
    public string StructOffsetVersion { get; init; } = "";
    /// <summary>Empty when the struct table matches the installed client;
    /// otherwise the one-line freshness note shown on the Offsets banners.</summary>
    public string StructOffsetsFreshness { get; init; } = "";
    public string DeviceReport { get; init; } = "";
    public IReadOnlyList<string> LogLines { get; init; } = [];
    public int MaxLogLines { get; init; } = 200;
}

/// <summary>
/// One-paste support bundle: app and client build, both offset tables with
/// freshness, the device report, and the tail of the log. No telemetry, no
/// upload — the user copies it themselves. Everything in it is already visible
/// in the app's own pages.
/// </summary>
public static class SupportBundle
{
    public const int DefaultMaxLogLines = 200;
    public const int MaxLogLinesCap = 500;

    public static string Build(SupportBundleInput input)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Zox support bundle");
        sb.AppendLine($"Time: {input.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"App: {Value(input.AppVersion)}");
        sb.AppendLine($"Roblox: {(input.RobloxRunning ? "running" : "not running")} · client {ClientLabel(input.ClientVersion)}");

        sb.AppendLine(
            $"Flag offsets: {input.FlagOffsetCount} entries · source {Value(input.FlagOffsetSource)}" +
            $" · table for {Value(input.FlagOffsetTableVersion)}");

        string freshness = input.StructOffsetsFreshness.Trim();
        sb.AppendLine(
            $"Struct offsets: {input.StructOffsetCount} keys · table for {Value(input.StructOffsetVersion)}" +
            $" · {(freshness.Length == 0 ? "fresh" : freshness)}");

        string device = input.DeviceReport.Trim();
        sb.AppendLine("--- device ---");
        sb.AppendLine(device.Length > 0 ? device : "(unavailable)");

        int limit = Math.Clamp(input.MaxLogLines, 1, MaxLogLinesCap);
        sb.AppendLine($"--- log tail (last {limit} lines) ---");
        int start = Math.Max(0, input.LogLines.Count - limit);
        bool any = false;
        for (int i = start; i < input.LogLines.Count; i++)
        {
            sb.AppendLine(input.LogLines[i].TrimEnd('\r'));
            any = true;
        }
        if (!any)
            sb.AppendLine("(no log lines)");

        return sb.ToString();
    }

    private static string ClientLabel(string clientVersion) =>
        string.IsNullOrWhiteSpace(clientVersion) ? "unknown" : clientVersion.Trim();

    private static string Value(string? text) =>
        string.IsNullOrWhiteSpace(text) ? "unknown" : text.Trim();
}
