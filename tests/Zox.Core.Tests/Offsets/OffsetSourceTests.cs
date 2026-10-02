using System.Net;
using Zox.Core.Offsets;
using Xunit;

namespace Zox.Core.Tests;

public class OffsetSourceTests
{
    private const string UrlA = "https://a.example/FFlags.hpp";
    private const string UrlB = "https://b.example/FFlags.hpp";
    private const string UrlC = "https://c.example/FFlags.hpp";

    private const string HppA = "uintptr_t FFlagFromA = 0xA1;";
    private const string HppB = "uintptr_t FFlagFromB = 0xB1;";
    private const string HppC = "uintptr_t FFlagFromC = 0xC1;";

    private static (OffsetSource Source, FakeHttpHandler Handler, HttpClient Client)
        Build(FakeHttpHandler handler, int attempts = 2)
    {
        var client = new HttpClient(handler);
        // zero retry delay so tests stay fast
        var source = new OffsetSource(client, (_, _) => Task.CompletedTask)
        {
            AttemptsPerSource = attempts,
        };
        return (source, handler, client);
    }

    [Fact]
    public async Task Fetch_merges_the_union_of_all_sources()
    {
        var handler = new FakeHttpHandler()
            .WhenHpp(UrlA, HppA).WhenHpp(UrlB, HppB).WhenHpp(UrlC, HppC);
        var (source, _, client) = Build(handler);

        var result = await source.FetchAsync([UrlA, UrlB, UrlC]);

        Assert.True(result.Success);
        Assert.Equal(3, result.SourceCount);
        Assert.Equal(0xA1ul, result.Offsets["FFlagFromA"]);
        Assert.Equal(0xB1ul, result.Offsets["FFlagFromB"]);
        Assert.Equal(0xC1ul, result.Offsets["FFlagFromC"]);
        client.Dispose();
    }

    [Fact]
    public async Task Fetch_lets_a_later_source_win_a_key_collision()
    {
        // union semantics, ported from python's merged.update(parsed)
        var handler = new FakeHttpHandler()
            .WhenHpp(UrlA, "uintptr_t FFlagShared = 0x1111;")
            .WhenHpp(UrlB, "uintptr_t FFlagShared = 0x2222;");
        var (source, _, client) = Build(handler);

        var result = await source.FetchAsync([UrlA, UrlB]);

        Assert.Equal(0x2222ul, result.Offsets["FFlagShared"]);
        client.Dispose();
    }

    [Fact]
    public async Task Fetch_retries_a_flaky_source_then_succeeds()
    {
        var handler = new FakeHttpHandler().When(UrlA,
            FakeHttpHandler.Reply.Fail(new HttpRequestException("boom")),
            FakeHttpHandler.Reply.Ok(HppA));
        var (source, _, client) = Build(handler);

        var result = await source.FetchAsync([UrlA]);

        Assert.True(result.Success);
        Assert.Equal(0xA1ul, result.Offsets["FFlagFromA"]);
        Assert.Equal(2, handler.HitsFor(UrlA));       // it did retry
        client.Dispose();
    }

    [Fact]
    public async Task Fetch_gives_up_after_the_attempt_budget_and_skips_that_source()
    {
        var handler = new FakeHttpHandler()
            .WhenHpp(UrlB, HppB)
            .When(UrlA, FakeHttpHandler.Reply.Fail(new HttpRequestException("down")));
        var (source, _, client) = Build(handler, attempts: 2);

        var result = await source.FetchAsync([UrlA, UrlB]);

        Assert.True(result.Success);                  // one good source is enough
        Assert.Equal(1, result.SourceCount);
        Assert.Equal(2, handler.HitsFor(UrlA));
        Assert.False(result.Offsets.ContainsKey("FFlagFromA"));
        Assert.Contains(result.Errors, e => e.Contains("a.example"));
        client.Dispose();
    }

    [Fact]
    public async Task Fetch_treats_non_success_status_as_a_failure()
    {
        var handler = new FakeHttpHandler()
            .When(UrlA, FakeHttpHandler.Reply.WithStatus(HttpStatusCode.NotFound));
        var (source, _, client) = Build(handler);

        var result = await source.FetchAsync([UrlA]);

        Assert.False(result.Success);
        Assert.Empty(result.Offsets);
        Assert.Contains("404", result.Summary);
        client.Dispose();
    }

    [Fact]
    public async Task Fetch_ignores_a_source_that_serves_no_offsets()
    {
        var handler = new FakeHttpHandler()
            .WhenHpp(UrlA, "<html>404 not found</html>")
            .WhenHpp(UrlB, HppB);
        var (source, _, client) = Build(handler);

        var result = await source.FetchAsync([UrlA, UrlB]);

        Assert.True(result.Success);
        Assert.Equal(1, result.SourceCount);          // A contributed nothing
        client.Dispose();
    }

    [Fact]
    public async Task Fetch_reports_failure_when_every_source_fails()
    {
        var handler = new FakeHttpHandler()
            .When(UrlA, FakeHttpHandler.Reply.Fail(new HttpRequestException("x")))
            .When(UrlB, FakeHttpHandler.Reply.Fail(new HttpRequestException("y")));
        var (source, _, client) = Build(handler, attempts: 1);

        var result = await source.FetchAsync([UrlA, UrlB]);

        Assert.False(result.Success);
        Assert.Empty(result.OkSources);
        Assert.Equal(2, result.Errors.Count);
        client.Dispose();
    }

    [Fact]
    public async Task Fetch_sends_a_browser_user_agent()
    {
        var handler = new FakeHttpHandler().WhenHpp(UrlA, HppA);
        var (source, _, client) = Build(handler);

        await source.FetchAsync([UrlA]);

        Assert.Contains("User-Agent", handler.FirstHeaders.Keys);
        Assert.Contains("Mozilla", handler.FirstHeaders["User-Agent"]);
        Assert.Contains("Cache-Control", handler.FirstHeaders.Keys);
        client.Dispose();
    }

    [Fact]
    public async Task Fetch_honours_caller_cancellation()
    {
        var handler = new FakeHttpHandler().WhenHpp(UrlA, HppA);
        var (source, _, client) = Build(handler);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => source.FetchAsync([UrlA], cts.Token));
        client.Dispose();
    }

    [Fact]
    public void HostOf_extracts_the_host_or_falls_back_gracefully()
    {
        Assert.Equal("imtheo.lol", OffsetSource.HostOf(OffsetSource.DefaultUrls[0]));
        Assert.Equal("raw.githubusercontent.com",
            OffsetSource.HostOf(OffsetSource.DefaultUrls[1]));
        Assert.Equal("garbage", OffsetSource.HostOf("garbage"));
    }

    [Fact]
    public void DefaultUrls_are_the_three_ported_sources()
    {
        Assert.Equal(3, OffsetSource.DefaultUrls.Length);
        Assert.Contains(OffsetSource.DefaultUrls, u => u.Contains("imtheo.lol"));
        Assert.Contains(OffsetSource.DefaultUrls, u => u.Contains("AxoIsAxo"));
        Assert.Contains(OffsetSource.DefaultUrls, u => u.Contains("UniversalOffsetDumper"));
        Assert.All(OffsetSource.DefaultUrls, u => u.EndsWith("FFlags.hpp"));
    }
}