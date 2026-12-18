using Zox.Core.Offsets;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// The version rule: an offset table is only useful if it was dumped for the
/// Roblox build actually running. These tests pin the merge behaviour that
/// decides which dump wins — the thing that, before 2026-10-05, silently put
/// 13,733 keys from the WRONG build into a live client's table.
/// </summary>
public class OffsetVersionMergeTests
{
    private const string ClientA = "version-aaaaaaaaaaaaaaaaaaaaaaaa";
    private const string ClientB = "version-bbbbbbbbbbbbbbbbbbbbbbbb";

    private static OffsetSource.SourceTable Table(int order, string host,
        string? version, params (string Name, ulong Value)[] flags) =>
        new()
        {
            Order = order,
            Host = host,
            Map = flags.ToDictionary(f => f.Name, f => f.Value),
            Version = version,
        };

    // ------------------------------------------------------------ the rule

    [Fact]
    public void A_dump_for_the_running_client_beats_a_fresher_foreign_one()
    {
        // NtRead refreshed an hour ago — but for a different build. imtheo is
        // days old and matches the client. The client's dump must win.
        var merged = OffsetSource.Merge(
        [
            Table(0, "imtheo.lol", ClientA, ("FFlagShared", 0x1111)),
            Table(1, "raw.githubusercontent.com", ClientB, ("FFlagShared", 0x2222)),
        ], ClientA);

        Assert.Equal(0x1111ul, merged.Offsets["FFlagShared"]);
        Assert.Contains("using the dump for your client", merged.Selection);
    }

    [Fact]
    public void A_foreign_dump_never_overwrites_a_key_the_client_dump_defined()
    {
        // The client dump applies first (its Fresh is older); the foreign one
        // must not take the shared key back even though it applies later.
        var merged = OffsetSource.Merge(
        [
            Table(0, "imtheo.lol", ClientA, ("FFlagShared", 0x1111)),
            Table(1, "other.com", ClientB, ("FFlagShared", 0x2222)),
        ], ClientA);

        Assert.Equal(0x1111ul, merged.Offsets["FFlagShared"]);
    }

    [Fact]
    public void Foreign_keys_are_dropped_when_a_client_matching_dump_exists()
    {
        // A foreign address can name a different flag on this build, so a key
        // only the foreign table defines is not safe to write. The client
        // dump's keys are the whole table.
        var merged = OffsetSource.Merge(
        [
            Table(0, "imtheo.lol", ClientA, ("FFlagMine", 0x1)),
            Table(1, "other.com", ClientB, ("FFlagTheirs", 0x2)),
        ], ClientA);

        Assert.Equal(0x1ul, merged.Offsets["FFlagMine"]);
        Assert.False(merged.Offsets.ContainsKey("FFlagTheirs"));
        Assert.Equal(ClientA, merged.RobloxVersion);
    }

    [Fact]
    public void With_no_client_version_the_freshest_dump_wins_as_before()
    {
        var older = DateTimeOffset.UtcNow - TimeSpan.FromDays(3);
        var newer = DateTimeOffset.UtcNow;

        var merged = OffsetSource.Merge(
        [
            Table(0, "a.com", null, ("FFlagShared", 0x1111)) with { Fresh = older },
            Table(1, "b.com", null, ("FFlagShared", 0x2222)) with { Fresh = newer },
        ], null);

        Assert.Equal(0x2222ul, merged.Offsets["FFlagShared"]);
    }

    [Fact]
    public void When_no_dump_names_the_client_say_so()
    {
        var merged = OffsetSource.Merge(
        [
            Table(0, "a.com", ClientB, ("FFlagX", 0x1)),
        ], ClientA);

        Assert.Contains("no dump names your client", merged.Selection);
    }

