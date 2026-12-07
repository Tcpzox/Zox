using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Zox.Core.Proxy;

/// <summary>
/// The hosts-file half of the flag proxy.
///
/// Every line this adds ends with <see cref="Marker"/>, and removal deletes
/// exactly those lines. That matters: the hosts file belongs to the machine,
/// not to Zox, and a "restore the file from a backup" approach would silently
/// undo whatever else changed while the proxy was running.
/// </summary>
public static class HostsFile
{
    public const string Marker = "# Zox flag proxy";

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "drivers", "etc", "hosts");

    /// <summary>
    /// Hosts the PLAYER's settings are served from. Exactly one, on purpose.
    ///
    /// WHY NOT THE API HOST. The client reads its settings from the CDN
    /// (<c>/v2/settings/application/PCDesktopClient</c>). The bare API host,
    /// <c>clientsettings.roblox.com</c>, is what the BOOTSTRAPPER and the desktop
    /// app shell use at launch. A hosts-file hijack is machine-wide, so adding
    /// it sent the bootstrapper's own launch-time fetch to a proxy whose
    /// certificate it was never told to trust — the launch failed before the
    /// game existed, which is the "Roblox won't start with the proxy on"
    /// report. Other Roblox tooling learned the same lesson the hard way:
    /// "keep Roblox's critical bootstrap hosts direct".
    ///
    /// Only names that actually resolve belong here: an earlier list also had
    /// <c>clientsettingsapi.roblox.com</c> and <c>clientsettings.rbxcdn.com</c>,
    /// which do not exist, and hijacking a name with no upstream can only turn
    /// a working fetch into a failure.
    /// </summary>
    public static readonly string[] DefaultHosts =
    [
        "clientsettingscdn.roblox.com",
    ];

    /// <summary>
    /// Point every host at 127.0.0.1. Existing Zox lines are replaced, not
    /// duplicated, so running this twice is harmless.
    /// </summary>
    public static bool TryApply(string hostsPath, IEnumerable<string> hosts, out string error)
    {
        error = "";
        try
        {
            string text = File.Exists(hostsPath) ? File.ReadAllText(hostsPath) : "";

            var builder = new StringBuilder();
            foreach (string line in text.Split('\n'))
            {
                string trimmed = line.TrimEnd('\r');
                if (trimmed.TrimEnd().EndsWith(Marker, StringComparison.Ordinal))
                    continue;
                builder.Append(trimmed).Append("\r\n");
            }

            if (builder.Length > 0 && !builder.ToString().EndsWith("\r\n", StringComparison.Ordinal))
                builder.Append("\r\n");

            foreach (string host in hosts)
            {
                if (string.IsNullOrWhiteSpace(host))
                    continue;
                builder.Append($"127.0.0.1 {host.Trim()} {Marker}\r\n");
            }

            WriteAtomically(hostsPath, builder.ToString());
            return true;
        }
        catch (Exception ex)
        {
            error = $"hosts: {ex.Message}";
            return false;
        }
    }

    /// <summary>Remove every line this added. Touches nothing else.</summary>
    public static bool TryRemove(string hostsPath, out string error)
    {
        error = "";
        try
        {
            if (!File.Exists(hostsPath))
                return true;

            var builder = new StringBuilder();
            foreach (string line in File.ReadAllText(hostsPath).Split('\n'))
            {
                string trimmed = line.TrimEnd('\r');
                if (trimmed.TrimEnd().EndsWith(Marker, StringComparison.Ordinal))
                    continue;
                builder.Append(trimmed).Append("\r\n");
            }

            WriteAtomically(hostsPath, builder.ToString());
            return true;
        }
        catch (Exception ex)
        {
            error = $"hosts: {ex.Message}";
            return false;
        }
    }

    /// <summary>True while any Zox line is present — a leftover from a crash.</summary>
    public static bool IsApplied(string hostsPath)
    {
        try
        {
            return File.Exists(hostsPath) &&
                   File.ReadAllText(hostsPath).Contains(Marker, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static void WriteAtomically(string path, string content)
    {
        string tmp = path + ".zox.tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>
/// Roblox's bundled trust store (<c>ssl\cacert.pem</c> inside the client's
/// version folder). The proxy's CA is inserted between two markers so removal
/// is exact and leaves Roblox's own bundle byte-for-byte intact.
/// </summary>
public static class CacertPatcher
{
    public const string StartMarker = "# --- Zox Proxy CA Start ---";
    public const string EndMarker = "# --- Zox Proxy CA End ---";

    /// <summary>
    /// Every <c>ssl\cacert.pem</c> under the official Roblox install root.
    ///
    /// The proxy that patched these is gone (the client refuses a locally
    /// signed certificate, so it could never work), but a machine that ran it
    /// can still carry the block — this is how startup finds and removes it.
    /// </summary>
    public static IEnumerable<string> FindInstalled()
    {
        string versions = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Roblox", "Versions");

        if (!Directory.Exists(versions))
            yield break;

        string[] dirs;
        try
        {
            dirs = Directory.GetDirectories(versions, "version-*");
        }
        catch (Exception)
        {
            yield break;
        }

        foreach (string dir in dirs)
        {
            string path = Path.Combine(dir, "ssl", "cacert.pem");
            if (File.Exists(path))
                yield return path;
        }
    }

    public static bool TryPatch(string path, string caPem, out string error)
    {
        error = "";
        try
        {
            if (!File.Exists(path))
            {
                error = "cacert.pem not found";
                return false;
            }

            string body = Strip(File.ReadAllText(path));
            string pem = caPem.Trim();

            string patched = body.TrimEnd() + "\r\n\r\n" +
                             $"{StartMarker}\r\n{pem}\r\n{EndMarker}\r\n";

            File.WriteAllText(path, patched, new UTF8Encoding(false));
            return true;
        }
        catch (Exception ex)
        {
            error = $"cacert: {ex.Message}";
            return false;
        }
    }

    public static bool TryUnpatch(string path, out string error)
    {
        error = "";
        try
        {
            if (!File.Exists(path))
                return true;

            string text = File.ReadAllText(path);
            if (!text.Contains(StartMarker, StringComparison.Ordinal))
                return true;

            File.WriteAllText(path, Strip(text), new UTF8Encoding(false));
            return true;
        }
        catch (Exception ex)
        {
            error = $"cacert: {ex.Message}";
            return false;
        }
    }

    public static bool IsPatched(string path)
    {
        try
        {
            return File.Exists(path) &&
                   File.ReadAllText(path).Contains(StartMarker, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Remove our block, keeping everything Roblox shipped.</summary>
    private static string Strip(string text)
    {
        int start = text.IndexOf(StartMarker, StringComparison.Ordinal);
        if (start < 0)
            return text;

        int end = text.IndexOf(EndMarker, start, StringComparison.Ordinal);
        if (end < 0)
            return text;                       // half-written block: leave it alone

        end += EndMarker.Length;
        // Swallow the line break after the block so repeated patch cycles do
        // not accumulate blank lines.
        while (end < text.Length && (text[end] == '\r' || text[end] == '\n'))
            end++;

        return (text[..start].TrimEnd() + "\r\n").TrimStart('\r', '\n');
    }
}

/// <summary>
/// Rewrites <c>applicationSettings</c> inside a settings JSON document.
///
/// A flag the server already publishes is overwritten under its own name; a
/// flag that is absent is tried under every known prefix before being added
/// bare. The prefix matters: the settings API keys flags by their full name
/// ("FFlagCameraXX"), not by the short alias the UI shows.
/// </summary>
public static class FlagRewriter
{
    public static readonly string[] Prefixes =
    [
        "DFFlag", "FFlag", "DFInt", "FInt", "DFFloat", "FFloat",
        "DFString", "FString", "DFLog", "FLog", "SFString", "SFFlag",
        "SFInt", "SFFloat", "GFFlag",
    ];

    /// <summary>
    /// Parse once and mutate that one tree. Returns the mutated document, or
    /// null when it is not a settings document — the original body must then be
    /// relayed untouched.
    /// </summary>
    private static (JsonObject Root, int Applied)? Mutate(string json,
        IReadOnlyDictionary<string, string> flags)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }

        if (root is not JsonObject obj ||
            obj["applicationSettings"] is not JsonObject settings)
            return null;

        int applied = 0;
        foreach (var (name, value) in flags)
        {
            if (string.IsNullOrWhiteSpace(name))
                continue;

            if (settings.ContainsKey(name))
            {
                settings[name] = Coerce(settings[name], value);
                applied++;
                continue;
            }

            bool matched = false;
            foreach (string prefix in Prefixes)
            {
                string key = prefix + name;
                if (!settings.ContainsKey(key))
                    continue;
                settings[key] = Coerce(settings[key], value);
                applied++;
                matched = true;
                break;
            }

            if (!matched)
            {
                settings[name] = Coerce(null, value);
                applied++;
            }
        }

        return (obj, applied);
    }

    /// <summary>
    /// Keep the JSON TYPE the document already uses for a key.
    ///
    /// The settings API and the on-disk cache express integer and boolean flags
    /// as JSON numbers and booleans, not as strings. Writing a bare string over
    /// a number is a value the client can fail to apply — and it made the cache
    /// watchdog believe a numeric flag had drifted on every pass, so all 178
    /// flags were rewritten every two seconds for the life of the process.
    /// </summary>
    private static JsonNode Coerce(JsonNode? existing, string value)
    {
        if (existing is JsonValue current)
        {
            if (current.TryGetValue(out bool _) && bool.TryParse(value.Trim(), out bool flag))
                return JsonValue.Create(flag);

            if (current.TryGetValue(out double _) &&
                double.TryParse(value.Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double number))
                return JsonValue.Create(number);
        }

        return JsonValue.Create(value);
    }

    /// <summary>How many flags this document accepts, or -1 when it is not a
    /// settings document.</summary>
    public static int Rewrite(string json, IReadOnlyDictionary<string, string> flags) =>
        Mutate(json, flags)?.Applied ?? -1;

    /// <summary>Rewrite and return the new document, or null when it was not a
    /// settings document.</summary>
    public static string? RewriteDocument(string json,
        IReadOnlyDictionary<string, string> flags) =>
        Mutate(json, flags)?.Root.ToJsonString();

    /// <summary>
    /// Rewrite raw UTF-8 body bytes. Returns null when the body should be
    /// relayed untouched (not JSON, not a settings document, or empty).
    /// </summary>
    public static byte[]? RewriteBody(byte[] body, IReadOnlyDictionary<string, string> flags,
        out int applied)
    {
        applied = -1;
        if (body.Length == 0 || flags.Count == 0)
            return null;

        int brace = Array.IndexOf(body, (byte)'{');
        if (brace < 0)
            return null;

        string json;
        try
        {
            json = Encoding.UTF8.GetString(body);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }

        var mutated = Mutate(json, flags);
        if (mutated is null)
            return null;

        applied = mutated.Value.Applied;
        return Encoding.UTF8.GetBytes(mutated.Value.Root.ToJsonString());
    }
}

/// <summary>
/// Roblox's on-disk settings cache, <c>%TEMP%\Roblox\cache\flag_cache.dat</c>.
///
/// Format, as observed: <c>[i32 headerLength][headerLength bytes][0x00][JSON]</c>.
/// Roblox writes this so it can boot offline, and it REWRITES it on clean
/// shutdown — which is why the proxy keeps re-priming it rather than once.
/// </summary>
public static class RobloxFlagCache
{
    public static string DefaultPath =>
        Path.Combine(Path.GetTempPath(), "Roblox", "cache", "flag_cache.dat");

    /// <summary>Read the cached settings map, or null when the file is not the
    /// expected shape. Never throws.</summary>
    public static IReadOnlyDictionary<string, string>? ReadSettings(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;

            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length < 8)
                return null;

            int headerLength = BitConverter.ToInt32(bytes, 0);
            if (headerLength < 0 || headerLength > 4096)
                return null;

            int jsonStart = 4 + headerLength + 1;
            if (jsonStart >= bytes.Length)
                return null;

            string json = Encoding.UTF8.GetString(bytes, jsonStart, bytes.Length - jsonStart);
            var node = JsonNode.Parse(json);
            if (node is not JsonObject obj || obj["applicationSettings"] is not JsonObject settings)
                return null;

            // Every JSON value is read, not only strings: a boolean or integer
            // flag is stored as a JSON bool/number, and dropping those made the
            // watchdog think they were missing and re-prime the whole cache
            // every two seconds.
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, value) in settings)
            {
                if (value is not JsonValue v)
                    continue;

                if (v.TryGetValue(out string? text) && text is not null)
                    map[key] = text;
                else if (v.TryGetValue(out bool flag))
                    map[key] = flag ? "true" : "false";
                else if (v.TryGetValue(out double number))
                    map[key] = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            return map;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Write the flags into the cache, preserving the header verbatim. Returns
    /// how many keys were applied, or -1 when the file is unusable.
    ///
    /// The file is usually ReadOnly; writing clears the attribute, replaces the
    /// file atomically and puts the attribute back, so a crashed write cannot
    /// leave Roblox with a truncated cache.
    /// </summary>
    public static int TryRewrite(string path, IReadOnlyDictionary<string, string> flags)
    {
        try
        {
            if (!File.Exists(path))
                return -1;

            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length < 8)
                return -1;

            int headerLength = BitConverter.ToInt32(bytes, 0);
            if (headerLength < 0 || headerLength > 4096)
                return -1;

            int jsonStart = 4 + headerLength + 1;
            if (jsonStart >= bytes.Length)
                return -1;

            string json = Encoding.UTF8.GetString(bytes, jsonStart, bytes.Length - jsonStart);
            int applied = FlagRewriter.Rewrite(json, flags);
            string? rewritten = FlagRewriter.RewriteDocument(json, flags);
            if (applied < 0 || rewritten is null)
                return -1;

            byte[] payload = Encoding.UTF8.GetBytes(rewritten);
            byte[] output = new byte[jsonStart + payload.Length];
            Buffer.BlockCopy(bytes, 0, output, 0, jsonStart);
            Buffer.BlockCopy(payload, 0, output, jsonStart, payload.Length);

            var attributes = File.GetAttributes(path);
            bool wasReadOnly = attributes.HasFlag(FileAttributes.ReadOnly);
            if (wasReadOnly)
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);

            try
            {
                string tmp = path + ".zox.tmp";
                File.WriteAllBytes(tmp, output);
                File.Move(tmp, path, overwrite: true);
            }
            finally
            {
                if (wasReadOnly)
                    File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
            }

            return applied;
        }
        catch
        {
            return -1;
        }
    }

    /// <summary>Watchdog test: true when a configured flag is missing or has
    /// drifted in the cache file.</summary>
    public static bool NeedsPrime(string path, IReadOnlyDictionary<string, string> flags)
    {
        var settings = ReadSettings(path);
        if (settings is null)
            return false;                      // no cache to prime, not drift

        foreach (var (name, value) in flags)
        {
            if (settings.TryGetValue(name, out string? existing))
            {
                if (existing != value)
                    return true;
                continue;
            }

            bool prefixed = false;
            foreach (string prefix in FlagRewriter.Prefixes)
            {
                if (settings.TryGetValue(prefix + name, out string? prefixedValue))
                {
                    prefixed = true;
                    if (prefixedValue != value)
                        return true;
                    break;
                }
            }

            if (!prefixed)
                return true;
        }

        return false;
    }
}
