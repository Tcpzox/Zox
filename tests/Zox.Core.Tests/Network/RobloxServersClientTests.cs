using System.Net;
using Zox.Core.Network;
using Xunit;

namespace Zox.Core.Tests;

public class RobloxServersClientTests
{
    [Fact]
    public void BuildUrl_carries_place_limit_and_escaped_cursor()
    {
        Assert.Equal(
            "https://games.roblox.com/v1/games/1818/servers/Public?sortOrder=Desc&limit=100",
            RobloxServersClient.BuildUrl(1818, null, 500));

        string withCursor = RobloxServersClient.BuildUrl(1818, "abc+/=", 1);
        Assert.Contains("limit=10", withCursor);
        Assert.Contains("cursor=abc%2B%2F%3D", withCursor);
    }

    [Fact]
    public void Parse_sorts_by_ping_then_players_and_keeps_cursor()
    {
        const string json = """
        {
          "data": [
            { "id": "no-ping", "playing": 1, "maxPlayers": 10, "ping": 0, "fps": 0 },
            { "id": "slow", "playing": 2, "maxPlayers": 10, "ping": 140, "fps": 30 },
            { "id": "fast-full", "playing": 9, "maxPlayers": 10, "ping": 25, "fps": 60 },
            { "id": "fast-empty", "playing": 3, "maxPlayers": 10, "ping": 25, "fps": 59 },
            { "id": "", "playing": 1, "maxPlayers": 10, "ping": 1 },
            { "id": 123, "playing": 1, "maxPlayers": 10, "ping": 1 },
            "garbage"
          ],
          "nextPageCursor": "next-token"
        }
        """;

        var result = RobloxServersClient.Parse(json);

        Assert.True(result.Ok);
        Assert.Equal("next-token", result.NextCursor);
        Assert.Equal(["fast-empty", "fast-full", "slow", "no-ping"],
            result.Servers.Select(s => s.Id));

        var first = result.Servers[0];
        Assert.Equal(3, first.Playing);
        Assert.Equal(10, first.MaxPlayers);
        Assert.Equal(25, first.Ping);
        Assert.Equal(59, first.Fps);
        Assert.Equal("25 ms - 3/10 players - 59 fps", first.Describe());
        Assert.Equal("ping n/a - 1/10 players", result.Servers[3].Describe());
    }

    [Fact]
    public void Parse_handles_empty_data_and_malformed_json_without_throwing()
    {
        var empty = RobloxServersClient.Parse("""{"data":[]}""");
        Assert.True(empty.Ok);
        Assert.Empty(empty.Servers);
        Assert.Equal("No public servers returned for that place.", empty.Message);

        var bad = RobloxServersClient.Parse("{ not json");
        Assert.False(bad.Ok);
        Assert.Empty(bad.Servers);
        Assert.NotEqual("", bad.Message);
    }

    [Fact]
    public async Task FetchAsync_uses_the_injected_handler_and_reports_http_failures()
    {
        string url = RobloxServersClient.BuildUrl(1818, null, 100);
        var handler = new FakeHttpHandler()
            .When(url,
                FakeHttpHandler.Reply.Ok("""{"data":[{"id":"job-1","playing":4,"maxPlayers":10,"ping":30,"fps":60}]}"""),
                FakeHttpHandler.Reply.WithStatus(HttpStatusCode.TooManyRequests));

        using var client = new RobloxServersClient(handler);

        var ok = await client.FetchAsync(1818);
        Assert.True(ok.Ok);
        Assert.Single(ok.Servers);
        Assert.Equal("job-1", ok.Servers[0].Id);

        var failed = await client.FetchAsync(1818);
        Assert.False(failed.Ok);
        Assert.Equal("Roblox returned HTTP 429. Try again in a moment.", failed.Message);

        var invalid = await client.FetchAsync(0);
        Assert.False(invalid.Ok);
        Assert.Equal("Enter a Place ID first.", invalid.Message);
        Assert.Equal(2, handler.TotalRequests);
    }

    [Fact]
    public async Task FetchAsync_reports_a_thrown_network_error()
    {
        string url = RobloxServersClient.BuildUrl(1818, null, 100);
        var handler = new FakeHttpHandler()
            .When(url, FakeHttpHandler.Reply.Fail(new HttpRequestException("offline")));

        using var client = new RobloxServersClient(handler);
        var result = await client.FetchAsync(1818);

        Assert.False(result.Ok);
        Assert.Contains("offline", result.Message);
    }
}
