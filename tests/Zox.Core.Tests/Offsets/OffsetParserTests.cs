using Zox.Core.Flags;
using Zox.Core.Offsets;
using Xunit;

namespace Zox.Core.Tests;

public class OffsetParserTests
{
    private const string SampleHpp = """
        // generated header - comments like this must be ignored
        #pragma once
        #include <cstdint>

        uintptr_t FFlagDebugDisplayFPS = 0x1A2B3C4D;
        uint32_t DFIntTaskSchedulerTargetFps = 0x00FF4280;
        const uintptr_t FStringPlaceName = 0x7FF612340000;
        DWORD FFlagDebugAllowScriptInjection = 0xDEADBEEF;
        size_t FLogNetworkTraffic = 0x1234;
        uint64_t SFIntSomething = 0xABCDEF0123456789;

        // these must NOT match
        void SomeFunction(uintptr_t notAnOffset) {}
        int ComputeThing() { return 0x999; }
        const char* kName = "0x1234";
        uintptr_t FFlagNoHexValue = 4096;
        """;

    [Fact]
    public void ParseHpp_reads_each_supported_declaration_form()
    {
        var map = OffsetParser.ParseHpp(SampleHpp);

        Assert.Equal(0x1A2B3C4Dul, map["FFlagDebugDisplayFPS"]);
        Assert.Equal(0x00FF4280ul, map["DFIntTaskSchedulerTargetFps"]);
        Assert.Equal(0x7FF612340000ul, map["FStringPlaceName"]);
        Assert.Equal(0xDEADBEEFul, map["FFlagDebugAllowScriptInjection"]);
        Assert.Equal(0x1234ul, map["FLogNetworkTraffic"]);
        Assert.Equal(0xABCDEF0123456789ul, map["SFIntSomething"]);
    }

    [Fact]
    public void ParseHpp_registers_prefix_stripped_alias()
    {
        var map = OffsetParser.ParseHpp(SampleHpp);

        Assert.Equal(0x1A2B3C4Dul, map["DebugDisplayFPS"]);
        Assert.Equal(0xABCDEF0123456789ul, map["Something"]);
    }

    [Fact]
    public void ParseHpp_ignores_non_declarations()
    {
        var map = OffsetParser.ParseHpp(SampleHpp);

        Assert.False(map.ContainsKey("notAnOffset"));
        Assert.False(map.ContainsKey("ComputeThing"));
        Assert.False(map.ContainsKey("kName"));
        // decimal literal without 0x is not an offset form we accept
        Assert.False(map.ContainsKey("FFlagNoHexValue"));
    }

    [Fact]
    public void ParseHpp_handles_empty_and_null()
    {
        Assert.Empty(OffsetParser.ParseHpp(null));
        Assert.Empty(OffsetParser.ParseHpp(""));
        Assert.Empty(OffsetParser.ParseHpp("nothing to see here"));
    }

    [Fact]
    public void ParseJson_reads_hex_strings_numbers_and_skips_bad_values()
    {
        const string json = """
            {
              "FFlagDebugDisplayFPS": "0x1A2B3C4D",
              "DFIntTaskSchedulerTargetFps": 12345678,
              "FFlagBroken": "not-a-number",
              "FFlagNull": null,
              "FFlagArray": [1, 2],
              "FFlagFloatish": 4096.0
            }
            """;

        var map = OffsetParser.ParseJson(json);

        Assert.Equal(0x1A2B3C4Dul, map["FFlagDebugDisplayFPS"]);
        Assert.Equal(12345678ul, map["DFIntTaskSchedulerTargetFps"]);
        Assert.Equal(4096ul, map["FFlagFloatish"]);
        Assert.False(map.ContainsKey("FFlagBroken"));
        Assert.False(map.ContainsKey("FFlagNull"));
        Assert.False(map.ContainsKey("FFlagArray"));
    }

    [Fact]
    public void ParseJson_registers_prefix_stripped_alias()
    {
        var map = OffsetParser.ParseJson("""{"FFlagDebugDisplayFPS": "0x1A2B"}""");

        Assert.Equal(0x1A2Bul, map["DebugDisplayFPS"]);
    }

    [Fact]
    public void ParseJson_treats_bare_digit_strings_as_hex_like_vanta()
    {
        // Documented quirk carried over from python int(str(v), 16):
        // string values are hex, so "1A2B" == "0x1A2B".
        var map = OffsetParser.ParseJson("""{"FFlagA": "1A2B", "FFlagB": "0x1A2B"}""");

        Assert.Equal(0x1A2Bul, map["FFlagA"]);
        Assert.Equal(map["FFlagA"], map["FFlagB"]);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("")]
    [InlineData("[1, 2, 3]")]
    [InlineData("{ not json at all")]
    public void ParseJson_returns_empty_for_unusable_input(string text)
    {
        Assert.Empty(OffsetParser.ParseJson(text));
    }

