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

    // ------------------------------------------------------------ union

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

    // ------------------------------------------------------------ conflicts

    [Fact]
    public async Task Fetch_lets_a_later_source_win_a_key_collision_when_nobody_is_dated()
    {
        // union semantics, ported from python's merged.update(parsed): with no
        // stamps anywhere, list order decides. The alias (Shared) is parsed too,
        // so there are 2 keys per flag entry - hence 2 conflicts.
        var handler = new FakeHttpHandler()
            .WhenHpp(UrlA, """uintptr_t FFlagShared = 0x1111; uintptr_t FFlagOnlyA = 0xAA;""")
            .WhenHpp(UrlB, "uintptr_t FFlagShared = 0x2222;");
        var (source, _, client) = Build(handler);

        var result = await source.FetchAsync([UrlA, UrlB]);

        // B is later and wins, A's unique key is preserved
        Assert.Equal(0x2222ul, result.Offsets["FFlagShared"]);
        Assert.Equal(0xAAul, result.Offsets["FFlagOnlyA"]);
        // 2 conflicts: FFlagShared and its alias "Shared"
        Assert.Equal(2, result.Conflicts);
        client.Dispose();
    }

    [Fact]
    public async Task Fetch_lets_the_freshest_dump_win_even_when_listed_first()
    {
        // imtheo ships "Dumped At" stamps; NtRead refreshes with every deploy.
        // Two dumps of DIFFERENT Roblox builds disagree on shared keys — the
        // disagreement is real data, and the newer build's value is the answer.
        // The alias (Shared) is parsed too, so there are 2 keys per flag entry - hence 2 conflicts.
        var older = new DateTimeOffset(2026, 9, 20, 12, 0, 0, TimeSpan.Zero);
        var newer = new DateTimeOffset(2026, 9, 29, 20, 12, 0, TimeSpan.Zero);

        var handler = new FakeHttpHandler()
            .When(UrlA, FakeHttpHandler.Reply.Ok(
                "uintptr_t FFlagShared = 0x1111;", newer))
            .When(UrlB, FakeHttpHandler.Reply.Ok(
                "uintptr_t FFlagShared = 0x2222;", older));
        var (source, _, client) = Build(handler);

        var result = await source.FetchAsync([UrlA, UrlB]);

        // A is listed first but carries the NEWER stamp, so A wins even though B is applied after it.
        Assert.Equal(0x1111ul, result.Offsets["FFlagShared"]);
        // 2 conflicts: FFlagShared and its alias "Shared"
        Assert.Equal(2, result.Conflicts);
        Assert.Equal("a.example", result.OkSources[0]);   // newest first
        client.Dispose();
    }

    [Fact]
    public async Task Fetch_lets_a_json_stamp_beat_an_undated_header()
    {
        // The JSON endpoint's own "Dumped At" stamp dates the table without any
        // HTTP header; an undated source loses to any dated one.
        var handler = new FakeHttpHandler()
            .WhenHpp(UrlA, """
                {"Dumped At": "20:12 29/09/2026", "FFlags": {"FFlagShared": "0x1111"}}
                """)
            .WhenHpp(UrlB, "uintptr_t FFlagShared = 0x2222;");
        var (source, _, client) = Build(handler);

        var result = await source.FetchAsync([UrlA, UrlB]);

        // Undated sorts as DateTimeOffset.MinValue, so B applies FIRST and the
        // stamped JSON applies LAST — the dated dump wins the collision even
        // though B is free to overwrite anything it likes before that.
        Assert.Equal(0x1111ul, result.Offsets["FFlagShared"]);
        client.Dispose();
    }

    [Fact]
    public async Task Fetch_counts_only_real_conflicts()
    {
        // one shared key disagrees (FFlagShared and its alias "Shared"), two keys are unique to their source;
        // newer source (B) wins the shared key
        var older = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
        var newer = new DateTimeOffset(2026, 9, 2, 0, 0, 0, TimeSpan.Zero);

        var handler = new FakeHttpHandler()
            .When(UrlA, FakeHttpHandler.Reply.Ok(
                "uintptr_t FFlagShared = 0x1; uintptr_t FFlagOnlyA = 0x2;", older))
            .When(UrlB, FakeHttpHandler.Reply.Ok(
                "uintptr_t FFlagShared = 0x3; uintptr_t FFlagOnlyB = 0x4;", newer));
        var (source, _, client) = Build(handler);

        var result = await source.FetchAsync([UrlA, UrlB]);

        // 2 conflicts: FFlagShared and its alias "Shared"
        Assert.Equal(2, result.Conflicts);
        Assert.Equal(0x3ul, result.Offsets["FFlagShared"]);   // newer B wins
        Assert.Equal(0x2ul, result.Offsets["FFlagOnlyA"]);
        Assert.Equal(0x4ul, result.Offsets["FFlagOnlyB"]);
        client.Dispose();
    }

    [Fact]
    public async Task Fetch_agreeing_sources_produce_no_conflicts()
    {
        var handler = new FakeHttpHandler()
            .WhenHpp(UrlA, "uintptr_t FFlagShared = 0x7;")
            .WhenHpp(UrlB, "uintptr_t FFlagShared = 0x7;");
        var (source, _, client) = Build(handler);

        var result = await source.FetchAsync([UrlA, UrlB]);

        Assert.Equal(0, result.Conflicts);
        Assert.Equal(0x7ul, result.Offsets["FFlagShared"]);
        client.Dispose();
    }

    // ------------------------------------------------------------ retries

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
            .When(UrlA, FakeHttpHandler.Reply.WithStatus(System.Net.HttpStatusCode.NotFound));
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

    // ------------------------------------------------------------ request shape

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
            () => source.FetchAsync([UrlA], null, cts.Token));
        client.Dispose();
    }

    // ------------------------------------------------------------ defaults

    [Fact]
    public void HostOf_extracts_the_host_or_falls_back_gracefully()
    {
        // DefaultUrls now has 11 URLs (5 community sources × 2 variants, plus ours)
        Assert.Equal("imtheo.lol", OffsetSource.HostOf(OffsetSource.DefaultUrls[0]));
        Assert.Equal("imtheo.lol", OffsetSource.HostOf(OffsetSource.DefaultUrls[1]));
        Assert.Equal("imtheo.lol", OffsetSource.HostOf(OffsetSource.DefaultUrls[2]));
        Assert.Equal("imtheo.lol", OffsetSource.HostOf(OffsetSource.DefaultUrls[3]));
        Assert.Equal("imtheo.lol", OffsetSource.HostOf(OffsetSource.DefaultUrls[4]));
        Assert.Equal("imtheo.lol", OffsetSource.HostOf(OffsetSource.DefaultUrls[5]));
        Assert.Equal("imtheo.lol", OffsetSource.HostOf(OffsetSource.DefaultUrls[6]));
        Assert.Equal("imtheo.lol", OffsetSource.HostOf(OffsetSource.DefaultUrls[7]));
        Assert.Equal("raw.githubusercontent.com",
            OffsetSource.HostOf(OffsetSource.DefaultUrls[8]));
        Assert.Equal("raw.githubusercontent.com",
            OffsetSource.HostOf(OffsetSource.DefaultUrls[9]));
        Assert.Equal("garbage", OffsetSource.HostOf("garbage"));
    }

    [Fact]
    public void DefaultUrls_are_the_live_sources()
    {
        // Measured 2026-10-04: imtheo.lol 14,636 flags (JSON + HPP of the same
        // dump), NtReadVirtualMemory 14,341; union 15,244. The list now includes
        // FFlagsHex, Offsets, OffsetsHex variants for maximum coverage.
        // The two GitHub HPPs that used to sit here (AxoIsAxo/roblox-fflags,
        // luau/UniversalOffsetDumper) both return 404 and were removed.
        // Last entry is our own published table: appended, not prepended, so the
        // per-key freshness stamps keep deciding the merge rather than position.
        Assert.Equal(11, OffsetSource.DefaultUrls.Length);
        Assert.Contains("Tcpzox/zox-offsets", OffsetSource.DefaultUrls[10]);
        Assert.EndsWith("FFlags.json", OffsetSource.DefaultUrls[10]);

        // JSON first: its "Dumped At" stamp is what dates imtheo's flags.
        Assert.Contains("imtheo.lol", OffsetSource.DefaultUrls[0]);
        Assert.EndsWith("FFlags.json", OffsetSource.DefaultUrls[0]);

        Assert.Contains("imtheo.lol", OffsetSource.DefaultUrls[1]);
        Assert.EndsWith("FFlags.hpp", OffsetSource.DefaultUrls[1]);

        // FFlagsHex variants
        Assert.EndsWith("FFlagsHex.json", OffsetSource.DefaultUrls[2]);
        Assert.EndsWith("FFlagsHex.hpp", OffsetSource.DefaultUrls[3]);

        // External offsets variants
        Assert.EndsWith("Offsets.json", OffsetSource.DefaultUrls[4]);
        Assert.EndsWith("Offsets.hpp", OffsetSource.DefaultUrls[5]);
        Assert.EndsWith("OffsetsHex.json", OffsetSource.DefaultUrls[6]);
        Assert.EndsWith("OffsetsHex.hpp", OffsetSource.DefaultUrls[7]);

        // NtReadVirtualMemory last
        Assert.Contains("NtReadVirtualMemory", OffsetSource.DefaultUrls[8]);

        Assert.DoesNotContain(OffsetSource.DefaultUrls, u => u.Contains("AxoIsAxo"));
        Assert.DoesNotContain(OffsetSource.DefaultUrls, u => u.Contains("UniversalOffsetDumper"));
    }
}
