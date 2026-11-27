using System.Text.Json;
using System.Text.Json.Serialization;

namespace Zox.Core.Storage;

/// <summary>
/// Loads/saves settings.json. Unknown keys and version drift are handled
/// leniently: a settings file from an older/newer Zox must never crash the app.
/// Atomic writes (temp file + replace) so a crash mid-save can't corrupt it.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private readonly string _path;
    private readonly object _ioLock = new();

    public SettingsStore(string path)
    {
        _path = path;
    }

    public SettingsStore() : this(AppPaths.Instance.SettingsFile)
    {
    }

    /// <summary>Load settings, falling back to defaults for anything missing/invalid.</summary>
    public ZoxSettings Load()
    {
        var settings = new ZoxSettings();
        try
        {
            string json;
            lock (_ioLock)
            {
                if (!File.Exists(_path))
                    return settings;
                json = File.ReadAllText(_path);
            }
            var loaded = JsonSerializer.Deserialize<ZoxSettings>(json, JsonOpts);
            if (loaded is not null)
                settings = loaded;
        }
        catch (Exception)
        {
            // corrupt file -> defaults; caller may log via LastError
            return new ZoxSettings();
        }
        settings.Normalize();
        return settings;
    }

    /// <summary>Atomic save. Returns false on failure (e.g. disk/permission issues).</summary>
    public bool Save(ZoxSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Normalize();
        try
        {
            string dir = Path.GetDirectoryName(_path) ?? ".";
            Directory.CreateDirectory(dir);
            string tmp = _path + ".tmp";
            string json = JsonSerializer.Serialize(settings, JsonOpts);
            lock (_ioLock)
            {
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
}
