using Zox.Core.Offsets;
using Xunit;

namespace Zox.Core.Tests;

public class OffsetResolverTests
{
    private static OffsetResolver Resolver(params (string Name, ulong Value)[] pairs)
    {
        var r = new OffsetResolver();
        r.Replace(pairs.ToDictionary(p => p.Name, p => p.Value,
                                     StringComparer.Ordinal));
        return r;
    }

    [Fact]
    public void Resolve_finds_exact_name()
    {
        var r = Resolver(("FFlagDebugDisplayFPS", 0x1000));

        Assert.Equal(0x1000ul, r.Resolve("FFlagDebugDisplayFPS"));
    }

    [Fact]
    public void Resolve_finds_prefix_stripped_alias()
    {
        var r = Resolver(("FFlagDebugDisplayFPS", 0x1000), ("DebugDisplayFPS", 0x1000));

        Assert.Equal(0x1000ul, r.Resolve("DebugDisplayFPS"));
    }

    [Fact]
    public void Resolve_returns_null_for_unknown_flag()
    {
        var r = Resolver(("FFlagDebugDisplayFPS", 0x1000));

        Assert.Null(r.Resolve("FFlagNeverHeardOfIt"));
        Assert.Null(r.Resolve(""));
    }

    [Fact]
    public void Zero_offset_is_treated_as_unresolved()
    {
        // 0 is the module base (the PE header), never a flag. v3.1 gets this
        // for free from python's falsy-0; we make it explicit.
        var r = Resolver(("FFlagZero", 0), ("FFlagReal", 0x1000));

        Assert.Null(r.Resolve("FFlagZero"));
        Assert.Null(r.ResolveFuzzy("FFlagZero"));
        Assert.Equal(0x1000ul, r.Resolve("FFlagReal"));
    }

    [Fact]
    public void ResolveFuzzy_step1_prefers_exact_over_anything_else()
    {
        var r = Resolver(("DebugDisplayFPS", 0x1000), ("FFlagDebugDisplayFPS", 0x2000));

        Assert.Equal(0x1000ul, r.ResolveFuzzy("DebugDisplayFPS"));
    }

    [Fact]
    public void ResolveFuzzy_step2_matches_case_insensitively()
    {
        // no alias present, so this can only come from the lowercase index
        var r = Resolver(("FFlagDebugDisplayFPS", 0x1000));

        Assert.Equal(0x1000ul, r.ResolveFuzzy("fflagdebugdisplayfps"));
        Assert.Equal(0x1000ul, r.ResolveFuzzy("FFLAGDEBUGDISPLAYFPS"));
    }

    [Fact]
    public void ResolveFuzzy_step3_retries_with_every_prefix()
    {
        // bare name, table holds only the FFlag-prefixed spelling
        var r = Resolver(("FFlagDebugDisplayFPS", 0x1000));

        Assert.Equal(0x1000ul, r.ResolveFuzzy("DebugDisplayFPS"));
    }

    [Fact]
    public void ResolveFuzzy_step4_rescues_via_unique_substring()
    {
        // the flag was renamed upstream; nothing matches exactly
        var r = Resolver(("FFlagDebugDisplayFPSX", 0x1000), ("DebugDisplayFPSX", 0x1000));

        Assert.Equal(0x1000ul, r.ResolveFuzzy("DebugDisplayFPS"));
    }

    [Fact]
    public void ResolveFuzzy_step4_dedupes_hits_by_value_not_by_key()
    {
        // ported from v3.1's `{val for key, val in ...}`: several spellings
        // sharing one offset are a single hit and still resolve
        var r = Resolver(
            ("FFlagFooBarBaz", 0x1000), ("FooBarBaz", 0x1000),
            ("DFIntFooBarBazQux", 0x1000), ("FooBarBazQux", 0x1000));

        Assert.Equal(0x1000ul, r.ResolveFuzzy("FooBar"));
    }

    [Fact]
    public void ResolveFuzzy_step4_refuses_when_hits_disagree()
    {
        var r = Resolver(
            ("FFlagDebugDisplayFPSX", 0x1000), ("DebugDisplayFPSX", 0x1000),
            ("DFIntDebugDisplayFPSY", 0x2000), ("DebugDisplayFPSY", 0x2000));

        Assert.Null(r.ResolveFuzzy("DebugDisplayFPS"));
    }

    [Fact]
    public void ResolveFuzzy_skips_substring_step_for_short_names()
    {
        // "Some" would match substringly, but short names match too much to be
        // trustworthy, so the substring step is skipped entirely
        var r = Resolver(("FFlagSomethingElse", 0x1000), ("SomethingElse", 0x1000));

        Assert.Null(r.ResolveFuzzy("Some"));
    }

    [Fact]
    public void Replace_swaps_the_table_and_Snapshot_is_a_copy()
    {
        var r = Resolver(("FFlagA", 0x1));

        var copy = r.Snapshot();
        copy["FFlagB"] = 0x2;

        Assert.Null(r.Resolve("FFlagB"));       // mutating the copy changed nothing
        Assert.Equal(1, r.Count);

        r.Replace(new Dictionary<string, ulong> { ["FFlagB"] = 0x2 });
        Assert.Equal(0x2ul, r.Resolve("FFlagB"));
        Assert.Null(r.Resolve("FFlagA"));
        Assert.Equal(1, r.Count);
    }

    [Fact]
    public void Clear_empties_the_table()
    {
        var r = Resolver(("FFlagA", 0x1));

        r.Clear();

        Assert.Equal(0, r.Count);
        Assert.Null(r.ResolveFuzzy("FFlagA"));
    }

    [Fact]
    public void Empty_resolver_resolves_nothing()
    {
        var r = new OffsetResolver();

        Assert.Equal(0, r.Count);
        Assert.Null(r.ResolveFuzzy("FFlagAnything"));
    }
}