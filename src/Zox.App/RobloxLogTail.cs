using System.IO;
using System.Text;
using Zox.Core.Network;
using Zox.Core.Storage;

namespace Zox.App;

/// <summary>
/// Reads the newest Roblox player log's last "Connecting to ..." line to tell
/// a UDMUX server (a 290 s pulse interval is enough) from a direct RCC server
/// (it gives up after about ten seconds, so the reference pulses every 9.5 s).
/// Unknown is left as UDMUX, the reference's default.
/// </summary>
internal static class RobloxLogTail
{
    private const int TailBytes = 256 * 1024;

    /// <summary>True = direct RCC, false = UDMUX, null = no joining line found.</summary>
    public static bool? TryReadServerKind()
    {
        string directory = AppPaths.Instance.RobloxLogsDir;
        if (!Directory.Exists(directory))
            return null;

        try
        {
            var files = new DirectoryInfo(directory)
                .GetFiles("*.log")
                .Where(f => !f.Name.Contains("CrashHandler", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(3);

            foreach (var file in files)
            {
                string? tail = ReadTail(file.FullName);
                if (tail is null)
                    continue;

                string[] lines = tail.Split('\n');
                for (int index = lines.Length - 1; index >= 0; index--)
                {
                    bool? kind = CharacterDesync.ClassifyConnectingLine(lines[index]);
                    if (kind is not null)
                        return kind;
                }
            }
        }
        catch (Exception ex)
        {
            App.Log.Debug($"desync: could not read the Roblox log - {ex.Message}");
        }

        return null;
    }

    private static string? ReadTail(string path)
    {
        // Roblox keeps the log open for writing; read-only sharing is required.
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length == 0)
            return null;

        long start = Math.Max(0, stream.Length - TailBytes);
        stream.Seek(start, SeekOrigin.Begin);

        var buffer = new byte[stream.Length - start];
        int read = 0;
        while (read < buffer.Length)
        {
            int chunk = stream.Read(buffer, read, buffer.Length - read);
            if (chunk <= 0)
                break;
            read += chunk;
        }

        return Encoding.UTF8.GetString(buffer, 0, read);
    }
}
