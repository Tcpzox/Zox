using System.Text.Json;
using System.Text.Json.Serialization;
using Zox.Core.Storage;

namespace Zox.Core.Community;

/// <summary>The saved username and its secret token.</summary>
public sealed record CommunityIdentity(string Username, string Token);

/// <summary>
/// Stores the board identities at <c>%LOCALAPPDATA%\Zox\community\identity.json</c>.
///
/// The file keeps EVERY username this PC has claimed, not only the last one.
/// The old single-identity file let a user post under one name, switch to
/// another, and lose the token of the first: the older post stayed on the
/// board but Edit and Delete disappeared and "My posts" no longer listed it.
///
/// The token is the only proof that this machine owns the username, so the
/// file is written atomically and read leniently: a missing or corrupt file
/// means "no identity yet", never a crash. The old shape
/// <c>{ "Username": "...", "Token": "..." }</c> still loads.
/// </summary>
public sealed class CommunityIdentityStore
{
    private sealed class FileShape
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Username { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Token { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<CommunityIdentity>? Identities { get; set; }
    }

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

    /// <summary>Every saved identity, oldest first. Empty when the file is missing or unreadable.</summary>
    public IReadOnlyList<CommunityIdentity> LoadAll()
    {
        try
        {
            string json;
            lock (_ioLock)
            {
                if (!File.Exists(_path))
                    return [];
                json = File.ReadAllText(_path);
            }

            var file = JsonSerializer.Deserialize<FileShape>(json, JsonOpts);
            if (file is null)
                return [];

            var list = new List<CommunityIdentity>();
            if (file.Identities is not null)
            {
                foreach (var id in file.Identities)
                    AddValid(list, id);
            }

            // Old single-identity file shape.
            AddValid(list, new CommunityIdentity(file.Username ?? "", file.Token ?? ""));
            return list;
        }
        catch
        {
            return [];
        }
    }

    /// <summary>The most recently saved identity, or null when there is none or it is unreadable.</summary>
    public CommunityIdentity? Load()
    {
        var all = LoadAll();
        return all.Count == 0 ? null : all[^1];
    }

    /// <summary>The saved token for one username, whatever other names this PC has used.</summary>
    public CommunityIdentity? Find(string? username)
    {
        string key = CommunityRules.UsernameKey(username ?? "");
        if (key.Length == 0)
            return null;

        foreach (var id in LoadAll())
        {
            if (string.Equals(CommunityRules.UsernameKey(id.Username), key, StringComparison.Ordinal))
                return id;
        }
        return null;
    }

    private static void AddValid(List<CommunityIdentity> list, CommunityIdentity? id)
    {
        if (id is null)
            return;

        string username = (id.Username ?? "").Trim();
        string token = (id.Token ?? "").Trim();
        if (username.Length == 0 || token.Length == 0)
            return;
        if (CommunityRules.UsernameError(username) is not null)
            return;

        string key = CommunityRules.UsernameKey(username);
        list.RemoveAll(x =>
            string.Equals(CommunityRules.UsernameKey(x.Username), key, StringComparison.Ordinal));
        list.Add(new CommunityIdentity(username, token));
    }

    /// <summary>
    /// Save (or replace) one identity and keep all the other saved names.
    /// The saved identity becomes the most recent one. False on any disk failure.
    /// </summary>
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
            var all = LoadAll().ToList();
            string key = CommunityRules.UsernameKey(username);
            all.RemoveAll(x =>
                string.Equals(CommunityRules.UsernameKey(x.Username), key, StringComparison.Ordinal));
            all.Add(new CommunityIdentity(username, token));

            string dir = System.IO.Path.GetDirectoryName(_path) ?? ".";
            Directory.CreateDirectory(dir);
            string tmp = _path + ".tmp";
            string json = JsonSerializer.Serialize(new FileShape { Identities = all }, JsonOpts);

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

    /// <summary>Forget every saved identity. True even when there was no file.</summary>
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
