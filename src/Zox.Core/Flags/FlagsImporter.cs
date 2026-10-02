using System.Text.Json;

namespace Zox.Core.Flags;

/// <summary>
/// Parses flag lists in the shapes people actually paste: the object form
/// Roblox trackers publish, and our own saved list.
/// Port of the import/merge half of v3.1.
///
/// Both input shapes are accepted:
///   {"FFlagFoo": "true", "DFIntBar": "60"}          <- object, name -> value
///   [{"name":"FFlagFoo","value":"true","type":"bool"}] <- our own list format
/// </summary>
public static class FlagsImporter
{
    /// <summary>Parse a flag list. Returns an empty list for unusable input.</summary>
    public static List<FlagEntry> Parse(string? json)
    {
        var result = new List<FlagEntry>();
        if (string.IsNullOrWhiteSpace(json))
            return result;

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return result;
        }

        using (doc)
        {
            switch (doc.RootElement.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var prop in doc.RootElement.EnumerateObject())
                        result.Add(new FlagEntry(prop.Name, AsText(prop.Value)));
                    break;

                case JsonValueKind.Array:
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        if (FromArrayItem(item) is { } parsed)
                            result.Add(parsed);
                    }
                    break;
            }
        }

        result.RemoveAll(f => string.IsNullOrWhiteSpace(f.Name));
        return result;
    }

    private static FlagEntry? FromArrayItem(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
            return null;

        string name = Str(item, "name");
        if (string.IsNullOrWhiteSpace(name))
            return null;

        string value = Str(item, "value");
        string type = Str(item, "type");

        return new FlagEntry(name, value,
            string.IsNullOrWhiteSpace(type) ? FlagTypes.InferType(value) : type);
    }

    /// <summary>JSON values are stored as text; booleans and numbers stringify.</summary>
    private static string AsText(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString() ?? "",
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null => "",
        _ => el.GetRawText(),
    };

    private static string Str(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? ""
            : "";
}

/// <summary>
/// The user's flag list, held in memory and persisted to flags.json.
/// Mutable by design: the UI edits entries in place, so change tracking is
/// handled by explicit Save() rather than per-property events.
/// </summary>
public sealed class FlagStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
    };

    private readonly string _path;
    private readonly object _ioLock = new();

    public FlagStore(string path)
    {
        _path = path;
        Load();
    }

    public FlagStore() : this(Storage.AppPaths.Instance.FlagsFile)
    {
    }

    public List<FlagEntry> Flags { get; private set; } = [];

    /// <summary>Load from disk. Missing or corrupt file yields an empty list.</summary>
    public void Load()
    {
        try
        {
            string json;
            lock (_ioLock)
            {
                if (!File.Exists(_path))
                {
                    Flags = [];
                    return;
                }
                json = File.ReadAllText(_path);
            }

            // our own saved format is the array form
            var loaded = FlagsImporter.Parse(json);
            Flags = loaded;
        }
        catch (Exception)
        {
            Flags = [];
        }
    }

    /// <summary>Persist atomically. False on failure.</summary>
    public bool Save()
    {
        try
        {
            string dir = System.IO.Path.GetDirectoryName(_path) ?? ".";
            Directory.CreateDirectory(dir);
            string json = JsonSerializer.Serialize(Flags, JsonOpts);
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

    /// <summary>Replace the whole list (an "import"). Returns the count added.</summary>
    public int Import(IEnumerable<FlagEntry> incoming)
    {
        Flags = incoming.ToList();
        return Flags.Count;
    }

    /// <summary>Add or update by name, keeping the existing order. Returns the
    /// number actually changed or added.</summary>
    public int Merge(IEnumerable<FlagEntry> incoming)
    {
        int changed = 0;
        foreach (var entry in incoming)
        {
            var existing = Flags.FirstOrDefault(
                f => string.Equals(f.Name, entry.Name, StringComparison.OrdinalIgnoreCase));

            if (existing is null)
            {
                Flags.Add(entry);
                changed++;
                continue;
            }
            if (existing.Value != entry.Value || existing.Type != entry.Type)
            {
                existing.Value = entry.Value;
                existing.Type = entry.Type;
                existing.Status = FlagStatus.Pending;   // needs re-injecting
                changed++;
            }
        }
        return changed;
    }

    public void Clear() => Flags = [];
}