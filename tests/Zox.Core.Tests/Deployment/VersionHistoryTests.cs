using Zox.Core.Deployment;
using Xunit;

namespace Zox.Core.Tests;

public class VersionHistoryTests
{
    // Shapes captured from the live upstream files on 2026-12-28.
    private const string SampleMap = """
        {
          "0.120.0.37812": "version-914f6edfe4234b71",
          "0.750.0.7502041": "version-70bb79661b974de9",
          "0.751.0.7511602": "version-c1f9d027352b4852",
          "0.751.0.7511605": "version-52ce6b53b208434f"
        }
        """;

    private const string SampleHistory =
        "New WindowsPlayer version-914f6edfe4234b71 at 9/11/2013 11:59:51 PM, file version: 0, 120, 0, 37812...Done!\n" +
        "New Studio64 version-hidden at 12/24/2026 2:42:50 PM, file version: 0, 751, 0, 7511605, git hash: 0.751.0.7511605 ...\n" +
        "New WindowsPlayer version-hidden at 12/18/2026 4:16:11 PM, file version: 0, 751, 0, 7511602, git hash: 0.751.0.7511602 ...\n" +
        "New WindowsPlayer version-hidden at 12/18/2026 4:16:48 PM, file version: 0, 751, 0, 7511602, git hash: 0.751.0.7511602 ...\n" +
        "New WindowsPlayer version-hidden at 12/20/2026 1:00:00 PM, file version: 0, 750, 0, 7502041, git hash: 0.750.0.7502041 ...\n" +
        "New WindowsPlayer version-hidden at 12/24/2026 2:31:53 PM, file version: 0, 751, 0, 7511605, git hash: 0.751.0.7511605 ...\n";

    [Fact]
    public void ParseDeployHistory_returns_newest_first_distinct_versions()
    {
        var versions = VersionHistory.ParseDeployHistory(SampleHistory);

        Assert.Equal(
            ["0.751.0.7511605", "0.750.0.7502041", "0.751.0.7511602", "0.120.0.37812"],
            versions);
    }

    [Fact]
    public void ParseDeployHistory_ignores_lines_without_a_file_version()
    {
        var versions = VersionHistory.ParseDeployHistory(
            "garbage\nNew WindowsPlayer version-hidden at sometime, no version here\n");

        Assert.Empty(versions);
    }

    [Fact]
    public void ParseVersionMap_reads_ordered_versions_and_drops_bad_entries()
    {
        const string json = """
            {
              "0.751.0.7511602": "version-c1f9d027352b4852",
              "0.751.0.7511605": "version-52ce6b53b208434f",
              "nope": "not-a-guid",
              "0.1.0.1": 42
            }
            """;

        var releases = VersionHistory.ParseVersionMap(json);

        Assert.Equal(2, releases.Count);
        Assert.Equal("0.751.0.7511602", releases[0].FileVersion);
        Assert.Equal("version-c1f9d027352b4852", releases[0].VersionGuid);
        Assert.Equal("version-52ce6b53b208434f", releases[1].VersionGuid);
    }

    [Fact]
    public void ParseVersionMap_returns_empty_for_malformed_json()
    {
        Assert.Empty(VersionHistory.ParseVersionMap("<html>captive portal</html>"));
        Assert.Empty(VersionHistory.ParseVersionMap("[]"));
    }

    private static (VersionHistory History, HttpClient Http) Build(
        string mapBody, string? historyBody = null)
    {
        var handler = new FakeHttpHandler()
            .When(VersionHistory.WindowsPlayerMapUrl, FakeHttpHandler.Reply.Ok(mapBody));
        if (historyBody is not null)
        {
            handler.When(VersionHistory.DeployHistoryUrl, FakeHttpHandler.Reply.Ok(historyBody));
        }

        var http = new HttpClient(handler);
        return (new VersionHistory(http), http);
    }

    [Fact]
    public async Task GetRecentAsync_orders_by_DeployHistory_and_resolves_guids_from_the_map()
    {
        var (history, http) = Build(SampleMap, SampleHistory);

        var recent = await history.GetRecentAsync(7);

        Assert.Equal(
            [
                "0.751.0.7511605", "0.751.0.7511602",
                "0.750.0.7502041", "0.120.0.37812",
            ],
            recent.Select(r => r.FileVersion).ToArray());
        Assert.Equal("version-52ce6b53b208434f", recent[0].VersionGuid);
        Assert.Equal("version-c1f9d027352b4852", recent[1].VersionGuid);
        http.Dispose();
    }

    [Fact]
    public async Task GetRecentAsync_respects_the_count_limit()
    {
        var (history, http) = Build(SampleMap, SampleHistory);

        var recent = await history.GetRecentAsync(2);

        Assert.Equal(["0.751.0.7511605", "0.751.0.7511602"],
            recent.Select(r => r.FileVersion).ToArray());
        http.Dispose();
    }

    [Fact]
    public async Task GetRecentAsync_skips_history_entries_missing_from_the_map()
    {
        const string map = """
            { "0.750.0.7502041": "version-70bb79661b974de9" }
            """;
        const string history =
            "New WindowsPlayer version-hidden at x, file version: 0, 751, 0, 7511605, git hash: 0.751.0.7511605 ...\n" +
            "New WindowsPlayer version-hidden at y, file version: 0, 750, 0, 7502041, git hash: 0.750.0.7502041 ...\n";
        var (hv, http) = Build(map, history);

        var recent = await hv.GetRecentAsync(7);

        Assert.Single(recent);
        Assert.Equal("0.750.0.7502041", recent[0].FileVersion);
        http.Dispose();
    }

    [Fact]
    public async Task GetRecentAsync_keeps_a_map_build_the_history_has_not_listed_yet()
    {
        const string map = """
            { "0.750.0.7502041": "version-70bb79661b974de9",
              "0.751.0.7511605": "version-52ce6b53b208434f" }
            """;
        const string history =
            "New WindowsPlayer version-hidden at y, file version: 0, 750, 0, 7502041, git hash: 0.750.0.7502041 ...\n";
        var (hv, http) = Build(map, history);

        var recent = await hv.GetRecentAsync(7);

        Assert.Equal(["0.751.0.7511605", "0.750.0.7502041"],
            recent.Select(r => r.FileVersion).ToArray());
        http.Dispose();
    }

    [Fact]
    public async Task GetRecentAsync_falls_back_to_map_order_when_DeployHistory_fails()
    {
        var (hv, http) = Build(SampleMap);

        var recent = await hv.GetRecentAsync(7);

        Assert.Equal(
            [
                "0.751.0.7511605", "0.751.0.7511602",
                "0.750.0.7502041", "0.120.0.37812",
            ],
            recent.Select(r => r.FileVersion).ToArray());
        http.Dispose();
    }

    [Fact]
    public async Task GetRecentAsync_throws_when_the_map_has_no_builds()
    {
        var (hv, http) = Build("{}");

        await Assert.ThrowsAsync<InvalidDataException>(() => hv.GetRecentAsync());
        http.Dispose();
    }

    [Fact]
    public void Source_urls_are_the_verified_endpoints()
    {
        Assert.Equal("https://setup.rbxcdn.com/DeployHistory.txt",
            VersionHistory.DeployHistoryUrl);
        Assert.Equal(
            "https://raw.githubusercontent.com/setup-rbxcdn/setup-rbxcdn.github.io/main/version-history/Windows/WindowsPlayer.json",
            VersionHistory.WindowsPlayerMapUrl);
    }
}
