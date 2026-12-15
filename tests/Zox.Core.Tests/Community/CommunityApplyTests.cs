using Zox.Core.Community;
using Zox.Core.Flags;
using Xunit;

namespace Zox.Core.Tests;

public class CommunityApplyTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "zox-community-apply-" + Guid.NewGuid().ToString("N"));

    public CommunityApplyTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private FlagStore StoreWith(params FlagEntry[] entries)
    {
        var store = new FlagStore(Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json"));
        store.Import(entries);
        return store;
    }

    [Fact]
    public void Replace_makes_the_list_exactly_the_posts_flags()
    {
        var store = StoreWith(new FlagEntry("FFlagOld", "true"));

        var result = CommunityApply.Replace(store,
        [
            new FlagEntry("FFlagA", "true"),
            new FlagEntry("DFIntB", "60"),
        ]);

        Assert.Equal(2, store.Flags.Count);
        Assert.DoesNotContain(store.Flags, f => f.Name == "FFlagOld");
        Assert.Contains(store.Flags, f => f.Name == "DFIntB" && f.Value == "60");
        Assert.Equal(2, result.Total);
        Assert.Equal(2, result.Added);
        Assert.Equal("Replaced list with 2 flag(s).", result.Describe(CommunityApplyMode.Replace));
    }

    [Fact]
    public void Replace_collapses_duplicate_names_case_insensitively_first_wins()
    {
        var store = StoreWith();

        CommunityApply.Replace(store,
        [
            new FlagEntry("FFlagDup", "true"),
            new FlagEntry("fflagdup", "false"),
        ]);

        Assert.Single(store.Flags);
        Assert.Equal("true", store.Flags[0].Value);
    }

    [Fact]
    public void Merge_with_overwrite_adds_new_and_overwrites_conflicts()
    {
        var store = StoreWith(
            new FlagEntry("FFlagA", "false"),
            new FlagEntry("FIntX", "5"));

        var result = CommunityApply.Merge(store,
        [
            new FlagEntry("FFlagA", "true"),   // conflict
            new FlagEntry("FIntX", "5"),       // same value, not a conflict
            new FlagEntry("DFIntNew", "7"),    // new
        ], overwriteExisting: true);

        Assert.Equal(1, result.Added);
        Assert.Equal(1, result.Overwritten);
        Assert.Equal(0, result.Kept);
        Assert.Equal("true", store.Flags.Single(f => f.Name == "FFlagA").Value);
        Assert.Contains(store.Flags, f => f.Name == "DFIntNew" && f.Value == "7");
        Assert.Equal(3, store.Flags.Count);
    }

    [Fact]
    public void Merge_keep_existing_adds_new_but_keeps_the_users_value()
    {
        var store = StoreWith(new FlagEntry("FFlagA", "false"));

        var result = CommunityApply.Merge(store,
        [
            new FlagEntry("FFlagA", "true"),
            new FlagEntry("DFIntNew", "7"),
        ], overwriteExisting: false);

        Assert.Equal(1, result.Added);
        Assert.Equal(0, result.Overwritten);
        Assert.Equal(1, result.Kept);
        Assert.Equal("false", store.Flags.Single(f => f.Name == "FFlagA").Value);
        Assert.Contains(store.Flags, f => f.Name == "DFIntNew");
        Assert.Equal(2, store.Flags.Count);
    }

    [Fact]
    public void Merge_with_nothing_incoming_changes_nothing()
    {
        var store = StoreWith(new FlagEntry("FFlagA", "false"));
        int added = CommunityApply.Merge(store, [], true).Added;
        Assert.Equal(0, added);
        Assert.Single(store.Flags);
        Assert.Equal("false", store.Flags[0].Value);
    }

    [Fact]
    public void Merge_describe_names_every_count()
    {
        var store = StoreWith(new FlagEntry("FFlagA", "false"), new FlagEntry("FFlagKeep", "true"));
        var result = CommunityApply.Merge(store,
        [
            new FlagEntry("FFlagA", "true"),
            new FlagEntry("FFlagKeep", "false"),
            new FlagEntry("FFlagNew", "true"),
        ], overwriteExisting: false);

        Assert.Equal("Merged: added 1, overwritten 0, kept 2.", result.Describe(CommunityApplyMode.Merge));
    }

    [Fact]
    public void Replace_then_save_round_trips_through_the_store()
    {
        string path = Path.Combine(_dir, "flags.json");
        var store = new FlagStore(path);
        CommunityApply.Replace(store,
        [
            new FlagEntry("FFlagA", "true"),
            new FlagEntry("DFIntB", "60"),
        ]);

        Assert.True(store.Save());

        var reloaded = new FlagStore(path);
        Assert.Equal(2, reloaded.Flags.Count);
        Assert.Equal("60", reloaded.Flags.Single(f => f.Name == "DFIntB").Value);
    }
}
