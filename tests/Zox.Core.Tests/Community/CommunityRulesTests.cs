using Zox.Core.Community;
using Zox.Core.Flags;
using Xunit;

namespace Zox.Core.Tests;

public class CommunityRulesTests
{
    // ------------------------------------------------------------ usernames

    [Theory]
    [InlineData("milo")]
    [InlineData("Zox_Fan-1")]
    [InlineData("abc")]
    [InlineData("a2345678901234567890")]
    public void UsernameError_accepts_valid_names(string name)
    {
        Assert.Null(CommunityRules.UsernameError(name));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ab")]
    [InlineData("a23456789012345678901")]
    [InlineData("has space")]
    [InlineData("emoji🙂")]
    [InlineData("dot.name")]
    public void UsernameError_rejects_bad_names(string? name)
    {
        Assert.NotNull(CommunityRules.UsernameError(name));
    }

    [Fact]
    public void UsernameKey_trims_and_lowercases()
    {
        Assert.Equal("milo", CommunityRules.UsernameKey("  MiLo "));
    }

    // ------------------------------------------------------------ text limits

    [Fact]
    public void TitleError_checks_length()
    {
        Assert.NotNull(CommunityRules.TitleError(""));
        Assert.NotNull(CommunityRules.TitleError("   "));
        Assert.Null(CommunityRules.TitleError("ok"));
        Assert.Null(CommunityRules.TitleError(new string('a', 48)));
        Assert.NotNull(CommunityRules.TitleError(new string('a', 49)));
    }

    [Fact]
    public void DescriptionError_allows_empty_and_checks_200()
    {
        Assert.Null(CommunityRules.DescriptionError(null));
        Assert.Null(CommunityRules.DescriptionError(""));
        Assert.Null(CommunityRules.DescriptionError(new string('a', 200)));
        Assert.NotNull(CommunityRules.DescriptionError(new string('a', 201)));
    }

    // ------------------------------------------------------------ tags

    [Fact]
    public void TagsError_needs_one_to_four_known_tags()
    {
        Assert.NotNull(CommunityRules.TagsError(null));
        Assert.NotNull(CommunityRules.TagsError([]));
        Assert.NotNull(CommunityRules.TagsError(["fps", "nope"]));
        Assert.Null(CommunityRules.TagsError(["fps"]));
        Assert.Null(CommunityRules.TagsError(["fps", "ping", "random", "funny"]));
        Assert.NotNull(CommunityRules.TagsError(["fps", "ping", "random", "funny", "nice"]));
    }

    [Fact]
    public void TagsError_allows_only_one_risk_tag()
    {
        Assert.Null(CommunityRules.TagsError(["illegal"]));
        Assert.Null(CommunityRules.TagsError(["safe", "fps"]));
        Assert.NotNull(CommunityRules.TagsError(["illegal", "safe"]));
    }

    [Fact]
    public void TagsError_ignores_duplicates()
    {
        Assert.Null(CommunityRules.TagsError(["fps", "fps", "ping"]));
    }

    [Fact]
    public void Tag_catalog_matches_the_server_ids()
    {
        Assert.Equal(
            ["illegal", "safe", "fps", "ping", "random", "funny", "nice"],
            CommunityTags.Ids);
        Assert.Equal(["illegal", "safe"], CommunityTags.RiskIds);
        Assert.Equal("Illegal", CommunityTags.Label("illegal"));
        Assert.True(CommunityTags.IsRisk("safe"));
        Assert.False(CommunityTags.IsRisk("fps"));
    }

    // ------------------------------------------------------------ flags

    [Fact]
    public void FlagsError_accepts_real_roblox_prefixes()
    {
        var flags = new Dictionary<string, string>
        {
            ["FFlagQaSmoke"] = "true",
            ["DFIntQaSmoke"] = "60",
            ["FStringQaSmoke"] = "ok",
            ["SFFloatOther"] = "1.5",
            ["DFLogSomething"] = "false",
        };
        Assert.Null(CommunityRules.FlagsError(flags));
    }

    [Fact]
    public void FlagsError_rejects_empty_bad_name_and_missing_prefix()
    {
        Assert.NotNull(CommunityRules.FlagsError(null));
        Assert.NotNull(CommunityRules.FlagsError(new Dictionary<string, string>()));
        Assert.NotNull(CommunityRules.FlagsError(new Dictionary<string, string> { ["NotAFlag"] = "true" }));
        Assert.NotNull(CommunityRules.FlagsError(new Dictionary<string, string> { ["FFlag"] = "true" }));
        Assert.NotNull(CommunityRules.FlagsError(new Dictionary<string, string> { ["FFlagWith-Dash"] = "true" }));
    }

    [Fact]
    public void FlagsError_rejects_a_value_that_is_too_long()
    {
        var flags = new Dictionary<string, string>
        {
            ["FStringBig"] = new string('x', CommunityRules.MaxValueLength + 1),
        };
        Assert.NotNull(CommunityRules.FlagsError(flags));
    }

    // ------------------------------------------------------------ reports

    [Fact]
    public void ReportError_checks_reason_and_text_length()
    {
        Assert.Null(CommunityRules.ReportError("spam", ""));
        Assert.Null(CommunityRules.ReportError("other", new string('a', 500)));
        Assert.NotNull(CommunityRules.ReportError("nope", ""));
        Assert.NotNull(CommunityRules.ReportError("spam", new string('a', 501)));
    }

    // ------------------------------------------------------------ conversions

    [Fact]
    public void ToWireFlags_keeps_first_spelling_and_skips_blank_names()
    {
        var entries = new List<FlagEntry>
        {
            new("FFlagDup", "true"),
            new("fflagdup", "false"),
            new("  ", "x"),
            new("DFIntX", "60"),
        };

        var map = CommunityFlagLists.ToWireFlags(entries);

        Assert.Equal(2, map.Count);
        Assert.Equal("true", map["FFlagDup"]);
        Assert.Equal("60", map["DFIntX"]);
        Assert.DoesNotContain("fflagdup", map.Keys);
    }

    [Fact]
    public void ToFlagEntries_infers_type_from_the_name()
    {
        var entries = CommunityFlagLists.ToFlagEntries(new Dictionary<string, string>
        {
            ["FFlagA"] = "1",
            ["DFIntB"] = "60",
            ["FStringC"] = "hello",
        });

        Assert.Equal(3, entries.Count);
        Assert.Equal("bool", entries.Single(e => e.Name == "FFlagA").Type);
        Assert.Equal("int", entries.Single(e => e.Name == "DFIntB").Type);
        Assert.Equal("string", entries.Single(e => e.Name == "FStringC").Type);
    }

    [Fact]
    public void PrepareForPosting_adds_missing_prefixes_and_cleans_names()
    {
        var entries = new List<FlagEntry>
        {
            new("RenderTextureTotalBudgetCount", "0", "int"),
            new("SomeToggle", "true"),
            new("SomeFloat", "1.5"),
            new("SomeText", "abc"),
            new("fflaglower", "true"),
            new("FFlagGood", "true"),
            new("With Space", "1"),
        };

        var prepared = CommunityFlagLists.PrepareForPosting(entries);

        Assert.Equal("0", prepared.Flags["FIntRenderTextureTotalBudgetCount"]);
        Assert.Equal("true", prepared.Flags["FFlagSomeToggle"]);
        Assert.Equal("1.5", prepared.Flags["FFloatSomeFloat"]);
        Assert.Equal("abc", prepared.Flags["FStringSomeText"]);
        Assert.Equal("true", prepared.Flags["FFlaglower"]);
        Assert.Equal("true", prepared.Flags["FFlagGood"]);
        Assert.Equal("1", prepared.Flags["FIntWithSpace"]);
        Assert.Null(CommunityRules.FlagsError(prepared.Flags));
        Assert.Contains("added prefix FInt to RenderTextureTotalBudgetCount", prepared.Fixes);
    }

    [Fact]
    public void Lenient_paste_reads_bare_names_and_brace_less_json()
    {
        var lines = FlagsImporter.ParseLenient(
            "RenderTextureTotalBudgetCount=0\nFFlagFoo=true\nSomeFlag\n");
        Assert.Equal(3, lines.Entries.Count);
        Assert.Contains(lines.Entries, e => e.Name == "RenderTextureTotalBudgetCount" && e.Value == "0");
        Assert.Contains(lines.Entries, e => e.Name == "SomeFlag" && e.Value == "true");

        var jsonLines = FlagsImporter.ParseLenient(
            "\"DFIntBar\": \"60\",\n\"Baz\": true,\n\"Old\": \"x\"");
        Assert.Equal(3, jsonLines.Entries.Count);
        Assert.Contains(jsonLines.Entries, e => e.Name == "DFIntBar" && e.Value == "60");
        Assert.Contains(jsonLines.Entries, e => e.Name == "Baz" && e.Value == "true");
    }

    [Fact]
    public void ToFlagEntries_of_null_is_empty()
    {
        Assert.Empty(CommunityFlagLists.ToFlagEntries(null));
    }
}
