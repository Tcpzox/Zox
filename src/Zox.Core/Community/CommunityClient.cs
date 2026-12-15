using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Zox.Core.Logging;

namespace Zox.Core.Community;

/// <summary>
/// HTTP client for the Zox community board Worker
/// (services/community-board/src/worker.js, docs/community-board.md section 10).
///
/// Every method returns <see cref="CommunityResult{T}"/>: network failures,
/// timeouts and server errors become a code and a sentence for the UI instead
/// of an exception. Only the caller's own CancellationToken is re-thrown.
///
/// HttpClient is injected so tests can drive every route without a network.
/// </summary>
public sealed class CommunityClient
{
    /// <summary>The live board. Change it in Settings if the board moves.</summary>
    public const string DefaultBaseUrl = "https://zox-board.zoxboard.workers.dev";

    public const string UserAgent = "Zox-Community";

    // A cold Worker + D1 write can take several seconds. 15 s was short enough
    // that a post was created on the board while the app showed a timeout.
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly HttpClient _http;
    private readonly EventSink? _log;
    private string _baseUrl;

    /// <summary>Board address. Always a valid absolute http/https URL with no trailing slash.</summary>
    public string BaseUrl
    {
        get => _baseUrl;
        set => _baseUrl = NormalizeBaseUrl(value);
    }

    public TimeSpan Timeout { get; init; } = DefaultTimeout;

    public CommunityClient(HttpClient http, string? baseUrl = null, EventSink? log = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _baseUrl = NormalizeBaseUrl(baseUrl);
        _log = log;
    }

    public CommunityClient(string? baseUrl = null, EventSink? log = null)
        : this(new HttpClient(), baseUrl, log)
    {
    }