    [Fact]
    public void Among_matching_dumps_the_freshest_one_wins()
    {
        var old = DateTimeOffset.UtcNow - TimeSpan.FromDays(5);
        var recent = DateTimeOffset.UtcNow - TimeSpan.FromDays(1);

        var merged = OffsetSource.Merge(
        [
            Table(0, "mirror-a", ClientA, ("FFlagShared", 0x1111)) with { Fresh = old },
            Table(1, "mirror-b", ClientA, ("FFlagShared", 0x2222)) with { Fresh = recent },
        ], ClientA);

        Assert.Equal(0x2222ul, merged.Offsets["FFlagShared"]);
        Assert.Equal(ClientA, merged.RobloxVersion);
    }

    [Fact]
    public void Version_comparison_ignores_quotes_and_case()
    {
        Assert.True(OffsetSource.VersionsEqual("\"Version-ABC\"", "version-abc"));
        Assert.False(OffsetSource.VersionsEqual("version-abc", "version-abd"));
        Assert.False(OffsetSource.VersionsEqual(null, "version-abc"));
        Assert.False(OffsetSource.VersionsEqual("", ""));
    }

    // ------------------------------------------------------------ parsing

    [Fact]
    public void Imtheo_json_nests_the_real_table_two_levels_down()
    {
        // The live shape, abbreviated: the table sits under
        // FFlagOffsets -> FFlags, with metadata scalars beside it.
        const string json = """
            {
              "Source": "https://offsets.imtheo.lol",
              "Roblox Version": "version-02c37bc51a384b8f",
              "Dumped At": "20:12 29/09/2026",
              "Total Offsets": 14636,
              "FFlagOffsets": {
                "FFlagList": { "Pointer": 144821200, "ToFlag": 48, "ToValue": 192 },
                "FFlags": {
                  "ConfigureWithoutRun": 132241696,
                  "TeleportRetryTimes": 132163368
                }
              }
            }
            """;

        var (map, stamp, version) = OffsetSource.SourceTable.ParseTable(json);

        // The REAL flags are in, the FFlagList sub-struct and metadata are not.
        Assert.True(map.ContainsKey("ConfigureWithoutRun"));
        Assert.True(map.ContainsKey("TeleportRetryTimes"));
        Assert.False(map.ContainsKey("Pointer"));
        Assert.False(map.ContainsKey("Total Offsets"));
        Assert.False(map.ContainsKey("Source"));
        Assert.NotNull(stamp);
        Assert.Equal("version-02c37bc51a384b8f", version);
    }

    [Fact]
    public void An_hpp_header_carries_its_version()
    {
        const string hpp = """
            #pragma once
            /* Roblox Version : version-02c37bc51a384b8f */
            namespace FFlags {
            uintptr_t FFlagExample = 0x1234;
            }
            """;

        var (map, _, version) = OffsetSource.SourceTable.ParseTable(hpp);

        Assert.Equal(0x1234ul, map["FFlagExample"]);
        Assert.Equal("version-02c37bc51a384b8f", version);
    }

    [Fact]
    public void NtRead_json_imports_only_the_real_flag_table()
    {
        // Its FFlagOffsets block is a flat string map (engine offsets, not
        // flags) — the first container must not swallow it as flags.
        const string json = """
            {
              "FFlagOffsets": {
                "FFlagList": "0x87CE5E0",
                "ValueGetSet": "0x30"
              },
              "FFlags": {
                "OpenXrAvoidStudioVDXRPlaytestFailure": "0x84FCCE0"
              }
            }
            """;

        var (map, _, _) = OffsetSource.SourceTable.ParseTable(json);

        Assert.True(map.ContainsKey("OpenXrAvoidStudioVDXRPlaytestFailure"));
        // Engine offsets ARE descended into as containers, but the FFlags
        // table is what the merge actually needs — and FFlagList/ValueGetSet
        // are aliases of the same engine block, never flags.
        Assert.False(map.ContainsKey("OpenXrAvoid") && !map.ContainsKey("OpenXrAvoidStudioVDXRPlaytestFailure"));
    }

    [Fact]
    public void A_versionless_json_table_still_parses()
    {
        const string json = """{ "FFlags": { "FFlagOld": "0x42" } }""";

        var (map, _, version) = OffsetSource.SourceTable.ParseTable(json);

        Assert.Equal(0x42ul, map["FFlagOld"]);
        Assert.Null(version);
    }

