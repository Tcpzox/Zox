using System.Globalization;

namespace Zox.Core.Multi;

/// <summary>
/// Thread id and derived start time from the first data line of a Roblox
/// player log: <c>timestamp,elapsed,threadHex,level,...</c>.
/// </summary>
public readonly record struct RobloxLogHeader(uint ThreadId, long OriginUnixMs);

/// <summary>
/// Account, place and server as last reported by one Roblox client log
/// (<c>%LOCALAPPDATA%\Roblox\logs\*_Player_*_last.log</c>). The parser is pure
/// and line-oriented so the log formats can be tested without Roblox.
/// </summary>
public sealed class RobloxLogIdentity
{
    /// <summary>A teleport logs the new join before the old server finishes disconnecting.</summary>
    public const long TeleportGraceMs = 8_000;

    public long? UserId { get; set; }
    public long? PlaceId { get; set; }
    public string JobId { get; set; } = "";
    public long? LastJoinUnixMs { get; set; }
    public long? LastDisconnectUnixMs { get; set; }

    public bool IsDisconnected =>
        LastDisconnectUnixMs is { } disconnected &&
        (LastJoinUnixMs is not { } joined || disconnected - joined > TeleportGraceMs);

    public bool IsInServer => PlaceId is > 0 && JobId.Length > 0 && !IsDisconnected;

    public void AbsorbLine(string line)
    {
        if (string.IsNullOrEmpty(line))
            return;
        bool hasTimestamp = RobloxLogParsing.TryParseLinePrefix(line, out long timestampMs, out _, out _);

        if (line.Contains("[FLog::GameJoinLoadTime]", StringComparison.Ordinal))
        {
            if (RobloxLogParsing.DigitsAfter(line, "userid:") is long userId)
                UserId = userId;
            if (RobloxLogParsing.DigitsAfter(line, "placeid:") is long placeId)
                PlaceId = placeId;
            if (hasTimestamp)
                LastJoinUnixMs = timestampMs;
            return;
        }

        const string joiningMarker = "! Joining game '";
        int markerAt = line.IndexOf(joiningMarker, StringComparison.Ordinal);
        if (markerAt >= 0)
        {
            string rest = line[(markerAt + joiningMarker.Length)..];
            int end = rest.IndexOf('\'');
            if (end > 0)
            {
                string job = rest[..end].Trim();
                if (job.Length > 0)
                    JobId = job;
                if (RobloxLogParsing.DigitsAfter(rest[end..], "' place ") is long placeId)
                    PlaceId = placeId;
            }
            if (hasTimestamp)
                LastJoinUnixMs = timestampMs;
            return;
        }

        if (line.Contains("joinScriptUrl", StringComparison.Ordinal))
        {
            long? userId = RobloxLogParsing.DigitsAfter(line, "\"UserId\"%3a")
                           ?? RobloxLogParsing.DigitsAfter(line, "\"UserId\":")
                           ?? RobloxLogParsing.DigitsAfter(line, "%22UserId%22%3a")
                           ?? RobloxLogParsing.DigitsAfter(line, "%22UserId%22%3A");
            if (userId is not null)
                UserId = userId;
            return;
        }

        if (hasTimestamp &&
            (line.Contains("Client:Disconnect", StringComparison.Ordinal) ||
             line.Contains("Time to disconnect replication data", StringComparison.Ordinal)))
        {
            LastDisconnectUnixMs = timestampMs;
        }
    }

    public void Absorb(string text)
    {
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
            AbsorbLine(line);
    }
}

/// <summary>Pure helpers for Roblox log names, headers and field extraction.</summary>
public static class RobloxLogParsing
{
    public const long MaxLogAgeMs = 24 * 60 * 60 * 1000;

    /// <summary><c>..._Player_&lt;HEX&gt;_last.log</c>, excluding CrashHandler logs.</summary>
    public static bool IsPlayerLogName(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return false;
        return name.EndsWith("_last.log", StringComparison.OrdinalIgnoreCase)
               && name.Contains("_Player_", StringComparison.Ordinal)
               && !name.Contains("CrashHandler", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>UTC start time encoded in the log file name, to the second.</summary>
    public static long? PlayerLogNameStartedUnixMs(string? name)
    {
        if (!IsPlayerLogName(name))
            return null;
        int marker = name!.IndexOf("_Player_", StringComparison.Ordinal);
        if (marker <= 0)
            return null;
        string before = name[..marker];
        int sep = before.LastIndexOf('_');
        if (sep < 0)
            return null;
        string stamp = before[(sep + 1)..];
        if (stamp.Length != 16 || stamp[^1] != 'Z')
            return null;
        if (!DateTime.TryParseExact(
                stamp,
                "yyyyMMdd'T'HHmmss'Z'",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTime utc))
            return null;
        return new DateTimeOffset(utc).ToUnixTimeMilliseconds();
    }

    /// <summary>Parse the first data line of a player log that carries a timestamp.</summary>
    public static RobloxLogHeader? ParseLogHeader(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return null;
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            if (!TryParseLinePrefix(line, out long timestampMs, out double elapsedSeconds, out uint threadId))
                continue;
            long origin = timestampMs - (long)Math.Round(elapsedSeconds * 1000.0);
            return new RobloxLogHeader(threadId, origin);
        }
        return null;
    }

    /// <summary>Parse <c>timestamp,elapsed,threadHex,...</c> from the start of a log line.</summary>
    public static bool TryParseLinePrefix(
        string line, out long timestampUnixMs, out double elapsedSeconds, out uint threadId)
    {
        timestampUnixMs = 0;
        elapsedSeconds = 0;
        threadId = 0;
        if (string.IsNullOrEmpty(line))
            return false;

        int first = line.IndexOf(',');
        if (first <= 0)
            return false;
        int second = line.IndexOf(',', first + 1);
        if (second <= first + 1)
            return false;
        int third = line.IndexOf(',', second + 1);
        if (third <= second + 1)
            return false;

        ReadOnlySpan<char> timestamp = line.AsSpan(0, first).Trim();
        ReadOnlySpan<char> elapsed = line.AsSpan(first + 1, second - first - 1).Trim();
        ReadOnlySpan<char> thread = line.AsSpan(second + 1, third - second - 1).Trim();

        if (!DateTimeOffset.TryParse(
                timestamp,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset parsed))
            return false;
        if (!double.TryParse(elapsed, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) ||
            !double.IsFinite(seconds) || seconds < 0)
            return false;
        if (thread.Length is 0 or > 8)
            return false;
        if (!uint.TryParse(thread, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint tid))
            return false;

        timestampUnixMs = parsed.ToUnixTimeMilliseconds();
        elapsedSeconds = seconds;
        threadId = tid;
        return true;
    }

    /// <summary>First positive decimal integer right after <paramref name="marker"/>.</summary>
    public static long? DigitsAfter(string? line, string marker)
    {
        if (string.IsNullOrEmpty(line) || string.IsNullOrEmpty(marker))
            return null;
        int at = line.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0)
            return null;
        int start = at + marker.Length;
        int end = start;
        while (end < line.Length && char.IsAsciiDigit(line[end]))
            end++;
        int digits = end - start;
        if (digits == 0 || digits > 19)
            return null;
        if (!long.TryParse(line.AsSpan(start, digits), NumberStyles.None, CultureInfo.InvariantCulture, out long value) ||
            value <= 0)
            return null;
        return value;
    }

    /// <summary>The Roblox player-log folder for the current Windows profile.</summary>
    public static string DefaultLogsDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Roblox",
            "logs");
}
