using Zox.Core.Offsets;
using Xunit;

namespace Zox.Core.Tests;

public sealed class OffsetCacheTests : IDisposable
{
    private readonly string _dir;
    private readonly string _path;

    public OffsetCacheTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "zox-cache-" + Guid.NewGuid());
        _path = Path.Combine(_dir, "nested", "offset_cache.json");
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void Save_then_Load_round_trips_values_and_metadata()
    {
        var cache = new OffsetCache(_path);
        var meta = new OffsetMetadata("a.com + b.com", "2026-10-02T10:00:00", 4);

        Assert.True(cache.Save(new Dictionary<string, ulong>
        {
            ["FFlagA"] = 0x1A2B,
            ["FFlagB"] = 0xDEADBEEF,
        }, meta));

        var (offsets, loadedMeta) = cache.Load();

        Assert.Equal(0x1A2Bul, offsets["FFlagA"]);
        Assert.Equal(0xDEADBEEFul, offsets["FFlagB"]);
        Assert.Equal(meta, loadedMeta);
    }

    [Fact]
    public void Save_writes_hex_strings_for_vanta_schema_compat()
    {
        var cache = new OffsetCache(_path);
        cache.Save(new Dictionary<string, ulong> { ["FFlagA"] = 0x1A2B },
                   OffsetMetadata.Empty);

        string raw = File.ReadAllText(_path);

        // Phase 8 imports Vanta's cache; the shape has to match exactly
        Assert.Contains("\"offsets\"", raw);
        Assert.Contains("\"metadata\"", raw);
        Assert.Contains("\"0x1a2b\"", raw);
    }

    [Fact]
    public void Save_creates_missing_directories()
    {
        var cache = new OffsetCache(_path);

        Assert.False(Directory.Exists(Path.GetDirectoryName(_path)));
        Assert.True(cache.Save(new Dictionary<string, ulong> { ["A"] = 1 },
                               OffsetMetadata.Empty));
        Assert.True(File.Exists(_path));
    }

    [Fact]
    public void Save_is_atomic_and_leaves_no_temp_file()
    {
        var cache = new OffsetCache(_path);
        cache.Save(new Dictionary<string, ulong> { ["A"] = 1 },
                   OffsetMetadata.Empty);

        Assert.False(File.Exists(_path + ".tmp"));
    }

    [Fact]
    public void Load_missing_file_is_empty_not_an_exception()
    {
        var cache = new OffsetCache(_path);

        var (offsets, meta) = cache.Load();

        Assert.Empty(offsets);
        Assert.Equal(OffsetMetadata.Empty, meta);
        Assert.False(cache.Exists);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("[1,2,3]")]
    [InlineData("null")]
    public void Load_corrupt_file_falls_back_to_empty(string raw)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, raw);

        var (offsets, meta) = new OffsetCache(_path).Load();

        Assert.Empty(offsets);
        Assert.Equal(OffsetMetadata.Empty, meta);
    }

    [Fact]
    public void Load_drops_only_the_unusable_entries()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, """
            {
              "metadata": { "source": "x.com", "updated": "2026-10-02T10:00:00", "count": 3 },
              "offsets": {
                "Good": "0x1111",
                "AlsoGood": 2222,
                "Bad": "zzzz",
                "Null": null
              }
            }
            """);

        var (offsets, meta) = new OffsetCache(_path).Load();

        Assert.Equal(0x1111ul, offsets["Good"]);
        Assert.Equal(2222ul, offsets["AlsoGood"]);       // numeric cache value
        Assert.False(offsets.ContainsKey("Bad"));
        Assert.False(offsets.ContainsKey("Null"));
        Assert.Equal("x.com", meta.Source);
        Assert.Equal(3, meta.Count);
    }

    [Fact]
    public void Load_file_without_offsets_key_yields_empty_table()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, """{"metadata": {"source": "x.com"}}""");

        var (offsets, meta) = new OffsetCache(_path).Load();

        Assert.Empty(offsets);
        Assert.Equal("x.com", meta.Source);             // metadata still loads
    }

    [Fact]
    public void Metadata_UpdatedDate_returns_the_date_part()
    {
        var meta = new OffsetMetadata("", "2026-10-02T10:00:00", 0);

        Assert.Equal("2026-10-02", meta.UpdatedDate);
        Assert.Equal("", OffsetMetadata.Empty.UpdatedDate);
    }

    [Fact]
    public void Fresh_metadata_stamps_local_time_and_count()
    {
        var meta = OffsetMetadata.Fresh("a.com", 12);

        Assert.Equal("a.com", meta.Source);
        Assert.Equal(12, meta.Count);
        Assert.Equal(DateTime.Now.Year,
            int.Parse(meta.Updated[..4], System.Globalization.CultureInfo.InvariantCulture));
    }
}