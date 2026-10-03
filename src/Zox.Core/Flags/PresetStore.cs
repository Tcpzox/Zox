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