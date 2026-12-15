using System.Text.Json;
using System.Text.Json.Serialization;
using Zox.Core.Storage;

namespace Zox.Core.Community;

/// <summary>The last good board list and when it was fetched.</summary>
public sealed record CommunityCacheSnapshot(IReadOnlyList<CommunityPost> Posts, DateTimeOffset SavedAt);

/// <summary>
/// Last-good-list cache at <c>cache/community.json</c> (docs section 9).
/// The Community page shows this list when the board cannot be reached, with
/// a "cached" note. Only card fields are cached; a post's flags are always
/// downloaded fresh before Replace or Merge.
/// </summary>
public sealed class CommunityCache
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly object _ioLock = new();

    private sealed class Envelope
    {
        [JsonPropertyName("savedAt")] public DateTimeOffset SavedAt { get; set; }
        [JsonPropertyName("posts")] public List<CommunityPost>? Posts { get; set; }
    }

    private readonly string _path;

    public CommunityCache(string path)
    {
        _path = path;
    }

    public CommunityCache() : this(AppPaths.Instance.CommunityCacheFile)
    {
    }

    /// <summary>Write the list atomically. False on any disk failure.</summary>
    public bool Save(IReadOnlyList<CommunityPost> posts)
    {
        if (posts is null)
            return false;

        try
        {
            string dir = System.IO.Path.GetDirectoryName(_path) ?? ".";
            Directory.CreateDirectory(dir);
            string tmp = _path + ".tmp";

            var envelope = new Envelope
            {
                SavedAt = DateTimeOffset.UtcNow,
                Posts = posts.Select(p => p.Clone()).ToList(),
            };
            string json = JsonSerializer.Serialize(envelope, JsonOpts);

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

    /// <summary>The cached list, or null when there is none or it is unreadable.</summary>
    public CommunityCacheSnapshot? Load()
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

            var envelope = JsonSerializer.Deserialize<Envelope>(json, JsonOpts);
            if (envelope is null)
                return null;

            var posts = envelope.Posts ?? [];
            foreach (var post in posts)
            {
                post.Tags ??= [];
            }
            return new CommunityCacheSnapshot(posts, envelope.SavedAt);
        }
        catch
        {
            return null;
        }
    }
}
