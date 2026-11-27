using Zox.Core.Flags;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// <see cref="BlacklistStore"/> — the skip list behind the Blacklist tab.
///
/// The important rules are the ones a user can trip over by hand: a name typed
/// with different casing must still match, a stray whitespace must not create a
/// second entry, and a corrupt file must read as "nothing blacklisted" rather
/// than stop the app.
/// </summary>
public sealed class BlacklistStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(),
        "zox-blacklist-" + Guid.NewGuid());
    private readonly string _path;

    public BlacklistStoreTests() => _path = Path.Combine(_dir, "blacklist.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void Missing_file_loads_empty()
    {
        var store = new BlacklistStore(_path);

        Assert.Equal(0, store.Count);
        Assert.Empty(store.Names);
        Assert.False(store.Contains("FFlagA"));
    }

    [Fact]
    public void Add_then_contains_is_case_insensitive()
    {
        var store = new BlacklistStore(_path);

        Assert.True(store.Add("FFlagA"));
        Assert.True(store.Contains("fflaga"));
        Assert.True(store.Contains("FFLAGA"));
    }

    [Fact]
    public void Add_trims_whitespace_and_rejects_blanks_and_duplicates()
    {
        var store = new BlacklistStore(_path);

        Assert.True(store.Add("  FFlagA  "));
        Assert.False(store.Add("fflaga"));      // already listed, any casing
        Assert.False(store.Add("   "));
        Assert.False(store.Add(null));

        Assert.Equal(["FFlagA"], store.Names);  // first spelling is kept
    }

    [Fact]
    public void Remove_is_case_insensitive_and_reports_whether_it_did_anything()
    {
        var store = new BlacklistStore(_path);
        store.Add("FFlagA");

        Assert.True(store.Remove("fflaga"));
        Assert.False(store.Remove("fflaga"));
        Assert.Empty(store.Names);
        Assert.False(store.Contains("FFlagA"));
    }

    [Fact]
    public void Save_then_load_round_trips_in_listed_order()
    {
        var store = new BlacklistStore(_path);
        store.Add("FFlagB");
        store.Add("DFIntA");
        store.Add("FFlagB");                    // duplicate ignored

        Assert.True(store.Save());
        var reloaded = new BlacklistStore(_path);

        Assert.Equal(["FFlagB", "DFIntA"], reloaded.Names);
        Assert.True(reloaded.Contains("dfinta"));
    }

    [Fact]
    public void A_corrupt_file_loads_empty_rather_than_throwing()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_path, "{ not a list");

        var store = new BlacklistStore(_path);

        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void Load_deduplicates_and_skips_blank_entries_from_a_hand_edited_file()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_path, """["FFlagA", "  ", "fflaga", "DFIntB"]""");

        var store = new BlacklistStore(_path);

        Assert.Equal(["FFlagA", "DFIntB"], store.Names);
    }

    [Fact]
    public void Clear_empties_the_list()
    {
        var store = new BlacklistStore(_path);
        store.Add("FFlagA");

        store.Clear();

        Assert.Equal(0, store.Count);
        Assert.False(store.Contains("FFlagA"));
    }
}