    [Fact]
    public void ParseFile_picks_parser_by_extension()
    {
        string dir = Path.Combine(Path.GetTempPath(), "zox-parse-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        try
        {
            string hpp = Path.Combine(dir, "FFlags.hpp");
            File.WriteAllText(hpp, "uintptr_t FFlagFromHeader = 0x1111;");
            string json = Path.Combine(dir, "offsets.json");
            File.WriteAllText(json, """{"FFlagFromJson": "0x2222"}""");
            string txt = Path.Combine(dir, "offsets.txt");
            File.WriteAllText(txt, """{"FFlagFromTxt": "0x3333"}""");

            Assert.Equal(0x1111ul, OffsetParser.ParseFile(hpp)["FFlagFromHeader"]);
            Assert.Equal(0x2222ul, OffsetParser.ParseFile(json)["FFlagFromJson"]);
            // .txt holding JSON falls back through HPP to JSON
            Assert.Equal(0x3333ul, OffsetParser.ParseFile(txt)["FFlagFromTxt"]);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ParseFile_missing_file_is_empty_not_an_exception()
    {
        string missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".hpp");

        Assert.Empty(OffsetParser.ParseFile(missing));
    }

    [Fact]
    public void ParseText_detects_hpp_then_json()
    {
        var fromHpp = OffsetParser.ParseText("uintptr_t FFlagX = 0x1;");
        var fromJson = OffsetParser.ParseText("""{"FFlagX": "0x1"}""");

        Assert.Equal(0x1ul, fromHpp["FFlagX"]);
        Assert.Equal(0x1ul, fromJson["FFlagX"]);
    }

    [Fact]
    public void Parsed_names_resolve_through_CleanPrefix_for_both_spellings()
    {
        // the alias trick only helps because CleanPrefix is symmetric
        var map = OffsetParser.ParseHpp("uintptr_t FFlagDebugDisplayFPS = 0x5;");

        Assert.Equal("DebugDisplayFPS", FlagTypes.CleanPrefix("FFlagDebugDisplayFPS"));
        Assert.Equal(map["FFlagDebugDisplayFPS"], map["DebugDisplayFPS"]);
    }

    // ------------------------------------------------------ nested tables

    [Fact]
    public void ParseJsonTable_descends_into_the_fflags_container()
    {
        // NtReadVirtualMemory's shape: the real flag table sits under "FFlags"
        // next to an "FFlagOffsets" block of ENGINE offsets that are not flags
        // and must not enter the table.
        const string ntread = """
            {
              "FFlagOffsets": { "TaskSchedulerTargetFps": "0x1111" },
              "FFlags": { "FFlagDebugDisplayFPS": "0x2222" }
            }
            """;

        var (map, freshness) = OffsetParser.ParseJsonTable(ntread);

        Assert.Equal(0x2222ul, map["FFlagDebugDisplayFPS"]);
        Assert.False(map.ContainsKey("TaskSchedulerTargetFps"));
        Assert.Null(freshness);
    }

    [Fact]
    public void ParseJsonTable_keeps_metadata_scalars_out_of_the_table()
    {
        // imtheo's shape: metadata parked beside the table. "Total Offsets"
        // would otherwise import as a flag named exactly that.
        const string imtheo = """
            {
              "Source": "imtheo.lol",
              "Roblox Version": "version-02c37bc51a384b8f",
              "Total Offsets": 14636,
              "FFlags": { "FFlagDebugDisplayFPS": "0x1A2B" }
            }
            """;

        var (map, _) = OffsetParser.ParseJsonTable(imtheo);

        Assert.Single(map, kv => kv.Key == "FFlagDebugDisplayFPS");
        Assert.False(map.ContainsKey("Total Offsets"));
        Assert.False(map.ContainsKey("Source"));
    }

    [Fact]
    public void ParseJsonTable_reports_the_dump_stamp()
    {
        const string json = """
            {
              "Dumped At": "20:12 29/09/2026",
              "FFlags": { "FFlagDebugDisplayFPS": "0x1" }
            }
            """;

        var (_, freshness) = OffsetParser.ParseJsonTable(json);

        Assert.Equal(new DateTimeOffset(2026, 9, 29, 20, 12, 0, TimeSpan.Zero),
            freshness);
    }

    [Fact]
    public void ParseJsonTable_reads_a_unix_stamp_from_our_metadata_block()
    {
        // our own cache envelope: {"metadata": {"ts": ...}, "offsets": {...}}
        const string json = """
            {
              "metadata": { "ts": 1789000000 },
              "offsets": { "FFlagDebugDisplayFPS": "0x1" }
            }
            """;

        var (map, freshness) = OffsetParser.ParseJsonTable(json);

        Assert.Equal(0x1ul, map["FFlagDebugDisplayFPS"]);
        Assert.NotNull(freshness);
        Assert.Equal(2026, freshness!.Value.UtcDateTime.Year);
    }

    [Fact]
    public void ParseJsonTable_still_parses_a_flat_table()
    {
        var (map, freshness) =
            OffsetParser.ParseJsonTable("""{"FFlagDebugDisplayFPS": "0x9"}""");

        Assert.Equal(0x9ul, map["FFlagDebugDisplayFPS"]);
        Assert.Null(freshness);                       // nothing dates it
    }

    [Fact]
    public void ParseJsonTable_returns_empty_for_non_json()
    {
        var (map, freshness) = OffsetParser.ParseJsonTable("uintptr_t X = 0x1;");

        Assert.Empty(map);
        Assert.Null(freshness);
    }
}