using System.Text;
using System.Text.Json;
using Zox.Core.Storage;

namespace Zox.Core.Flags;

/// <summary>
/// Named flag sets — one JSON file per preset under <c>presets/</c>.
///
/// The on-disk shape is deliberately the plain object form
/// (<c>{"FFlagFoo": "true"}</c>) rather than our internal array form, because
/// that is what the Python injector writes. A preset saved here can be dropped
/// straight into the old tool, and one of its presets can be read here.
///
/// <see cref="IsValidName"/> is load-bearing: preset names come from a text box
/// and go straight into a file path, so anything that could escape the presets
/// directory has to be refused rather than sanitised.
/// </summary>
public sealed class PresetStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly string _dir;
    private readonly object _ioLock = new();

    public PresetStore() : this(AppPaths.Instance.PresetsDir) { }

    public PresetStore(string directory)
    {
        _dir = directory;
        try { Directory.CreateDirectory(_dir); } catch { /* surfaced on first use */ }
    }

    /// <summary>Preset names, alphabetically. Unreadable files are skipped.</summary>
    public List<string> List()
    {
        var names = new List<string>();

        try
        {
            lock (_ioLock)
            {
                if (!Directory.Exists(_dir))
                    return names;

                foreach (string file in Directory.EnumerateFiles(_dir, "*.json"))
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (IsValidName(name))
                        names.Add(name);
                }
            }
        }
        catch
        {
            // an unreadable presets folder is not a reason to fail the page
        }

        names.Sort(StringComparer.OrdinalIgnoreCase);
        return names;
    }

    public bool Exists(string name) =>
        IsValidName(name) && File.Exists(PathFor(name));

    /// <summary>Flags in a preset. Unknown or corrupt presets yield an empty list.</summary>
    public List<FlagEntry> Load(string name)
    {
        if (!IsValidName(name))
            return [];

        try
        {
            lock (_ioLock)
            {
                string path = PathFor(name);
                if (!File.Exists(path))
                    return [];
                return FlagsImporter.Parse(File.ReadAllText(path));
            }
        }
        catch
        {
            return [];
        }
    }

    /// <summary>Write a preset atomically, replacing any existing one.</summary>
    public bool Save(string name, IEnumerable<FlagEntry> flags)
    {
        if (!IsValidName(name))
            return false;

        try
        {
            // Dedupe by name so a preset can never hold a flag twice, which
            // would make "load into the engine" ambiguous.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var map = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var flag in flags)
            {
                if (string.IsNullOrWhiteSpace(flag.Name) || !seen.Add(flag.Name))
                    continue;
                map[flag.Name] = flag.Value ?? "";
            }

            string json = JsonSerializer.Serialize(map, JsonOpts);

            lock (_ioLock)
            {
                Directory.CreateDirectory(_dir);
                string path = PathFor(name);
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, path, overwrite: true);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool Delete(string name)
    {
        if (!IsValidName(name))
            return false;

        try
        {
            lock (_ioLock)
            {
                string path = PathFor(name);
                if (!File.Exists(path))
                    return false;
                File.Delete(path);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Copy a preset out to a file the user picks, for sharing or backup.
    /// The bytes are the same plain flag object the presets folder holds, so
    /// the exported file is readable by Zox and by the old injector alike.
    /// Returns null on success, or a sentence describing the failure.
    /// </summary>
    public string? Export(string name, string destinationPath)
    {
        if (!IsValidName(name))
            return "That preset name cannot be used.";
        if (string.IsNullOrWhiteSpace(destinationPath))
            return "No export file was chosen.";

        try
        {
            lock (_ioLock)
            {
                string source = PathFor(name);
                if (!File.Exists(source))
                    return $"The preset {name} does not exist.";

                string text = File.ReadAllText(source);
                if (FlagsImporter.Parse(text).Count == 0)
                    return $"The preset {name} has no readable flags.";

                string? dir = Path.GetDirectoryName(Path.GetFullPath(destinationPath));
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(destinationPath, text);
            }
            return null;
        }
        catch (Exception ex)
        {
            return $"Could not export {name}: {ex.Message}";
        }
    }

    /// <summary>
    /// Read a preset file from anywhere on disk and save it into this store.
    /// The saved name comes from <paramref name="preferredName"/> or the file
    /// name, sanitised with <see cref="SanitizeName"/>, and gets " (2)", " (3)"…
    /// appended rather than overwriting an existing preset. Returns the saved
    /// name (null on failure) plus a sentence for the status line.
    /// </summary>
    public (string? Name, string Message) Import(string sourcePath, string? preferredName = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
                return (null, "That preset file does not exist.");

            List<FlagEntry> flags = FlagsImporter.Parse(File.ReadAllText(sourcePath));
            if (flags.Count == 0)
                return (null, "No flags were found in that file.");

            string baseName = SanitizeName(
                string.IsNullOrWhiteSpace(preferredName)
                    ? Path.GetFileNameWithoutExtension(sourcePath)
                    : preferredName);
            if (baseName.Length == 0)
                baseName = "Imported preset";

            string name = baseName;
            for (int n = 2; Exists(name) && n < 1000; n++)
                name = $"{baseName} ({n})";

            if (!Save(name, flags))
                return (null, $"Could not write the preset {name}.");

            return (name, $"Imported {flags.Count:N0} flag(s) as {name}.");
        }
        catch (Exception ex)
        {
            return (null, $"Could not import that file: {ex.Message}");
        }
    }

    /// <summary>
    /// Turn an arbitrary file or preset name into one <see cref="IsValidName"/>
    /// accepts: every character outside the allowed set becomes '-', runs of
    /// dots are collapsed, and the result is trimmed to 64 characters.
    /// </summary>
    public static string SanitizeName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";

        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw.Trim())
        {
            bool ok = char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' or '(' or ')';
            sb.Append(ok ? c : '-');
        }

        string s = sb.ToString().Trim();
        while (s.Contains("..", StringComparison.Ordinal))
            s = s.Replace("..", ".", StringComparison.Ordinal);
        if (s.Length > 64)
            s = s[..64].Trim();
        if (s is "." or "..")
            return "";
        return IsValidName(s) ? s : "";
    }

    /// <summary>Path a preset would be written to. Public so the UI can show it.</summary>
    public string PathFor(string name) =>
        Path.Combine(_dir, name.Trim() + ".json");

    /// <summary>
    /// Reject anything that could turn a preset name into a path outside the
    /// presets folder: separators, drive letters, dots, reserved characters.
    /// </summary>
    public static bool IsValidName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        string trimmed = name.Trim();

        if (trimmed.Length > 64)
            return false;

        // "." and ".." would resolve to the folder itself or its parent.
        if (trimmed is "." or "..")
            return false;

        foreach (char c in trimmed)
        {
            bool ok = char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' or '(' or ')';
            if (!ok)
                return false;
        }

        // A dot is fine inside a name, but not as the whole extension dance.
        return !trimmed.Contains("..", StringComparison.Ordinal);
    }
}