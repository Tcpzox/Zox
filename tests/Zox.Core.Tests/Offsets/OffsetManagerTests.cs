using Zox.Core.Offsets;
using Xunit;

namespace Zox.Core.Tests;

public sealed class OffsetManagerTests : IDisposable
{
    private const string UrlA = "https://a.example/FFlags.hpp";
    private const string UrlB = "https://b.example/FFlags.hpp";

    private readonly string _dir;
    private readonly string _cachePath;
    private readonly FakeHttpHandler _handler = new();
    private readonly HttpClient _client;
    private readonly OffsetManager _mgr;

    public OffsetManagerTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "zox-off-" + Guid.NewGuid());
        _cachePath = Path.Combine(_dir, "cache", "offset_cache.json");
        _client = new HttpClient(_handler);
        _mgr = new OffsetManager(_cachePath, _client,
            delay: (_, _) => Task.CompletedTask);
    }

    public void Dispose()
    {
        _mgr.Dispose();
        _client.Dispose();
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private static readonly string[] TwoUrls = [UrlA, UrlB];

    // ------------------------------------------------------------- staleness

    [Theory]
    [InlineData("version-aaa", "version-aaa", 5, false)]  // same build
    [InlineData("version-aaa", "version-bbb", 5, true)]   // client updated
    [InlineData("version-AAA", "version-aaa", 5, false)]  // ids are case-blind
    [InlineData("version-aaa", "", 5, false)]             // no client known
    [InlineData("", "version-aaa", 5, false)]             // manual import: no claim
    [InlineData("", "", 0, true)]                         // nothing at all
    [InlineData("version-aaa", "version-aaa", 0, true)]   // empty table
    public void NeedsRefreshFor_decides_from_the_build_stamp(string table,
        string client, int count, bool expected)
    {
        // A table with no version claim is a manual import (its dump named no
        // build), and replacing that behind the user's back would be wrong; an
        // empty table has nothing to lose, so it is always worth fetching.
        Assert.Equal(expected, OffsetManager.NeedsRefreshFor(table, client, count));
    }

    // ------------------------------------------------------------- cache load

    [Fact]
    public void Constructor_loads_an_existing_cache()
    {
        new OffsetCache(_cachePath).Save(
            new Dictionary<string, ulong> { ["FFlagCached"] = 0x1234 },
            new OffsetMetadata("old.com", "2026-10-01T09:00:00", 1));

        using var mgr = new OffsetManager(_cachePath, _client);

        Assert.True(mgr.LoadedFromCache);
        Assert.Equal(0x1234ul, mgr.ResolveFuzzy("FFlagCached"));
        Assert.Equal("old.com", mgr.Metadata.Source);
    }

    [Fact]
    public void Constructor_with_no_cache_file_is_empty_and_not_flagged_cached()
    {
        Assert.Equal(0, _mgr.Count);
        Assert.False(_mgr.LoadedFromCache);
    }

    // ------------------------------------------------------------- fetch

    [Fact]
    public async Task Fetch_populates_the_table_and_writes_the_cache()
    {
        _handler.WhenHpp(UrlA, "uintptr_t FFlagFromA = 0xA1;")
                .WhenHpp(UrlB, "uintptr_t FFlagFromB = 0xB1;");

        var (ok, message) = await _mgr.FetchAsync(urls: TwoUrls);

        Assert.True(ok);
        Assert.Contains("2 source(s) answered", message);
        Assert.Equal(0xA1ul, _mgr.ResolveFuzzy("FFlagFromA"));
        Assert.Equal(0xB1ul, _mgr.ResolveFuzzy("FFlagFromB"));
        Assert.True(File.Exists(_cachePath));         // last-good persisted
        Assert.Contains("a.example", _mgr.Metadata.Source);
        Assert.False(_mgr.LoadedFromCache);
    }

    [Fact]
    public async Task Fetch_without_force_short_circuits_on_a_populated_table()
    {
        _handler.WhenHpp(UrlA, "uintptr_t FFlagFromA = 0xA1;");
        await _mgr.FetchAsync(urls: TwoUrls);
        int after = _handler.TotalRequests;

        var (ok, message) = await _mgr.FetchAsync(urls: TwoUrls);

        Assert.True(ok);
        Assert.StartsWith("cached · ", message);
        Assert.Equal(after, _handler.TotalRequests);   // no new HTTP traffic
    }

    [Fact]
    public async Task Fetch_with_force_ignores_the_cached_table()
    {
        _handler.WhenHpp(UrlA, "uintptr_t FFlagFromA = 0xA1;");
        await _mgr.FetchAsync(urls: TwoUrls);
        int after = _handler.TotalRequests;

        _handler.WhenHpp(UrlA, "uintptr_t FFlagFromA = 0xA2;");
        var (ok, _) = await _mgr.FetchAsync(force: true, urls: TwoUrls);

        Assert.True(ok);
        Assert.True(_handler.TotalRequests > after);
        Assert.Equal(0xA2ul, _mgr.ResolveFuzzy("FFlagFromA"));
    }

    [Fact]
    public async Task Fetch_failure_keeps_the_last_good_cache()
    {
        _handler.WhenHpp(UrlA, "uintptr_t FFlagFromA = 0xA1;");
        await _mgr.FetchAsync(urls: TwoUrls);

        // every source now fails; a forced refresh must not wipe the table
        _handler.When(UrlA, FakeHttpHandler.Reply.Fail(new HttpRequestException("offline")));
        var (ok, message) = await _mgr.FetchAsync(force: true, urls: TwoUrls);

        Assert.True(ok);
        Assert.Equal("last-good cache", message);
        Assert.Equal(0xA1ul, _mgr.ResolveFuzzy("FFlagFromA"));
    }

    [Fact]
    public async Task Fetch_failure_with_no_cache_reports_the_error()
    {
        _handler.When(UrlA, FakeHttpHandler.Reply.Fail(new HttpRequestException("offline")));

        var (ok, message) = await _mgr.FetchAsync(urls: TwoUrls);

        Assert.False(ok);
        Assert.Contains("a.example", message);
        Assert.Equal(0, _mgr.Count);
    }

    // ------------------------------------------------------------- import

    [Fact]
    public void ImportText_replaces_the_table_and_caches_it()
    {
        Assert.True(_mgr.ImportText("uintptr_t FFlagImported = 0x77;", out int count));
        Assert.True(count > 0);
        Assert.Equal(0x77ul, _mgr.ResolveFuzzy("FFlagImported"));
        Assert.True(File.Exists(_cachePath));
        Assert.Equal("clipboard", _mgr.Metadata.Source);
    }

    [Fact]
    public void ImportText_with_unusable_text_reports_failure()
    {
        Assert.False(_mgr.ImportText("this is not an offset table", out int count));
        Assert.Equal(0, count);
    }

    [Fact]
    public void MergeText_keeps_existing_entries_and_adds_new_ones()
    {
        _mgr.ImportText("uintptr_t FFlagFirst = 0x11;", out _);

        Assert.True(_mgr.MergeText("uintptr_t FFlagSecond = 0x22;", out _));

        Assert.Equal(0x11ul, _mgr.ResolveFuzzy("FFlagFirst"));
        Assert.Equal(0x22ul, _mgr.ResolveFuzzy("FFlagSecond"));
    }

    [Fact]
    public void MergeText_lets_the_imported_value_win_a_collision()
    {
        _mgr.ImportText("uintptr_t FFlagShared = 0x11;", out _);

        _mgr.MergeText("uintptr_t FFlagShared = 0x99;", out _);

        Assert.Equal(0x99ul, _mgr.ResolveFuzzy("FFlagShared"));
    }

    [Fact]
    public void ImportFile_reads_from_disk()
    {
        Directory.CreateDirectory(_dir);
        string hpp = Path.Combine(_dir, "FFlags.hpp");
        File.WriteAllText(hpp, "uintptr_t FFlagFromDisk = 0x1234;");

        Assert.True(_mgr.ImportFile(hpp, out int count));
        Assert.True(count > 0);
        Assert.Equal(0x1234ul, _mgr.ResolveFuzzy("FFlagFromDisk"));
    }

    [Fact]
    public void ImportFile_missing_path_reports_failure_instead_of_throwing()
    {
        Assert.False(_mgr.ImportFile(Path.Combine(_dir, "nope.hpp"), out int count));
        Assert.Equal(0, count);
    }

    // ------------------------------------------------------------- resolve

    [Fact]
    public void Resolve_and_HasOffset_pass_through_to_the_resolver()
    {
        _mgr.ImportText("uintptr_t FFlagDebugDisplayFPS = 0x1A2B;", out _);

        Assert.Equal(0x1A2Bul, _mgr.Resolve("FFlagDebugDisplayFPS"));
        Assert.True(_mgr.HasOffset("FFlagDebugDisplayFPS"));
        Assert.False(_mgr.HasOffset("FFlagNothingLikeThisExists"));
    }

    [Fact]
    public void SaveCache_persists_the_current_table()
    {
        _mgr.ImportText("uintptr_t FFlagPersisted = 0x42;", out _);

        Assert.True(_mgr.SaveCache());

        using var reopened = new OffsetManager(_cachePath, _client);
        Assert.Equal(0x42ul, reopened.ResolveFuzzy("FFlagPersisted"));
    }
}