using System.Net;
using System.Text;
using Zox.Core.Flags;
using Xunit;

namespace Zox.Core.Tests;

public class OfficialFlagStoreTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "zox-official-" + Guid.NewGuid().ToString("N"));

    public OfficialFlagStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string CachePath => Path.Combine(_dir, "official_flags.json");

    /// <summary>Serves one canned response, like the existing FakeHttpHandler.</summary>
    private static HttpClient Fake(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(new FakeHandler(body, status));

    private sealed class FakeHandler(string body, HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };

            // the store sets Cache-Control: no-cache; assert the request is sane
            if (request.RequestUri is null)
                throw new InvalidOperationException("no URI");

            return Task.FromResult(response);
        }
    }

    // ------------------------------------------------------------ parsing

    [Fact]
    public void Parses_the_live_bare_object_shape()
    {
        // this is what the tracker actually serves
        const string json = """
            {
              "FFlagDebugEnabled": true,
              "DFIntCodecMaxIncomingPackets": 1000,
              "FStringTest": "hello"
            }
            """;

        var (flags, ts) = OfficialFlagStore.Parse(json);

        Assert.Equal(3, flags.Count);
        Assert.Equal("true", flags["FFlagDebugEnabled"]);
        Assert.Equal("1000", flags["DFIntCodecMaxIncomingPackets"]);
        Assert.Equal("hello", flags["FStringTest"]);
        Assert.Equal(0, ts);
    }

    [Fact]
    public void Parses_the_cached_ts_plus_flags_shape()
    {
        const string json = """
            { "ts": 1790785114.4366753, "flags": { "FFlagDebugEnabled": true } }
            """;

        var (flags, ts) = OfficialFlagStore.Parse(json);

        Assert.Single(flags);
        Assert.True(ts > 1_700_000_000);
    }

    [Fact]
    public void Nested_objects_and_arrays_are_dropped_as_metadata()
    {
        const string json = """
            {
              "FFlagReal": true,
              "SomeMeta": { "nested": 1 },
              "SomeList": [1, 2, 3]
            }
            """;

        var (flags, _) = OfficialFlagStore.Parse(json);

        Assert.Single(flags);
        Assert.True(flags.ContainsKey("FFlagReal"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("[1,2,3]")]
    public void Unusable_input_yields_an_empty_list_rather_than_throwing(string? json)
    {
        var (flags, _) = OfficialFlagStore.Parse(json);

        Assert.Empty(flags);
    }

    // ------------------------------------------------------------ caching

    [Fact]
    public async Task Refresh_caches_in_the_ts_envelope_and_reports_success()
    {
        var store = new OfficialFlagStore(CachePath,
            Fake("""{"FFlagDebugEnabled": true, "DFIntBar": 7}"""));

        var (ok, message) = await store.RefreshAsync();

        Assert.True(ok);
        Assert.Contains("2 flags", message);
        Assert.True(File.Exists(CachePath));
        Assert.Contains("\"flags\"", File.ReadAllText(CachePath));
        Assert.Equal(2, store.Flags.Count);
        Assert.NotNull(store.Updated);
        Assert.False(store.IsStale);
    }

    [Fact]
    public void Cached_file_loads_back_with_its_timestamp()
    {
        File.WriteAllText(CachePath,
            """{"ts": 1790785114, "flags": {"FFlagA": true}}""");

        var store = new OfficialFlagStore(CachePath);

        Assert.True(store.LoadFromDisk());
        Assert.Single(store.Flags);
        Assert.Equal(
            DateTimeOffset.FromUnixTimeSeconds(1790785114), store.Updated);
    }

    [Fact]
    public void Missing_cache_reports_nothing_loaded()
    {
        var store = new OfficialFlagStore(CachePath);

        Assert.False(store.LoadFromDisk());
        Assert.Empty(store.Flags);
        Assert.Null(store.Updated);
        Assert.True(store.IsStale);
    }

    [Fact]
    public void Corrupt_cache_is_ignored_rather_than_half_loaded()
    {
        File.WriteAllText(CachePath, "{ this is not json");

        var store = new OfficialFlagStore(CachePath);

        Assert.False(store.LoadFromDisk());
        Assert.Empty(store.Flags);
    }

    // ------------------------------------------------------------ last-good

    [Fact]
    public async Task A_failed_refresh_leaves_the_previous_cache_and_flags_intact()
    {
        File.WriteAllText(CachePath,
            """{"ts": 1790785114, "flags": {"FIntKeepMe": 42}}""");

        var store = new OfficialFlagStore(CachePath, Fake("nope", HttpStatusCode.NotFound));
        store.LoadFromDisk();

        var (ok, message) = await store.RefreshAsync();

        Assert.False(ok);
        Assert.Contains("404", message);
        // last-good: still serving the old list, file untouched
        Assert.Single(store.Flags);
        Assert.Equal("42", store.Flags["FIntKeepMe"]);
        Assert.Contains("FIntKeepMe", File.ReadAllText(CachePath));
    }

    [Fact]
    public async Task An_empty_download_is_refused_rather_than_cached()
    {
        File.WriteAllText(CachePath,
            """{"ts": 1790785114, "flags": {"FIntKeepMe": 42}}""");

        var store = new OfficialFlagStore(CachePath, Fake("{}"));
        store.LoadFromDisk();

        var (ok, message) = await store.RefreshAsync();

        Assert.False(ok);
        Assert.Contains("empty", message);
        Assert.Single(store.Flags);
        Assert.Contains("FIntKeepMe", File.ReadAllText(CachePath));
    }

    [Fact]
    public async Task Transport_failure_is_reported_not_thrown()
    {
        var store = new OfficialFlagStore(CachePath,
            new HttpClient(new ThrowingHandler()));

        var (ok, message) = await store.RefreshAsync();

        Assert.False(ok);
        Assert.Contains("Could not reach", message);
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("no network");
    }

    // ------------------------------------------------------------ describe

    [Fact]
    public void Describe_says_something_useful_in_every_state()
    {
        Assert.Contains("No official flag list",
            new OfficialFlagStore(CachePath).Describe());

        File.WriteAllText(CachePath, """{"ts": 1790785114, "flags": {"A": true}}""");
        var store = new OfficialFlagStore(CachePath);
        store.LoadFromDisk();

        string text = store.Describe();
        Assert.Contains("1 flags", text);
        Assert.Contains("cache", text);

        // an old cache is flagged as stale so the UI can nudge a refresh
        File.WriteAllText(CachePath, """{"ts": 1000000000, "flags": {"A": true}}""");
        store.LoadFromDisk();
        Assert.True(store.IsStale);
        Assert.Contains("refresh?", store.Describe());
    }

    [Fact]
    public void Tracker_url_is_the_one_the_python_injector_used()
    {
        Assert.Equal(
            "https://raw.githubusercontent.com/MaximumADHD/" +
            "Roblox-FFlag-Tracker/main/PCDesktopClient.json",
            OfficialFlagStore.TrackerUrl);
    }
}