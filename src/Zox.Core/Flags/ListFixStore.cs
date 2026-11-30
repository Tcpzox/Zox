using System.Text.Json;
using Zox.Core.Storage;

namespace Zox.Core.Flags;

/// <summary>What the user found when they injected one part.</summary>
public enum PartVerdict
{
    /// <summary>Never injected, or the mark was cleared.</summary>
    Untested,

    /// <summary>Every flag in the part is marked as working.</summary>
    Passed,

    /// <summary>Some flags in the part are marked as working, the rest are not.</summary>
    PartlyPassed,

    /// <summary>At least one flag in the part is marked as breaking.</summary>
    Crashed,
}

/// <summary>
/// Listfix's verdicts, persisted to listfix.json as two name lists.
///
/// Marks are stored per FLAG, not per part number. Part numbers are a function
/// of the list and the chosen part size, so a mark tied to "part 3" would point
/// at different flags as soon as either changed. A stored name keeps meaning
/// the same flag when the user changes the part size, edits the list, or comes
/// back tomorrow — and a part's verdict is derived from the flags it holds.
///
/// Crashed outranks passed: a part that contains a known breaker is a crash
/// part even if its other flags were individually marked good.
/// </summary>
public sealed class ListFixStore
{
    /// <summary>The one set of marks the page uses. Tests build their own with a path.</summary>
    public static ListFixStore Shared { get; } = new();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _path;
    private readonly object _ioLock = new();
    private readonly HashSet<string> _passed = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _crashed = new(StringComparer.OrdinalIgnoreCase);

    public string Path => _path;

    public ListFixStore(string path)
    {
        _path = path;
        Load();
    }

    public ListFixStore() : this(AppPaths.Instance.ListFixFile)
    {
    }

    public int PassedCount
    {
        get { lock (_ioLock) return _passed.Count; }
    }

    public int CrashedCount
    {
        get { lock (_ioLock) return _crashed.Count; }
    }

    /// <summary>
    /// The verdict for one part, derived from the flags it contains.
    /// Blank names are ignored; an empty part reads as untested.
    /// </summary>
    public PartVerdict VerdictOf(IEnumerable<string?> names)
    {
        int total = 0, passed = 0, crashed = 0;

        lock (_ioLock)
        {
            foreach (string? raw in names)
            {
                string name = Normalize(raw);
                if (name.Length == 0)
                    continue;

                total++;
                if (_crashed.Contains(name))
                    crashed++;
                else if (_passed.Contains(name))
                    passed++;
            }
        }

        if (crashed > 0)
            return PartVerdict.Crashed;
        if (total == 0)
            return PartVerdict.Untested;
        if (passed == total)
            return PartVerdict.Passed;
        return passed > 0 ? PartVerdict.PartlyPassed : PartVerdict.Untested;
    }

    /// <summary>Mark every named flag as working. Does not save.</summary>
    public void MarkPassed(IEnumerable<string?> names) => Mark(names, passed: true);

    /// <summary>Mark every named flag as breaking. Does not save.</summary>
    public void MarkCrashed(IEnumerable<string?> names) => Mark(names, passed: false);

    /// <summary>Forget the mark on every named flag. Does not save.</summary>
    public void Clear(IEnumerable<string?> names)
    {
        lock (_ioLock)
        {
            foreach (string? raw in names)
            {
                string name = Normalize(raw);
                if (name.Length == 0)
                    continue;

                _passed.Remove(name);
                _crashed.Remove(name);
            }
        }
    }

    /// <summary>Load from disk. Missing or corrupt yields no marks.</summary>
    public void Load()
    {
        MarksFile? loaded = null;
        try
        {
            string json;
            lock (_ioLock)
            {
                if (!File.Exists(_path))
                {
                    Replace([], []);
                    return;
                }

                json = File.ReadAllText(_path);
            }

            loaded = JsonSerializer.Deserialize<MarksFile>(json, JsonOpts);
        }
        catch (Exception)
        {
            // A hand-edited file must never stop the app; it just means "no
            // marks yet" until it is fixed.
            loaded = null;
        }

        Replace(loaded?.Passed ?? [], loaded?.Crashed ?? []);
    }

    /// <summary>Persist atomically. False on failure (a read-only data folder).</summary>
    public bool Save()
    {
        try
        {
            string dir = System.IO.Path.GetDirectoryName(_path) ?? ".";
            Directory.CreateDirectory(dir);

            MarksFile copy;
            lock (_ioLock)
            {
                copy = new MarksFile(
                    [.. _passed.OrderBy(n => n, StringComparer.OrdinalIgnoreCase)],
                    [.. _crashed.OrderBy(n => n, StringComparer.OrdinalIgnoreCase)]);
            }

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

    /// <summary>Human label for the verdict, shared by the page and the file summary.</summary>
    public static string Label(PartVerdict verdict) => verdict switch
    {
        PartVerdict.Passed => "passed",
        PartVerdict.PartlyPassed => "partly passed",
        PartVerdict.Crashed => "crashed",
        _ => "untested",
    };

    private void Mark(IEnumerable<string?> names, bool passed)
    {
        lock (_ioLock)
        {
            foreach (string? raw in names)
            {
                string name = Normalize(raw);
                if (name.Length == 0)
                    continue;

                if (passed)
                {
                    _crashed.Remove(name);
                    _passed.Add(name);
                }
                else
                {
                    _passed.Remove(name);
                    _crashed.Add(name);
                }
            }
        }
    }

    private void Replace(IEnumerable<string> passed, IEnumerable<string> crashed)
    {
        lock (_ioLock)
        {
            _passed.Clear();
            _crashed.Clear();

            foreach (string raw in passed)
            {
                string name = Normalize(raw);
                if (name.Length > 0 && !_crashed.Contains(name))
                    _passed.Add(name);
            }

            foreach (string raw in crashed)
            {
                string name = Normalize(raw);
                if (name.Length == 0)
                    continue;

                // A name in both lists can only come from a hand edit; the
                // crash mark is the stronger claim, so it wins.
                _passed.Remove(name);
                _crashed.Add(name);
            }
        }
    }

    private static string Normalize(string? name) => name?.Trim() ?? "";

    private sealed record MarksFile(List<string> Passed, List<string> Crashed);
}
