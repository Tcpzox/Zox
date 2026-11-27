using System.Globalization;
using System.Text;
using System.Text.Json;
using Zox.Core.Flags;

namespace Zox.Core.Launch;

/// <summary>
/// Writes the saved flag list into the install's
/// <c>ClientSettings\ClientAppSettings.json</c>.
///
/// This is the launch-time half of flag support. Injection writes into a
/// running process and has to win a fight with the client's own setters;
/// this file is read by the client at startup, so the values are simply there
/// before any of that begins — and it works for a build whose offset table is
/// stale, which is the case where injection can do nothing at all.
///
/// The JSON is TYPED, not stringified: Roblox reads <c>"FFlagFoo": true</c>
/// and <c>"DFIntBar": 60</c>, and a quoted "true" is ignored. The type comes
/// from the flag name first (see <see cref="FlagTypes.TypeForName"/>), so an
/// entry imported as <c>{"FFlagFoo": 1}</c> still writes a boolean.
/// </summary>
public static class ClientAppSettings
{
    public const string FolderName = "ClientSettings";
    public const string FileName = "ClientAppSettings.json";

    /// <summary>Suffix of the copy taken before the first overwrite.</summary>
    public const string BackupSuffix = ".zox-backup";

    /// <summary>Full path of the launch flag file for an install folder.</summary>
    public static string PathFor(string installDirectory) =>
        Path.Combine(installDirectory, FolderName, FileName);

    /// <summary>Full path of the launch flag file for a resolved install.</summary>
    public static string PathFor(RobloxInstall install) =>
        PathFor(install.InstallDirectory);

    /// <summary>True when the install already carries a launch flag file.</summary>
    public static bool Exists(RobloxInstall install) => File.Exists(PathFor(install));

    /// <summary>
    /// Serialize the list as the typed object Roblox reads. Entries whose
    /// value cannot be represented in their declared type are skipped rather
    /// than written as a wrong type — a silently inverted flag is worse than
    /// a missing one.
    /// </summary>
    public static string ToJson(IEnumerable<FlagEntry> entries) =>
        Build(entries, out _);

    private static string Build(IEnumerable<FlagEntry> entries, out int written)
    {
        written = 0;
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
               {
                   Indented = true,
               }))
        {
            writer.WriteStartObject();

            // Last duplicate wins in the list order, but only once in the
            // file: JSON with a repeated key is not something to hand a game.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var entry in entries)
            {
                if (string.IsNullOrWhiteSpace(entry.Name) || !seen.Add(entry.Name))
                    continue;
                if (!TryWriteTyped(writer, entry))
                    continue;
                written++;
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static bool TryWriteTyped(Utf8JsonWriter writer, FlagEntry entry)
    {
        string value = (entry.Value ?? "").Trim();

        switch (entry.Type)
        {
            case "bool":
                if (!TryParseBool(value, out bool b))
                    return false;
                writer.WriteBoolean(entry.Name, b);
                return true;

            case "int":
                if (!TryParseInt(value, out int i))
                    return false;
                writer.WriteNumber(entry.Name, i);
                return true;

            case "float":
                if (!float.TryParse(value, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out float f)
                    || float.IsNaN(f) || float.IsInfinity(f))
                    return false;
                writer.WriteNumber(entry.Name, f);
                return true;

            default:
                writer.WriteString(entry.Name, entry.Value ?? "");
                return true;
        }
    }

    private static bool TryParseBool(string value, out bool result)
    {
        switch (value.ToLowerInvariant())
        {
            case "true" or "1":
                result = true;
                return true;
            case "false" or "0":
                result = false;
                return true;
            default:
                result = false;
                return false;
        }
    }

    private static bool TryParseInt(string value, out int result)
    {
        if (int.TryParse(value, out result))
            return true;

        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && long.TryParse(value[2..], NumberStyles.HexNumber,
                CultureInfo.InvariantCulture, out long hex)
            && hex is >= int.MinValue and <= int.MaxValue)
        {
            result = (int)hex;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Write the list into the install. The first overwrite keeps a
    /// <c>.zox-backup</c> copy, so <see cref="Restore"/> can put the machine
    /// back the way it was.
    /// </summary>
    public static bool Write(RobloxInstall install,
        IEnumerable<FlagEntry> entries, out string message)
    {
        string path = PathFor(install);

        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (dir is not null)
                Directory.CreateDirectory(dir);

            if (File.Exists(path))
            {
                string backup = path + BackupSuffix;
                if (!File.Exists(backup))
                    File.Copy(path, backup);
            }

            string json = Build(entries, out int written);

            // Atomic: a half-written ClientAppSettings.json is a file the
            // client may read as empty and start with every flag off.
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tmp, path, overwrite: true);

            message = written == 0
                ? $"No usable flags — wrote an empty {FileName} to {path}"
                : $"Wrote {written} flag(s) to {path}";
            return true;
        }
        catch (Exception ex)
        {
            message = $"Could not write {FileName}: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Put the pre-Zox file back (or remove ours when there was none).
    /// </summary>
    public static bool Restore(RobloxInstall install, out string message)
    {
        string path = PathFor(install);
        string backup = path + BackupSuffix;

        try
        {
            if (File.Exists(backup))
            {
                File.Move(backup, path, overwrite: true);
                message = $"Restored the previous {FileName} in {install.InstallDirectory}";
                return true;
            }

            if (File.Exists(path))
            {
                File.Delete(path);
                message = $"Removed {FileName} from {install.InstallDirectory}";
                return true;
            }

            message = "No launch flag file to restore.";
            return false;
        }
        catch (Exception ex)
        {
            message = $"Could not restore {FileName}: {ex.Message}";
            return false;
        }
    }
}
