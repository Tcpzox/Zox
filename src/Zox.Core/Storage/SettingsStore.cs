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

    // UI and background callers use separate stores for the same settings file.
    private static readonly object _ioLock = new();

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
        try
        {
            string json;
            lock (_ioLock)
            {
                if (!File.Exists(_path))
                    return new ZoxSettings();
                json = File.ReadAllText(_path);
            }
            var settings = JsonSerializer.Deserialize<ZoxSettings>(json, JsonOpts) ?? new ZoxSettings();
            settings.Normalize();
            return settings;
        }
        catch (Exception)
        {
            return new ZoxSettings();
        }
    }

    /// <summary>Atomic save. Returns false on failure (e.g. disk/permission issues).</summary>
    public bool Save(ZoxSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Normalize();
        try
        {
            string target = Path.GetFullPath(_path);
            string dir = Path.GetDirectoryName(target)!;
            Directory.CreateDirectory(dir);
            // Keep the rename on the same volume and isolate concurrent processes.
            string tmp = Path.Combine(dir, Path.GetRandomFileName());
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(settings, JsonOpts);
            lock (_ioLock)
            {
                var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                try
                {
                    using (stream)
                        stream.Write(json);
                    File.Move(tmp, target, overwrite: true);
                }
                catch
                {
                    File.Delete(tmp);
                    throw;
                }
            }
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
