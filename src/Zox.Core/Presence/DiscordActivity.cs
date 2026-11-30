using System.Globalization;

namespace Zox.Core.Presence;

/// <summary>One Discord Rich Presence activity. Null start = no elapsed timer.</summary>
public sealed record DiscordActivity(string Details, string State, long? StartedUnix);

/// <summary>
/// Builds the two lines Rich Presence shows, and nothing else.
///
/// No assets are referenced on purpose: an image key only resolves if it exists
/// on the Discord application, and a missing key makes the whole activity fall
/// back to a bare name. Text alone always renders.
/// </summary>
public static class DiscordActivityBuilder
{
    public static DiscordActivity Build(bool robloxRunning, DateTimeOffset sessionStart, TimeSpan today) =>
        robloxRunning
            ? new DiscordActivity(
                "Playing Roblox",
                "Zox · " + Format(today) + " today",
                sessionStart.ToUnixTimeSeconds())
            : new DiscordActivity(
                "In the Zox launcher",
                "Zox · " + Format(today) + " today",
                null);

    /// <summary>"0m", "42m", "3h 07m". Minutes, never seconds — the presence is a glance.</summary>
    public static string Format(TimeSpan time)
    {
        if (time <= TimeSpan.Zero)
            return "0m";

        return time.TotalHours >= 1
            ? string.Format(CultureInfo.InvariantCulture, "{0}h {1:00}m", (int)time.TotalHours, time.Minutes)
            : string.Format(CultureInfo.InvariantCulture, "{0}m", time.Minutes);
    }
}
