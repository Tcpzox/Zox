using Zox.Core.Flags;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// The shapes people actually paste, and what the sanitizer makes of them.
/// Every case here is a real half-JSON failure the importer used to answer
/// with "0 flags".
/// </summary>
public class FlagJsonSanitizerTests
{
    // ------------------------------------------------------------ untouched

    [Theory]
    [InlineData("""{"FFlagA": "true", "DFIntB": "60"}""")]
    [InlineData("""[{"name":"FFlagA","value":"true","type":"bool"}]""")]
    [InlineData("{}")]
    public void Sanitize_leaves_valid_json_alone(string json)
    {
        var repair = FlagJsonSanitizer.Sanitize(json);

        Assert.False(repair.Changed);
        Assert.Empty(repair.Fixes);
        Assert.Equal(json, repair.Text);
    }

    // ------------------------------------------------------------ braces

    [Theory]
    [InlineData("FFlagFoo: \"true\", DFIntBar: \"60\"", 2)]
    [InlineData("FFlagFoo: \"true\",", 1)]
    public void Sanitize_wraps_a_bare_flag_list_in_braces(string pasted, int expected)
    {
        var repair = FlagJsonSanitizer.Sanitize(pasted);

        Assert.True(repair.Changed);
        Assert.Contains(repair.Fixes, f => f.Contains("wrapped"));
        Assert.Equal(expected, FlagsImporter.Parse(repair.Text).Count);
    }

    [Fact]
    public void Sanitize_quotes_bare_keys()
    {
        var repair = FlagJsonSanitizer.Sanitize("""{ FFlagFoo: true, DFIntBar: 60 }""");

        Assert.Contains(repair.Fixes, f => f.Contains("bare"));
        Assert.Equal(2, FlagsImporter.Parse(repair.Text).Count);
    }

    [Fact]
    public void Sanitize_closes_unclosed_braces()
    {
        var repair = FlagJsonSanitizer.Sanitize("{\"FFlagFoo\": \"true\"");

        Assert.Contains(repair.Fixes, f => f.Contains("closed"));
        Assert.Single(FlagsImporter.Parse(repair.Text));
    }

    // ------------------------------------------------------------ commas

    [Fact]
    public void Sanitize_drops_a_trailing_comma_before_the_closing_brace()
    {
        var repair = FlagJsonSanitizer.Sanitize(
            """{"FFlagFoo": "true", "DFIntBar": "60",}""");

        Assert.Contains(repair.Fixes, f => f.Contains("trailing comma"));
        Assert.Equal(2, FlagsImporter.Parse(repair.Text).Count);
    }

    // ------------------------------------------------------------ strings

    [Fact]
    public void Sanitize_converts_single_quoted_pairs()
    {
        var repair = FlagJsonSanitizer.Sanitize("""{'FFlagFoo': 'true'}""");

        Assert.Contains(repair.Fixes, f => f.Contains("single quotes"));
        Assert.Single(FlagsImporter.Parse(repair.Text));
    }

    [Fact]
    public void Sanitize_converts_python_literals()
    {
        var repair = FlagJsonSanitizer.Sanitize(
            """{"FFlagFoo": True, "FFlagBar": False, "FFlagBaz": None}""");

        Assert.Contains(repair.Fixes, f => f.Contains("python"));
        var flags = FlagsImporter.Parse(repair.Text);
        Assert.Equal(3, flags.Count);
        Assert.Equal("true", flags[0].Value);
        Assert.Equal("false", flags[1].Value);
        Assert.Equal("", flags[2].Value);          // None -> null -> ""
    }

    [Fact]
    public void Sanitize_does_not_touch_quotes_inside_values()
    {
        // the string-aware passes must keep a value that CONTAINS json-ish
        // characters intact, not "repair" it into something else
        var repair = FlagJsonSanitizer.Sanitize(
            """{"FStringNote": "keep ,} and {'this'} as-is"}""");

        Assert.False(repair.Changed);
        Assert.Equal("keep ,} and {'this'} as-is",
            FlagsImporter.Parse(repair.Text)[0].Value);
    }

