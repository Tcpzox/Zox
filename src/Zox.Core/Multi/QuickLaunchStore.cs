using System.Text.Json;
using Zox.Core.Storage;

namespace Zox.Core.Multi;

/// <summary>One pinned place (optionally a specific server or private server).</summary>
public sealed class LaunchFavourite
{
    public string Name { get; set; } = "";
    public long PlaceId { get; set; }
    public string JobId { get; set; } = "";
    public string LinkCode { get; set; } = "";
    public string AccessCode { get; set; } = "";

    public JoinTarget ToTarget() => new()
    {
        PlaceId = PlaceId,
        JobId = JobId ?? "",
        LinkCode = LinkCode ?? "",
        AccessCode = AccessCode ?? "",
    };

    public string Describe()
    {
        string text = $"place {PlaceId}";
        if (LinkCode.Length > 0 || AccessCode.Length > 0)
            text += " - private server";
        else if (JobId.Length > 0)
            text += $" - job {ShortJob(JobId)}";
        return text;
    }

    public static string ShortJob(string jobId) =>
        jobId.Length <= 12 ? jobId : jobId[..12] + "...";
}

/// <summary>
/// Pinned Quick Launch favourites under <c>%LOCALAPPDATA%\Zox\launch\favourites.json</c>.
/// Small JSON file, atomic writes, and every read tolerates a missing or
/// corrupt file by starting empty rather than throwing.
/// </summary>
public sealed class QuickLaunchStore
{
    public const int MaxFavourites = 200;
    public const int MaxNameLength = 60;

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly string _path;
    private readonly object _ioLock = new();

    public QuickLaunchStore() : this(AppPaths.Instance.QuickLaunchFile) { }

    public QuickLaunchStore(string path) => _path = path;

    public string PathOnDisk => _path;

    public List<LaunchFavourite> Load()
    {
        try
        {
            lock (_ioLock)
            {
                if (!File.Exists(_path))
                    return [];
                string json = File.ReadAllText(_path);
                var items = JsonSerializer.Deserialize<List<LaunchFavourite>>(json, JsonOpts) ?? [];
                return Sanitize(items);
            }
        }
        catch
        {
            return [];
        }
    }

    public bool Save(IEnumerable<LaunchFavourite> favourites)
    {
        try
        {
            var items = Sanitize(favourites);
            string json = JsonSerializer.Serialize(items, JsonOpts);

            lock (_ioLock)
            {
                string target = Path.GetFullPath(_path);
                string dir = Path.GetDirectoryName(target)!;
                Directory.CreateDirectory(dir);
                string tmp = Path.Combine(dir, Path.GetRandomFileName());
                File.WriteAllText(tmp, json);
                File.Move(tmp, target, overwrite: true);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Build a favourite from the add form. <paramref name="placeOrLink"/>
    /// accepts a Place ID, a roblox.com game link (private server links
    /// included) or a roblox:// link; <paramref name="joinCode"/> fills the
    /// private-server link code when the link did not carry one already.
    /// </summary>
    public static LaunchFavourite? Build(string? name, string? placeOrLink, string? joinCode, out string error)
    {
        error = "";
        if (!LaunchLink.TryParseTarget(placeOrLink, out JoinTarget target, out string parseError))
        {
            error = parseError;
            return null;
        }

        string code = (joinCode ?? "").Trim();
        string linkCode = target.LinkCode;
        if (code.Length > 0 && linkCode.Length == 0)
        {
            linkCode = code;
            // A code typed into the separate box names a private server, so a
            // job id that happened to be in the link no longer applies.
            target = target with { JobId = "", LinkCode = linkCode };
        }

        string cleanName = CleanName(name);
        if (cleanName.Length == 0)
            cleanName = $"Place {target.PlaceId}";

        return new LaunchFavourite
        {
            Name = cleanName,
            PlaceId = target.PlaceId,
            JobId = target.JobId,
            LinkCode = linkCode,
            AccessCode = target.AccessCode,
        };
    }

    public static string CleanName(string? name)
    {
        string clean = (name ?? "").Trim();
        if (clean.Length > MaxNameLength)
            clean = clean[..MaxNameLength].Trim();
        return clean;
    }

    private static List<LaunchFavourite> Sanitize(IEnumerable<LaunchFavourite> input)
    {
        var result = new List<LaunchFavourite>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in input)
        {
            if (item is null || item.PlaceId <= 0)
                continue;
            string name = CleanName(item.Name);
            if (name.Length == 0)
                name = $"Place {item.PlaceId}";
            string link = (item.LinkCode ?? "").Trim();
            string access = (item.AccessCode ?? "").Trim();
            string job = link.Length == 0 && access.Length == 0 ? (item.JobId ?? "").Trim() : "";
            string key = $"{item.PlaceId}|{link}|{access}|{job}";
            if (!seen.Add(key))
                continue;
            result.Add(new LaunchFavourite
            {
                Name = name,
                PlaceId = item.PlaceId,
                JobId = job,
                LinkCode = link,
                AccessCode = access,
            });
            if (result.Count >= MaxFavourites)
                break;
        }
        return result;
    }
}