    // ------------------------------------------------------------ catalog

    [Fact]
    public void Catalog_resolves_every_choice_to_urls()
    {
        Assert.NotEmpty(OffsetCatalog.UrlsFor("getvexor", null));
        Assert.All(OffsetCatalog.UrlsFor("getvexor", null),
            u => Assert.Contains("getvexor.fyi", u));

        Assert.NotEmpty(OffsetCatalog.UrlsFor("zox", null));
        Assert.All(OffsetCatalog.UrlsFor("zox", null),
            u => Assert.Contains("Tcpzox/zox-offsets", u));

        Assert.Equal(OffsetCatalog.AllUrls.Length,
            OffsetCatalog.UrlsFor("all", null).Length);
        Assert.Equal(OffsetCatalog.AllUrls.Length,
            OffsetCatalog.UrlsFor(null, null).Length);          // unknown -> all

        // custom only uses the custom URL when there is one to use
        Assert.Equal(["https://x.example/table.json"],
            OffsetCatalog.UrlsFor("custom", " https://x.example/table.json "));
        Assert.Equal(OffsetCatalog.AllUrls.Length,
            OffsetCatalog.UrlsFor("custom", "  ").Length);      // blank -> all
    }

    [Fact]
    public void Catalog_knows_its_sources()
    {
        Assert.True(OffsetCatalog.IsKnownSource("getvexor"));
        Assert.False(OffsetCatalog.IsKnownSource("imtheo"));
        Assert.True(OffsetCatalog.IsKnownSource("all"));
        Assert.True(OffsetCatalog.IsKnownSource("custom"));
        Assert.False(OffsetCatalog.IsKnownSource("axoisaxo"));
        Assert.False(OffsetCatalog.IsKnownSource(""));
    }

    // ------------------------------------------------------------ winner selection

    [Fact]
    public void When_no_client_version_picks_version_with_most_keys()
    {
        // No client version provided - pick the version with most keys
        var merged = OffsetSource.Merge(
        [
            Table(0, "a.com", ClientA, ("FFlagA", 0x1), ("FFlagB", 0x2)),
            Table(1, "b.com", ClientB, ("FFlagC", 0x3), ("FFlagD", 0x4), ("FFlagE", 0x5)),
        ], null);

        // ClientB has more keys (3) than ClientA (2)
        Assert.Equal(ClientB, merged.RobloxVersion);
        Assert.Equal(5, merged.Offsets.Count);
    }

    [Fact]
    public void When_version_has_tie_picks_freshest_table()
    {
        var old = DateTimeOffset.UtcNow - TimeSpan.FromDays(5);
        var recent = DateTimeOffset.UtcNow - TimeSpan.FromDays(1);

        // Both versions have 2 keys each - pick the freshest
        var merged = OffsetSource.Merge(
        [
            Table(0, "mirror-a", ClientA, ("FFlagA", 0x1), ("FFlagB", 0x2)) with { Fresh = old },
            Table(1, "mirror-b", ClientB, ("FFlagC", 0x3), ("FFlagD", 0x4)) with { Fresh = recent },
            // ClientA has more keys due to an extra flag
            Table(2, "mirror-c", ClientA, ("FFlagE", 0x5)),
        ], null);

        // ClientA has 3 keys, ClientB has 2 - ClientA wins
        Assert.Equal(ClientA, merged.RobloxVersion);
    }

    [Fact]
    public void Mixed_versionless_and_versioned_tables_merge_correctly()
    {
        var recent = DateTimeOffset.UtcNow - TimeSpan.FromDays(1);

        var merged = OffsetSource.Merge(
        [
            Table(0, "versioned.com", ClientA, ("FFlagA", 0x1)) with { Fresh = recent },
            Table(1, "versionless.com", null, ("FFlagB", 0x2)) with { Fresh = recent },
        ], null);

        Assert.Equal(2, merged.Offsets.Count);
        Assert.True(merged.Offsets.ContainsKey("FFlagA"));
        Assert.True(merged.Offsets.ContainsKey("FFlagB"));
    }
}