    // ------------------------------------------------------------ the = form

    [Fact]
    public void Sanitize_reads_the_python_equals_form()
    {
        // python's dict repr uses ": " but hand-written flag dumps often use
        // " = " — and when there are no quotes either, the key quoting pass
        // must see the colon the "=" pass creates FIRST.
        var repair = FlagJsonSanitizer.Sanitize("""FFlagFoo = true""");

        Assert.Single(FlagsImporter.Parse(repair.Text));
        Assert.Contains(repair.Fixes, f => f.Contains("= with :"));
    }

    // ------------------------------------------------------------ comments

    [Fact]
    public void Sanitize_strips_comments_but_not_inside_values()
    {
        var repair = FlagJsonSanitizer.Sanitize("""
            { // a line comment
              "FFlagFoo": "true", /* block */
              "FStringNote": "keep // this"
            }
            """);

        Assert.Contains(repair.Fixes, f => f.Contains("comment"));
        var flags = FlagsImporter.Parse(repair.Text);
        Assert.Equal(2, flags.Count);
        Assert.Equal("keep // this", flags[1].Value);
    }

    // ------------------------------------------------------------ misc

    [Fact]
    public void Sanitize_strips_a_byte_order_mark()
    {
        var repair = FlagJsonSanitizer.Sanitize("\uFEFF{\"FFlagFoo\": \"true\"}");

        Assert.Contains(repair.Fixes, f => f.Contains("byte-order mark"));
        Assert.Single(FlagsImporter.Parse(repair.Text));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("42")]
    [InlineData("")]
    [InlineData(null)]
    public void Sanitize_does_not_invent_flags_out_of_prose(string? junk)
    {
        var repair = FlagJsonSanitizer.Sanitize(junk);

        Assert.False(repair.Changed);
        Assert.Empty(FlagsImporter.Parse(repair.Text));
    }

    // ------------------------------------------------------------ importer

    [Fact]
    public void Importer_parses_broken_json_and_reports_the_fixes()
    {
        var report = FlagsImporter.ParseWithReport(
            """{'FFlagFoo': 'true',}""");

        Assert.Single(report.Entries);
        Assert.Equal("FFlagFoo", report.Entries[0].Name);
        Assert.NotEmpty(report.Fixes);
    }

    [Fact]
    public void Importer_reports_no_fixes_for_clean_json()
    {
        var report = FlagsImporter.ParseWithReport("""{"FFlagFoo": "true"}""");

        Assert.Single(report.Entries);
        Assert.Empty(report.Fixes);
    }

    [Fact]
    public void Importer_parse_still_works_after_the_repair_path()
    {
        // the plain Parse() entry point the whole app uses must have kept
        // working — and must now heal what it used to reject
        Assert.Single(FlagsImporter.Parse("FFlagFoo: \"true\""));
    }
}

/// <summary>Dump-stamp parsing: every format a real source has shipped.</summary>
public class StampParsingTests
{
    [Theory]
    [InlineData("20:12 29/09/2026", 2026, 9, 29, 20, 12)]     // imtheo
    [InlineData("29/09/2026 20:12", 2026, 9, 29, 20, 12)]
    [InlineData("2026-09-29 20:12:00", 2026, 9, 29, 20, 12)]
    [InlineData("2026-09-29T20:12:00", 2026, 9, 29, 20, 12)]
    [InlineData("2026-09-29", 2026, 9, 29, 0, 0)]
    public void TryParseStamp_reads_the_formats_sources_use(
        string stamp, int y, int m, int d, int hh, int mm)
    {
        Assert.True(FlagJsonSanitizer.TryParseStamp(stamp, out DateTimeOffset parsed));
        Assert.Equal(new DateTimeOffset(y, m, d, hh, mm, 0, TimeSpan.Zero), parsed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("yesterday")]
    public void TryParseStamp_rejects_garbage(string stamp)
    {
        Assert.False(FlagJsonSanitizer.TryParseStamp(stamp, out _));
    }
}
