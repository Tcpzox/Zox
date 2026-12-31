using System.Text.Json;
using System.Text.Json.Serialization;
using Zox.Core.Storage;

namespace Zox.Core.Multi;

/// <summary>
/// Saved multi-accounts at <c>%LOCALAPPDATA%\Zox\multi\accounts.json</c>.
/// Cookies are DPAPI-encrypted in the file; a corrupt or foreign-protected
/// entry is skipped rather than crashing the page.
/// </summary>
public sealed class MultiAccountStore
{
    private sealed class FileShape
    {
        public int Version { get; set; } = 1;
        public List<StoredAccount> Accounts { get; set; } = [];
    }

    private sealed class StoredAccount
    {
        public string Id { get; set; } = "";
        public string Alias { get; set; } = "";
        public string Username { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public long UserId { get; set; }
        public string CookieProtected { get; set; } = "";
        public DateTime AddedUtc { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly object IoLock = new();

    private readonly string _path;
    public string Path => _path;

    public MultiAccountStore(string path)
    {
        _path = path;
    }

    public MultiAccountStore() : this(AppPaths.Instance.MultiAccountsFile)
    {
    }

    public List<MultiAccount> Load()
    {
        var result = new List<MultiAccount>();
        try
        {
            string json;
            lock (IoLock)
            {
                if (!File.Exists(_path))
                    return result;
                json = File.ReadAllText(_path);
            }

            var file = JsonSerializer.Deserialize<FileShape>(json, JsonOpts);
            if (file?.Accounts is null)
                return result;

            foreach (var stored in file.Accounts)
            {
                if (stored is null || string.IsNullOrWhiteSpace(stored.Id))
                    continue;
                if (!SecretProtector.TryUnprotect(stored.CookieProtected, out string cookie))
                    continue;
                cookie = MultiAccountParser.SanitizeCookie(cookie);
                if (cookie.Length == 0)
                    continue;
                result.Add(new MultiAccount
                {
                    Id = stored.Id,
                    Alias = stored.Alias ?? "",
                    Username = stored.Username ?? "",
                    DisplayName = stored.DisplayName ?? "",
                    UserId = stored.UserId,
                    Cookie = cookie,
                    AddedUtc = stored.AddedUtc == default ? DateTime.UtcNow : stored.AddedUtc,
                });
            }
        }
        catch
        {
            // A corrupt file means "no accounts", never a crash on page load.
        }
        return result;
    }

    public bool Save(IEnumerable<MultiAccount> accounts)
    {
        try
        {
            var file = new FileShape();
            foreach (var account in accounts)
            {
                if (account is null)
                    continue;
                string cookie = MultiAccountParser.SanitizeCookie(account.Cookie);
                if (cookie.Length == 0)
                    continue;
                string protectedCookie = SecretProtector.Protect(cookie);
                if (protectedCookie.Length == 0)
                    continue;
                file.Accounts.Add(new StoredAccount
                {
                    Id = string.IsNullOrWhiteSpace(account.Id) ? Guid.NewGuid().ToString("N") : account.Id,
                    Alias = (account.Alias ?? "").Trim(),
                    Username = (account.Username ?? "").Trim(),
                    DisplayName = (account.DisplayName ?? "").Trim(),
                    UserId = account.UserId,
                    CookieProtected = protectedCookie,
                    AddedUtc = account.AddedUtc,
                });
            }

            string? dir = System.IO.Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            string tmp = _path + ".tmp";
            string json = JsonSerializer.Serialize(file, JsonOpts);
            lock (IoLock)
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
}
