using System.Text;

namespace Zox.Core.Multi;

/// <summary>
/// Follows the newest Roblox player log incrementally: only bytes appended
/// since the last poll are decoded (capped per poll), so watching for the
/// current place, a disconnect, or a new join costs one small read every poll
/// instead of re-reading a multi-megabyte log. When the newest log changes the
/// follower resets and seeds itself from the tail of the new file.
/// </summary>
public sealed class RobloxLogFollower
{
    private const int SeedTailBytes = 128 * 1024;
    private const int MaxBytesPerPoll = 256 * 1024;
    private const int MaxCarryChars = 16 * 1024;

    private readonly string _logsDirectory;
    private readonly Func<DateTime> _utcNow;
    private readonly RobloxLogIdentity _identity = new();

    private string _path = "";
    private long _offset;
    private string _carry = "";

    public RobloxLogFollower(string? logsDirectory = null, Func<DateTime>? utcNow = null)
    {
        _logsDirectory = string.IsNullOrWhiteSpace(logsDirectory)
            ? RobloxLogParsing.DefaultLogsDirectory
            : logsDirectory;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public RobloxLogIdentity Identity => _identity;

    public string CurrentLogPath => _path;

    /// <summary>Read whatever was appended since the last call and return the identity.</summary>
    public RobloxLogIdentity Poll()
    {
        string? newest = FindNewestPlayerLog();
        if (newest is null)
        {
            ResetState();
            return _identity;
        }

        if (!string.Equals(newest, _path, StringComparison.OrdinalIgnoreCase))
            Seed(newest);

        try
        {
            using var stream = new FileStream(
                _path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            if (stream.Length < _offset)
                Seed(newest);

            if (stream.Length > _offset)
            {
                stream.Seek(_offset, SeekOrigin.Begin);
                int want = (int)Math.Min(MaxBytesPerPoll, stream.Length - _offset);
                var buffer = new byte[want];
                int read = stream.ReadAtLeast(buffer, want, throwOnEndOfStream: false);
                if (read > 0)
                {
                    _offset += read;
                    AbsorbText(_carry + Encoding.UTF8.GetString(buffer, 0, read), keepPartial: true);
                }
            }
        }
        catch
        {
            // The client may still be creating or rotating the file; the next
            // poll picks it up.
        }

        return _identity;
    }

    private string? FindNewestPlayerLog()
    {
        try
        {
            if (!Directory.Exists(_logsDirectory))
                return null;

            string? best = null;
            DateTime bestWrite = DateTime.MinValue;
            DateTime cutoff = _utcNow() - TimeSpan.FromMilliseconds(RobloxLogParsing.MaxLogAgeMs);

            foreach (string path in Directory.EnumerateFiles(_logsDirectory, "*.log"))
            {
                if (!RobloxLogParsing.IsPlayerLogName(Path.GetFileName(path)))
                    continue;
                DateTime write;
                try { write = File.GetLastWriteTimeUtc(path); }
                catch { continue; }
                if (write < cutoff)
                    continue;
                if (best is null || write > bestWrite)
                {
                    best = path;
                    bestWrite = write;
                }
            }
            return best;
        }
        catch
        {
            return null;
        }
    }

    private void ResetState()
    {
        _path = "";
        _offset = 0;
        _carry = "";
        _identity.UserId = null;
        _identity.PlaceId = null;
        _identity.JobId = "";
        _identity.LastJoinUnixMs = null;
        _identity.LastDisconnectUnixMs = null;
    }

    private void Seed(string path)
    {
        ResetState();
        _path = path;
        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long start = Math.Max(0, stream.Length - SeedTailBytes);
            stream.Seek(start, SeekOrigin.Begin);
            var buffer = new byte[stream.Length - start];
            int read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            AbsorbText(Encoding.UTF8.GetString(buffer, 0, read), keepPartial: false);
            _offset = stream.Length;
        }
        catch
        {
            _offset = 0;
        }
    }

    private void AbsorbText(string text, bool keepPartial)
    {
        if (text.Length == 0)
            return;

        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n')
                continue;
            string line = text[start..i].TrimEnd('\r');
            _identity.AbsorbLine(line);
            start = i + 1;
        }

        string tail = start < text.Length ? text[start..] : "";
        if (tail.Length > MaxCarryChars)
            tail = tail[^MaxCarryChars..];
        _carry = keepPartial ? tail : "";
        if (!keepPartial && tail.Length > 0)
            _identity.AbsorbLine(tail.TrimEnd('\r'));
    }
}
