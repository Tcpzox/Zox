using System.Net;
using System.Text.Json;
using Zox.Core.Community;
using Xunit;

namespace Zox.Core.Tests;

public class CommunityClientTests
{
    private const string Card = """
    {
      "id": "k7m2x9",
      "title": "Low ping pack",
      "description": "Cuts network wait.",
      "author": "milo",
      "authorOwner": true,
      "tags": ["ping", "fps"],
      "flagCount": 3,
      "createdAt": "2026-12-15T10:00:00Z",
      "updatedAt": "2026-12-15T11:00:00Z",
      "version": 2,
      "pinned": true,
      "upvotes": 12,
      "downvotes": 1,
      "score": 11,
      "uses": 340,
      "myVote": 1
    }
    """;

    private const string Detail = """
    {
      "id": "k7m2x9",
      "title": "Low ping pack",
      "description": "Cuts network wait.",
      "author": "milo",
      "authorOwner": false,
      "tags": ["ping", "fps"],
      "flagCount": 2,
      "createdAt": "2026-12-15T10:00:00Z",
      "updatedAt": "2026-12-15T11:00:00Z",
      "version": 1,
      "pinned": false,
      "upvotes": 0,
      "downvotes": 0,
      "score": 0,
      "uses": 0,
      "myVote": 0,
      "status": "live",
      "flags": { "FFlagFoo": "true", "DFIntBar": "60" }
    }
    """;

    private static (CommunityClient Client, BoardHandler Handler) Make(string? baseUrl = null)
    {
        var handler = new BoardHandler();
        var client = new CommunityClient(new HttpClient(handler), baseUrl);
        return (client, handler);
    }

    // ------------------------------------------------------------ address

    [Fact]
    public void BaseUrl_defaults_to_the_live_board_and_strips_trailing_slashes()
    {
        var (client, _) = Make();

        Assert.Equal("https://zox-board.zoxboard.workers.dev", client.BaseUrl);
        Assert.Equal(
            "https://example.test/board",
            CommunityClient.NormalizeBaseUrl("  https://example.test/board///  "));
        Assert.Equal(
            CommunityClient.DefaultBaseUrl,
            CommunityClient.NormalizeBaseUrl("ftp://bad.test"));
        Assert.Equal(
            CommunityClient.DefaultBaseUrl,
            CommunityClient.NormalizeBaseUrl(""));
    }

    // ------------------------------------------------------------ list / get

