using System.Text.Json;
using Zox.Core.Storage;

namespace Zox.Core.Flags;

/// <summary>
/// Flags the user never wants written, persisted to blacklist.json as a plain
/// JSON array of names.
///
/// This is a skip list, not a second flag list: a name here makes
/// <c>InjectionService</c> leave that flag out of every run (manual, quick and
/// auto-inject). Removing the name lets it inject again — the flag keeps its
/// value and type in flags.json the whole time.
///
/// Case-insensitive, like every other flag lookup in the app. The first
/// spelling wins for display; the set comparison does not care.
/// </summary>
public sealed class BlacklistStore
{
    /// <summary>The one blacklist the UI shares. Tests build their own with a path.</summary>
    public static BlacklistStore Shared { get; } = new();

    /// <summary>Why a skipped flag was skipped, shown in the table's Detail tooltip.</summary>
    public const string SkipDetail =
        "blacklisted — remove it in the Blacklist tab to inject";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
    };

    private readonly string _path;
    private readonly object _ioLock = new();
    private readonly HashSet<string> _set = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _ordered = [];

    public string Path => _path;

    public BlacklistStore(string path)
    {
        _path = path;
        Load();
    }

    public BlacklistStore() : this(AppPaths.Instance.BlacklistFile)
    {
    }

    /// <summary>Names in the order they were blacklisted, for the page's table.</summary>
    public IReadOnlyList<string> Names
    {
        get { lock (_ioLock) return _ordered.ToArray(); }
    }

    public int Count
    {
        get { lock (_ioLock) return _ordered.Count; }
    }

    /// <summary>
    /// True when the flag is blacklisted. Locked because injection runs on a
    /// background thread while the page mutates the list on the UI thread.
    /// </summary>
    public bool Contains(string? name)
    {
        string key = Normalize(name);
        if (key.Length == 0)
            return false;

        lock (_ioLock)
            return _set.Contains(key);
    }

    /// <summary>
    /// Add one name. Returns false for blank input or a name already listed.
    /// Does not save; the UI saves with the page so a bulk operation is one write.
    /// </summary>
    public bool Add(string? name)
    {
        string key = Normalize(name);
        if (key.Length == 0)
            return false;

        lock (_ioLock)
        {
            if (!_set.Add(key))
                return false;

            _ordered.Add(key);
            return true;
        }
    }

    /// <summary>Remove one name case-insensitively. True when it was listed.</summary>
    public bool Remove(string? name)
    {
        string key = Normalize(name);
        if (key.Length == 0)
            return false;

        lock (_ioLock)
        {
            if (!_set.Remove(key))
                return false;

            _ordered.RemoveAll(n => string.Equals(n, key, StringComparison.OrdinalIgnoreCase));
            return true;
        }
    }

    public void Clear()
    {
        lock (_ioLock)
        {
            _set.Clear();
            _ordered.Clear();
        }
    }

    /// <summary>Load from disk. A missing or corrupt file yields an empty list.</summary>
    public void Load()
    {
        List<string> loaded = [];
        try
        {
            string json;
            lock (_ioLock)
            {
                if (!File.Exists(_path))
                {
                    Replace([]);
                    return;
                }

                json = File.ReadAllText(_path);
            }

            loaded = JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (Exception)
        {
            // A hand-edited blacklist with a typo must never stop the app from
            // starting; it just means "nothing is blacklisted" until fixed.
            loaded = [];
        }

        Replace(loaded);
    }

    /// <summary>Persist atomically. False on failure (a read-only data folder).</summary>
    public bool Save()
    {
        try
        {
            string dir = System.IO.Path.GetDirectoryName(_path) ?? ".";
            Directory.CreateDirectory(dir);

            List<string> copy;
            lock (_ioLock)
                copy = [.. _ordered];

            string json = JsonSerializer.Serialize(copy, JsonOpts);
            lock (_ioLock)
            {
                string tmp = _path + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, _path, overwrite: true);
            }
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void Replace(IEnumerable<string> names)
    {
        lock (_ioLock)
        {
            _set.Clear();
            _ordered.Clear();

            foreach (string raw in names)
            {
                string key = Normalize(raw);
                if (key.Length > 0 && _set.Add(key))
                    _ordered.Add(key);
            }
        }
    }

    private static string Normalize(string? name) => name?.Trim() ?? "";
}
