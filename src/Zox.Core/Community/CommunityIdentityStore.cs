using System.Text.Json;
using Zox.Core.Storage;

namespace Zox.Core.Community;

/// <summary>The saved username and its secret token.</summary>
public sealed record CommunityIdentity(string Username, string Token);

/// <summary>
/// Stores the board identity at <c>%LOCALAPPDATA%\Zox\community\identity.json</c>.
///
/// The token is the only proof that this machine owns the username, so the
/// file is written atomically and read leniently: a missing or corrupt file
/// means "no identity yet", never a crash. The token is never shown in the UI.
/// </summary>
public sealed class CommunityIdentityStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    // Process-wide: pages and background callers may build their own store.
    private static readonly object _ioLock = new();

    private readonly string _path;

    public string Path => _path;

    public CommunityIdentityStore(string path)
    {
        _path = path;
    }

    public CommunityIdentityStore() : this(AppPaths.Instance.CommunityIdentityFile)
    {
    }

    /// <summary>The saved identity, or null when there is none or it is unreadable.</summary>
    public CommunityIdentity? Load()
    {
        try
        {
            string json;
            lock (_ioLock)
            {
                if (!File.Exists(_path))
                    return null;
                json = File.ReadAllText(_path);
            }

            var loaded = JsonSerializer.Deserialize<CommunityIdentity>(json, JsonOpts);
            if (loaded is null)
                return null;

            string username = (loaded.Username ?? "").Trim();
            string token = (loaded.Token ?? "").Trim();
            if (username.Length == 0 || token.Length == 0)
                return null;
            if (CommunityRules.UsernameError(username) is not null)
                return null;

            return new CommunityIdentity(username, token);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Save the identity atomically. False on any disk failure.</summary>
    public bool Save(CommunityIdentity identity)
    {
        if (identity is null)
            return false;

        string username = (identity.Username ?? "").Trim();
        string token = (identity.Token ?? "").Trim();
        if (username.Length == 0 || token.Length == 0)
            return false;
        if (CommunityRules.UsernameError(username) is not null)
            return false;

        try
        {
            string dir = System.IO.Path.GetDirectoryName(_path) ?? ".";
            Directory.CreateDirectory(dir);
            string tmp = _path + ".tmp";
            string json = JsonSerializer.Serialize(
                new CommunityIdentity(username, token), JsonOpts);

            lock (_ioLock)
            {
                File.WriteAllText(tmp, json);
                File.Move(tmp, _path, overwrite: true);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Forget the saved identity. True even when there was no file.</summary>
    public bool Clear()
    {
        try
        {
            lock (_ioLock)
            {
                if (File.Exists(_path))
                    File.Delete(_path);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }
}