    [Fact]
    public async Task ListAsync_gets_latest_by_default_and_parses_cards()
    {
        var (client, handler) = Make();
        handler.Respond = _ => BoardHandler.Reply.Ok($$"""{ "posts": [{{Card}}] }""");

        var result = await client.ListAsync();

        Assert.True(result.Ok, result.Message);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("GET", request.Method);
        Assert.Equal("https://zox-board.zoxboard.workers.dev/posts?sort=latest", request.Url);
        Assert.Null(request.Authorization);
        Assert.Equal("Zox-Community", request.UserAgent);

        var post = Assert.Single(result.Value!);
        Assert.Equal("k7m2x9", post.Id);
        Assert.Equal("Low ping pack", post.Title);
        Assert.Equal("milo", post.Author);
        Assert.True(post.AuthorOwner);
        Assert.Equal(["ping", "fps"], post.Tags);
        Assert.Equal(3, post.FlagCount);
        Assert.Equal(2, post.Version);
        Assert.True(post.Pinned);
        Assert.Equal(11, post.Score);
        Assert.Equal(340, post.Uses);
        Assert.Equal(1, post.MyVote);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero), post.CreatedAt);
        Assert.Null(post.Flags);
    }

    [Fact]
    public async Task ListAsync_sends_sort_tags_search_mine_and_token()
    {
        var (client, handler) = Make();
        handler.Respond = _ => BoardHandler.Reply.Ok("""{ "posts": [] }""");

        var query = new CommunityQuery
        {
            Sort = CommunitySort.Uses,
            Tags = ["fps", "ping", "not-a-tag", "fps"],
            Search = " low ping ",
            Mine = true,
        };

        var result = await client.ListAsync(query, token: " tok123 ");

        Assert.True(result.Ok);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("Bearer tok123", request.Authorization);
        Assert.Contains("sort=uses", request.Url);
        Assert.Contains("tags=fps%2Cping", request.Url);
        Assert.Contains("q=low%20ping", request.Url);
        Assert.Contains("mine=1", request.Url);
        Assert.DoesNotContain("not-a-tag", request.Url);
    }

    [Fact]
    public async Task GetAsync_escapes_the_id_and_reads_flags()
    {
        var (client, handler) = Make();
        handler.Respond = _ => BoardHandler.Reply.Ok($$"""{ "post": {{Detail}} }""");

        var result = await client.GetAsync("a/b");

        Assert.True(result.Ok, result.Message);
        Assert.EndsWith("/posts/a%2Fb", handler.Requests[0].Url);
        var post = result.Value!;
        Assert.Equal(2, post.FlagCount);
        Assert.NotNull(post.Flags);
        Assert.Equal("true", post.Flags!["FFlagFoo"]);
        Assert.Equal("60", post.Flags["DFIntBar"]);
        Assert.Equal(2, post.FlagEntries.Count);
    }

    // ------------------------------------------------------------ identity

    [Fact]
    public async Task ClaimNameAsync_posts_the_username_and_returns_the_token()
    {
        var (client, handler) = Make();
        handler.Respond = _ => BoardHandler.Reply.WithStatus(HttpStatusCode.Created,
            """{ "username": "milo", "token": "tok-abc" }""");

        var result = await client.ClaimNameAsync("milo");

        Assert.True(result.Ok, result.Message);
        Assert.Equal("milo", result.Value!.Username);
        Assert.Equal("tok-abc", result.Value.Token);
        Assert.False(result.Value.Owner);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("POST", request.Method);
        Assert.EndsWith("/identities/claim", request.Url);
        using var doc = JsonDocument.Parse(request.Body);
        Assert.Equal("milo", doc.RootElement.GetProperty("username").GetString());
    }

    [Fact]
    public async Task ClaimNameAsync_maps_the_servers_conflict_error()
    {
        var (client, handler) = Make();
        handler.Respond = _ => BoardHandler.Reply.WithStatus(HttpStatusCode.Conflict,
            """{ "error": "name_taken", "message": "That name is already claimed." }""");

        var result = await client.ClaimNameAsync("milo");

        Assert.False(result.Ok);
        Assert.Equal("name_taken", result.ErrorCode);
        Assert.Equal("That name is already claimed.", result.Message);
    }

    // ------------------------------------------------------------ posting

    [Fact]
    public async Task CreateAsync_sends_the_post_body_and_returns_the_detail()
    {
        var (client, handler) = Make();
        handler.Respond = _ => BoardHandler.Reply.WithStatus(HttpStatusCode.Created,
            $$"""{ "post": {{Detail}} }""");

        var result = await client.CreateAsync(
            "tok",
            "My list",
            "About it",
            ["fps", "safe"],
            new Dictionary<string, string> { ["FFlagFoo"] = "true", ["DFIntBar"] = "60" });

        Assert.True(result.Ok, result.Message);
        Assert.Equal(2, result.Value!.FlagCount);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("POST", request.Method);
        Assert.EndsWith("/posts", request.Url);
        Assert.Equal("Bearer tok", request.Authorization);
        using var doc = JsonDocument.Parse(request.Body);
        var root = doc.RootElement;
        Assert.Equal("My list", root.GetProperty("title").GetString());
        Assert.Equal("About it", root.GetProperty("description").GetString());
        Assert.Equal(2, root.GetProperty("tags").GetArrayLength());
        Assert.Equal("true", root.GetProperty("flags").GetProperty("FFlagFoo").GetString());
        Assert.Equal("60", root.GetProperty("flags").GetProperty("DFIntBar").GetString());
    }

    [Fact]
    public async Task EditAsync_sends_only_the_fields_that_were_set()
    {
        var (client, handler) = Make();
        handler.Respond = _ => BoardHandler.Reply.Ok($$"""{ "post": {{Detail}} }""");

        var result = await client.EditAsync("tok", "k7m2x9",
            new CommunityEdit { Title = "New title" });

        Assert.True(result.Ok, result.Message);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("PATCH", request.Method);
        Assert.EndsWith("/posts/k7m2x9", request.Url);
        using var doc = JsonDocument.Parse(request.Body);
        Assert.Equal("New title", doc.RootElement.GetProperty("title").GetString());
        Assert.False(doc.RootElement.TryGetProperty("description", out _));
        Assert.False(doc.RootElement.TryGetProperty("tags", out _));
        Assert.False(doc.RootElement.TryGetProperty("flags", out _));
    }

    [Fact]
    public async Task DeleteAsync_uses_delete_with_the_token()
    {
        var (client, handler) = Make();
        handler.Respond = _ => BoardHandler.Reply.Ok("""{ "ok": true }""");

        var result = await client.DeleteAsync("tok", "k7m2x9");

        Assert.True(result.Ok);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("DELETE", request.Method);
        Assert.EndsWith("/posts/k7m2x9", request.Url);
        Assert.Equal("Bearer tok", request.Authorization);
    }

    // ------------------------------------------------------------ actions

    [Fact]
    public async Task VoteAsync_sends_the_value_and_parses_counts()
    {
        var (client, handler) = Make();
        handler.Respond = _ => BoardHandler.Reply.Ok(
            """{ "upvotes": 2, "downvotes": 3, "score": -1, "myVote": -1 }""");

        var result = await client.VoteAsync("tok", "k7m2x9", -1);

        Assert.True(result.Ok);
        Assert.Equal(-1, result.Value!.Score);
        Assert.Equal(2, result.Value.Upvotes);
        Assert.Equal(3, result.Value.Downvotes);
        Assert.Equal(-1, result.Value.MyVote);

        var request = Assert.Single(handler.Requests);
        Assert.EndsWith("/posts/k7m2x9/vote", request.Url);
        using var doc = JsonDocument.Parse(request.Body);
        Assert.Equal(-1, doc.RootElement.GetProperty("value").GetInt32());
    }

    [Fact]
    public async Task UseAsync_parses_uses_and_counted()
    {
        var (client, handler) = Make();
        handler.Respond = _ => BoardHandler.Reply.Ok("""{ "uses": 5, "counted": false }""");

        var result = await client.UseAsync("tok", "k7m2x9");

        Assert.True(result.Ok);
        Assert.Equal(5, result.Value!.Uses);
        Assert.False(result.Value.Counted);
        Assert.EndsWith("/posts/k7m2x9/use", handler.Requests[0].Url);
    }

    [Fact]
    public async Task ReportAsync_sends_reason_and_text()
    {
        var (client, handler) = Make();
        handler.Respond = _ => BoardHandler.Reply.WithStatus(HttpStatusCode.Created, """{ "ok": true }""");

        var result = await client.ReportAsync("tok", "k7m2x9", "spam", "the text");

        Assert.True(result.Ok);
        var request = Assert.Single(handler.Requests);
        Assert.EndsWith("/posts/k7m2x9/report", request.Url);
        using var doc = JsonDocument.Parse(request.Body);
        Assert.Equal("spam", doc.RootElement.GetProperty("reason").GetString());
        Assert.Equal("the text", doc.RootElement.GetProperty("text").GetString());
    }

    // ------------------------------------------------------------ failures

    [Fact]
    public async Task Network_failure_returns_a_failed_result_instead_of_throwing()
    {
        var (client, handler) = Make();
        handler.Respond = _ => new BoardHandler.Reply(
            HttpStatusCode.InternalServerError, "", new HttpRequestException("boom"));

        var result = await client.ListAsync();

        Assert.False(result.Ok);
        Assert.Equal("network", result.ErrorCode);
        Assert.NotEmpty(result.Message);
    }

    [Fact]
    public async Task A_cancelled_request_maps_to_timeout()
    {
        var (client, handler) = Make();
        handler.Respond = _ => new BoardHandler.Reply(
            HttpStatusCode.OK, "", new OperationCanceledException());

        var result = await client.ListAsync();

        Assert.False(result.Ok);
        Assert.Equal("timeout", result.ErrorCode);
    }

    [Fact]
    public async Task A_success_without_json_maps_to_bad_response()
    {
        var (client, handler) = Make();
        handler.Respond = _ => BoardHandler.Reply.Ok("<html>not json</html>");

        var result = await client.ListAsync();

        Assert.False(result.Ok);
        Assert.Equal("bad_response", result.ErrorCode);
    }

    [Fact]
    public async Task A_non_json_error_maps_to_an_http_code()
    {
        var (client, handler) = Make();
        handler.Respond = _ => BoardHandler.Reply.WithStatus(HttpStatusCode.BadGateway);

        var result = await client.ListAsync();

        Assert.False(result.Ok);
        Assert.Equal("http_502", result.ErrorCode);
        Assert.Contains("502", result.Message);
    }

    // ------------------------------------------------------------ admin

    [Fact]
    public async Task Admin_calls_need_a_key_and_do_not_touch_the_network_without_one()
    {
        var (client, handler) = Make();

        var result = await client.AdminPinAsync("", "k7m2x9", true);

        Assert.False(result.Ok);
        Assert.Equal("no_admin_key", result.ErrorCode);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task AdminPinAsync_sends_the_admin_header_and_no_bearer()
    {
        var (client, handler) = Make();
        handler.Respond = _ => BoardHandler.Reply.Ok("""{ "ok": true, "pinned": true }""");

        var result = await client.AdminPinAsync("  my-key  ", "k7m2x9", true);

        Assert.True(result.Ok);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("POST", request.Method);
        Assert.EndsWith("/admin/pin", request.Url);
        Assert.Equal("my-key", request.AdminKey);
        Assert.Null(request.Authorization);
        using var doc = JsonDocument.Parse(request.Body);
        Assert.Equal("k7m2x9", doc.RootElement.GetProperty("id").GetString());
        Assert.True(doc.RootElement.GetProperty("pinned").GetBoolean());
    }

    [Fact]
    public async Task Admin_status_reset_and_reserve_send_the_right_bodies()
    {
        var (client, handler) = Make();
        handler.Respond = _ => BoardHandler.Reply.Ok("""{ "ok": true }""");

        await client.AdminSetStatusAsync("key", "post-1", "hidden");
        await client.AdminResetNameAsync("key", "milo");
        await client.AdminReserveNameAsync("key", "zox_", "prefix");
        await client.AdminReserveNameAsync("key", "zox_", "prefix", remove: true);

        Assert.Equal(4, handler.Requests.Count);
        Assert.EndsWith("/admin/status", handler.Requests[0].Url);
        using (var doc = JsonDocument.Parse(handler.Requests[0].Body))
        {
            Assert.Equal("hidden", doc.RootElement.GetProperty("status").GetString());
        }

        Assert.EndsWith("/admin/reset-name", handler.Requests[1].Url);
        using (var doc = JsonDocument.Parse(handler.Requests[1].Body))
        {
            Assert.Equal("milo", doc.RootElement.GetProperty("username").GetString());
        }

        Assert.EndsWith("/admin/reserve-name", handler.Requests[2].Url);
        using (var doc = JsonDocument.Parse(handler.Requests[2].Body))
        {
            Assert.Equal("zox_", doc.RootElement.GetProperty("pattern").GetString());
            Assert.Equal("prefix", doc.RootElement.GetProperty("kind").GetString());
            Assert.False(doc.RootElement.GetProperty("remove").GetBoolean());
        }

        using (var doc = JsonDocument.Parse(handler.Requests[3].Body))
        {
            Assert.True(doc.RootElement.GetProperty("remove").GetBoolean());
        }
    }

    [Fact]
    public async Task AdminReportsAsync_parses_the_queue()
    {
        var (client, handler) = Make();
        handler.Respond = _ => BoardHandler.Reply.Ok("""
        {
          "reports": [
            {
              "id": "r1",
              "postId": "k7m2x9",
              "postTitle": "Low ping pack",
              "postAuthor": "milo",
              "postStatus": "live",
              "reporter": "someone",
              "reason": "spam",
              "text": "looks like spam",
              "status": "open",
              "createdAt": "2026-12-15T12:00:00Z"
            }
          ]
        }
        """);

        var result = await client.AdminReportsAsync("key");

        Assert.True(result.Ok, result.Message);
        var report = Assert.Single(result.Value!);
        Assert.Equal("r1", report.Id);
        Assert.Equal("spam", report.Reason);
        Assert.Equal("milo", report.PostAuthor);
        Assert.Equal("someone", report.Reporter);
        Assert.Equal("open", report.Status);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero), report.CreatedAt);
    }

    [Fact]
    public async Task AdminClaimReservedAsync_parses_owner_and_token()
    {
        var (client, handler) = Make();
        handler.Respond = _ => BoardHandler.Reply.WithStatus(HttpStatusCode.Created,
            """{ "username": "zox", "token": "owner-tok", "owner": true }""");

        var result = await client.AdminClaimReservedAsync("key", "zox");

        Assert.True(result.Ok);
        Assert.Equal("zox", result.Value!.Username);
        Assert.Equal("owner-tok", result.Value.Token);
        Assert.True(result.Value.Owner);
        Assert.EndsWith("/admin/claim-reserved", handler.Requests[0].Url);
        Assert.Equal("key", handler.Requests[0].AdminKey);
    }
}
