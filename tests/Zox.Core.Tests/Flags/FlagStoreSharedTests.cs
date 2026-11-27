using Zox.Core.Flags;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// The flag list's shared-state rules. These lock in fixes for two bugs the
/// owner reported as "the grid won't let me edit / remove flags": the list was
/// not shared between the two flag pages, and saving re-read the file over the
/// top of the in-memory edits.
/// </summary>
public class FlagStoreSharedTests
{
    private static FlagStore Fresh() =>
        new(Path.Combine(Path.GetTempPath(),
            "zox-flagstore-" + Guid.NewGuid().ToString("N") + ".json"));

    // ------------------------------------------------------------ Remove

    [Fact]
    public void Remove_drops_a_flag_and_reports_that_it_did()
    {
        var store = Fresh();
        store.Import(FlagsImporter.Parse("""{"FFlagA": "true", "DFIntB": "60"}"""));

        Assert.True(store.Remove("DFIntB"));
        Assert.Single(store.Flags);
        Assert.Equal("FFlagA", store.Flags[0].Name);
    }

    [Fact]
    public void Remove_is_case_insensitive_and_removes_every_duplicate()
    {
        var store = Fresh();
        store.Import([
            new FlagEntry("FFlagA", "true"),
            new FlagEntry("FFlagA", "false"),     // same name, other case below
        ]);
        store.Import([new FlagEntry("fflaga", "true")]);

        // both spellings of the name go, and the store is left consistent
        store.Remove("FFLAGA");

        Assert.Empty(store.Flags);
    }

    [Fact]
    public void Removing_a_flag_that_is_not_there_is_false_not_an_exception()
    {
        var store = Fresh();
        store.Import([new FlagEntry("FFlagA", "true")]);

        Assert.False(store.Remove("FFlagNope"));
        Assert.Single(store.Flags);
    }

    [Fact]
    public void Remove_then_save_persists_the_shorter_list()
    {
        var store = Fresh();
        store.Import(FlagsImporter.Parse("""{"FFlagA": "true", "FFlagB": "true"}"""));
        store.Save();

        store.Remove("FFlagA");
        Assert.True(store.Save());

        var reloaded = new FlagStore(store.Path);
        Assert.Single(reloaded.Flags);
        Assert.Equal("FFlagB", reloaded.Flags[0].Name);
    }

    // ------------------------------------------------------------ shared

    [Fact]
    public void The_shared_store_is_one_instance_so_the_pages_agree()
    {
        // Two pages each building their own FlagStore is what made a flag added
        // on one page invisible on the other; the singleton is the fix.
        //
        // Deliberately READ-ONLY. FlagStore.Shared is the real user list on this
        // machine — the same object the running app edits — so a test that
        // imports into it rewrites the owner's flags in memory, and any later
        // Save() anywhere in the process would write that to disk. Assert the
        // identity and the path; leave the contents alone.
        Assert.NotNull(FlagStore.Shared);
        Assert.Same(FlagStore.Shared, FlagStore.Shared);
        Assert.Equal(
            Storage.AppPaths.Instance.FlagsFile, FlagStore.Shared.Path);
    }

    // ------------------------------------------------------------ editing

    [Fact]
    public void A_value_edit_reinfers_the_type_and_marks_the_flag_pending()
    {
        // What the Flag Editor's in-place value column does. Before this, a
        // value typed into the grid was never re-typed and never needed
        // re-injecting, so it was silently ignored by the engine.
        var store = Fresh();
        store.Import([new FlagEntry("DFIntTaskSchedulerTargetFps", "30")]);

        var row = store.Flags[0];
        Assert.Equal("int", row.Type);
        Assert.Equal(FlagStatus.Pending, row.Status);

        row.Status = FlagStatus.Ok;                  // pretend it was injected
        row.SetValue("true");

        Assert.Equal("bool", row.Type);              // re-inferred from the value
        Assert.Equal(FlagStatus.Pending, row.Status); // and needs re-injecting
    }

    }