    /// <summary>Trim, require http/https, and fall back to the live board.</summary>
    public static string NormalizeBaseUrl(string? raw)
    {
        string text = (raw ?? "").Trim();
        if (text.Length == 0)
            return DefaultBaseUrl;
        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrEmpty(uri.Host))
        {
            return DefaultBaseUrl;
        }
        return text.TrimEnd('/');
    }

    // ------------------------------------------------------------ reads

    /// <summary>List live posts, pinned first, in the chosen sort.</summary>
    public Task<CommunityResult<List<CommunityPost>>> ListAsync(
        CommunityQuery? query = null,
        string? token = null,
        CancellationToken ct = default)
    {
        query ??= new CommunityQuery();

        var path = new StringBuilder("/posts?sort=");
        path.Append(CommunitySorts.Id(query.Sort));

        var tags = (query.Tags ?? [])
            .Where(CommunityTags.IsKnown)
            .Select(t => t.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (tags.Length > 0)
            path.Append("&tags=").Append(Uri.EscapeDataString(string.Join(",", tags)));

        string search = (query.Search ?? "").Trim();
        if (search.Length > CommunityRules.MaxSearchLength)
            search = search[..CommunityRules.MaxSearchLength];
        if (search.Length > 0)
            path.Append("&q=").Append(Uri.EscapeDataString(search));

        if (query.Mine)
            path.Append("&mine=1");

        return SendAsync(HttpMethod.Get, path.ToString(), null, token, null, ParsePostList, ct);
    }

    /// <summary>One post with its flag map.</summary>
    public Task<CommunityResult<CommunityPost>> GetAsync(
        string id, string? token = null, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, $"/posts/{Esc(id)}", null, token, null, ParsePost, ct);

    // ------------------------------------------------------------ identity

    /// <summary>Claim a free username. The token in the result is shown only once.</summary>
    public Task<CommunityResult<CommunityClaim>> ClaimNameAsync(
        string username, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "/identities/claim", new { username }, null, null,
            root => ParseClaim(root), ct);

    // ------------------------------------------------------------ posts

    public Task<CommunityResult<CommunityPost>> CreateAsync(
        string token,
        string title,
        string description,
        IReadOnlyList<string> tags,
        IReadOnlyDictionary<string, string> flags,
        CancellationToken ct = default)
    {
        var body = new
        {
            title,
            description,
            tags = tags.ToArray(),
            flags,
        };
        return SendAsync(HttpMethod.Post, "/posts", body, token, null, ParsePost, ct);
    }

    public Task<CommunityResult<CommunityPost>> EditAsync(
        string token,
        string id,
        CommunityEdit edit,
        CancellationToken ct = default)
    {
        var body = new Dictionary<string, object>();
        if (edit.Title is not null)
            body["title"] = edit.Title;
        if (edit.Description is not null)
            body["description"] = edit.Description;
        if (edit.Tags is not null)
            body["tags"] = edit.Tags.ToArray();
        if (edit.Flags is not null)
            body["flags"] = edit.Flags;

        return SendAsync(HttpMethod.Patch, $"/posts/{Esc(id)}", body, token, null, ParsePost, ct);
    }

    public Task<CommunityResult<bool>> DeleteAsync(
        string token, string id, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Delete, $"/posts/{Esc(id)}", null, token, null, _ => true, ct);

    // ------------------------------------------------------------ actions

    /// <summary><paramref name="value"/> is 1 (up), -1 (down) or 0 (clear).</summary>
    public Task<CommunityResult<CommunityVoteResult>> VoteAsync(
        string token, string id, int value, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, $"/posts/{Esc(id)}/vote", new { value }, token, null,
            root => new CommunityVoteResult(
                Int(root, "upvotes"), Int(root, "downvotes"), Int(root, "score"), Int(root, "myVote")),
            ct);

    public Task<CommunityResult<CommunityUseResult>> UseAsync(
        string token, string id, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, $"/posts/{Esc(id)}/use", null, token, null,
            root => new CommunityUseResult(Int(root, "uses"), Bool(root, "counted")), ct);

    public Task<CommunityResult<bool>> ReportAsync(
        string token, string id, string reason, string? text, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, $"/posts/{Esc(id)}/report",
            new { reason, text = text ?? "" }, token, null, _ => true, ct);

    // ------------------------------------------------------------ admin

    public async Task<CommunityResult<bool>> AdminPinAsync(
        string adminKey, string id, bool pinned, CancellationToken ct = default) =>
        await WithAdminKey(adminKey,
            key => SendAsync(HttpMethod.Post, "/admin/pin",
                new { id, pinned }, null, key, _ => true, ct));

    public async Task<CommunityResult<bool>> AdminSetStatusAsync(
        string adminKey, string id, string status, CancellationToken ct = default) =>
        await WithAdminKey(adminKey,
            key => SendAsync(HttpMethod.Post, "/admin/status",
                new { id, status }, null, key, _ => true, ct));

    public async Task<CommunityResult<bool>> AdminResetNameAsync(
        string adminKey, string username, CancellationToken ct = default) =>
        await WithAdminKey(adminKey,
            key => SendAsync(HttpMethod.Post, "/admin/reset-name",
                new { username }, null, key, _ => true, ct));

    public async Task<CommunityResult<bool>> AdminReserveNameAsync(
        string adminKey, string pattern, string kind = "exact", bool remove = false,
        CancellationToken ct = default) =>
        await WithAdminKey(adminKey,
            key => SendAsync(HttpMethod.Post, "/admin/reserve-name",
                new { pattern, kind, remove }, null, key, _ => true, ct));

    public async Task<CommunityResult<CommunityClaim>> AdminClaimReservedAsync(
        string adminKey, string username, CancellationToken ct = default) =>
        await WithAdminKey(adminKey,
            key => SendAsync(HttpMethod.Post, "/admin/claim-reserved",
                new { username }, null, key, ParseClaim, ct));

    public async Task<CommunityResult<List<CommunityReport>>> AdminReportsAsync(
        string adminKey, CancellationToken ct = default) =>
        await WithAdminKey(adminKey,
            key => SendAsync(HttpMethod.Get, "/admin/reports",
                null, null, key, ParseReports, ct));

    private static async Task<CommunityResult<T>> WithAdminKey<T>(
        string? adminKey, Func<string, Task<CommunityResult<T>>> call)
    {
        if (string.IsNullOrWhiteSpace(adminKey))
            return CommunityResult<T>.Fail("no_admin_key", "Enter your admin key in Settings first.");
        return await call(adminKey.Trim()).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ transport

    private async Task<CommunityResult<T>> SendAsync<T>(
        HttpMethod method,
        string pathAndQuery,
        object? body,
        string? token,
        string? adminKey,
        Func<JsonElement, T> parse,
        CancellationToken ct)
    {
        Uri uri;
        try
        {
            uri = new Uri(new Uri(_baseUrl + "/"), pathAndQuery.TrimStart('/'));
        }
        catch (UriFormatException)
        {
            return CommunityResult<T>.Fail("bad_url", "The board address is not valid.");
        }

        try
        {
            using var request = new HttpRequestMessage(method, uri);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            if (!string.IsNullOrWhiteSpace(token))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
            if (!string.IsNullOrWhiteSpace(adminKey))
                request.Headers.TryAddWithoutValidation("X-Admin-Key", adminKey.Trim());

            if (body is not null)
            {
                request.Content = new StringContent(
                    JsonSerializer.Serialize(body, JsonOpts),
                    Encoding.UTF8,
                    "application/json");
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Timeout);

            using var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token)
                .ConfigureAwait(false);

            string text = await response.Content.ReadAsStringAsync(timeout.Token)
                .ConfigureAwait(false);

            JsonElement root = default;
            bool hasJson = false;
            if (!string.IsNullOrWhiteSpace(text))
            {
                try
                {
                    using var doc = JsonDocument.Parse(text);
                    root = doc.RootElement.Clone();
                    hasJson = true;
                }
                catch (JsonException)
                {
                    // handled below as a bad response
                }
            }

            if (!response.IsSuccessStatusCode)
            {
                string code = hasJson && root.ValueKind == JsonValueKind.Object
                    ? Text(root, "error")
                    : "";
                string message = hasJson && root.ValueKind == JsonValueKind.Object
                    ? Text(root, "message")
                    : "";
                if (code.Length == 0)
                    code = "http_" + (int)response.StatusCode;
                if (message.Length == 0)
                    message = $"The board answered HTTP {(int)response.StatusCode}.";

                _log?.Warn($"community: {method.Method} {pathAndQuery} -> {code}: {message}");
                return CommunityResult<T>.Fail(code, message);
            }

            if (!hasJson)
            {
                _log?.Warn($"community: {method.Method} {pathAndQuery} returned no JSON");
                return CommunityResult<T>.Fail("bad_response", "The board sent an unexpected answer.");
            }

            try
            {
                return CommunityResult<T>.Success(parse(root));
            }
            catch (Exception ex)
            {
                _log?.Warn($"community: could not read the answer: {ex.Message}");
                return CommunityResult<T>.Fail("bad_response", "The board sent an unexpected answer.");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            _log?.Warn($"community: {method.Method} {pathAndQuery} timed out");
            return CommunityResult<T>.Fail("timeout", "The board did not answer in time.");
        }
        catch (Exception ex)
        {
            _log?.Warn($"community: could not reach the board — {ex.Message}");
            return CommunityResult<T>.Fail(
                "network",
                "Could not reach the board. Check your connection and try again.");
        }
    }

    // ------------------------------------------------------------ parsing

    private static List<CommunityPost> ParsePostList(JsonElement root)
    {
        var posts = new List<CommunityPost>();
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("posts", out var list)
            || list.ValueKind != JsonValueKind.Array)
        {
            return posts;
        }

        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;
            var post = ReadPost(item);
            if (post is not null)
                posts.Add(post);
        }
        return posts;
    }

    private static CommunityPost ParsePost(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("post", out var item)
            || item.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("no post in response");
        }
        return ReadPost(item) ?? throw new JsonException("post could not be read");
    }

    private static CommunityPost? ReadPost(JsonElement element)
    {
        var post = JsonSerializer.Deserialize<CommunityPost>(element.GetRawText(), JsonOpts);
        if (post is null)
            return null;
        post.Id ??= "";
        post.Title ??= "";
        post.Description ??= "";
        post.Author ??= "";
        post.Tags ??= [];
        return post;
    }

    private static CommunityClaim ParseClaim(JsonElement root)
    {
        string username = Text(root, "username");
        string token = Text(root, "token");
        if (username.Length == 0 || token.Length == 0)
            throw new JsonException("claim response has no token");
        return new CommunityClaim(username, token, Bool(root, "owner"), Bool(root, "admin"));
    }

    private static List<CommunityReport> ParseReports(JsonElement root)
    {
        var reports = new List<CommunityReport>();
        if (!root.TryGetProperty("reports", out var list) || list.ValueKind != JsonValueKind.Array)
            return reports;

        foreach (var r in list.EnumerateArray())
        {
            if (r.ValueKind != JsonValueKind.Object)
                continue;
            reports.Add(new CommunityReport(
                Text(r, "id"),
                Text(r, "postId"),
                Text(r, "postTitle"),
                Text(r, "postAuthor"),
                Text(r, "postStatus"),
                Text(r, "reporter"),
                Text(r, "reason"),
                Text(r, "text"),
                Text(r, "status"),
                ReadDate(r, "createdAt")));
        }
        return reports;
    }

    private static string Text(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object
        && el.TryGetProperty(name, out var v)
        && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? ""
            : "";

    private static int Int(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object
        && el.TryGetProperty(name, out var v)
        && v.ValueKind == JsonValueKind.Number
        && v.TryGetInt32(out int n)
            ? n
            : 0;

    private static bool Bool(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object
        && el.TryGetProperty(name, out var v)
        && v.ValueKind == JsonValueKind.True;

    private static DateTimeOffset ReadDate(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object
        && el.TryGetProperty(name, out var v)
        && v.ValueKind == JsonValueKind.String
        && v.TryGetDateTimeOffset(out var date)
            ? date
            : DateTimeOffset.MinValue;

    private static string Esc(string? id) => Uri.EscapeDataString(id ?? "");
}
