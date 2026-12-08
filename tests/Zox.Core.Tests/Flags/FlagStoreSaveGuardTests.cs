using Xunit;
using Zox.Core.Flags;

namespace Zox.Core.Tests;

/// <summary>
/// The save guard. A load failure used to produce an empty in-memory list, and
/// the next Save wrote `[]` over a perfectly good flags.json — the reported
/// "I saved my flags and they are gone".
/// </summary>
public sealed class FlagStoreSaveGuardTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "zox-flags-" + Guid.NewGuid().ToString("N"));

    public FlagStoreSaveGuardTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch { /* best effort */ }
    }

    private string Path_ => Path.Combine(_dir, "flags.json");

    [Fact]
    public void A_file_that_parses_to_nothing_is_not_saved_over()
    {
        // Valid JSON, no flag in it: exactly the shape a foreign/partial write
        // leaves behind.
        const string original = """[{"value":"true"}]""";
        File.WriteAllText(Path_, original);

        var store = new FlagStore(Path_);

        Assert.Empty(store.Flags);
        Assert.True(store.LoadFailed);
        Assert.False(store.Save());
        Assert.Equal(original, File.ReadAllText(Path_));
    }

    [Fact]
    public void A_real_list_still_saves()
    {
        var store = new FlagStore(Path_);
        store.Import([new FlagEntry("FFlagDemo", "true", "bool")]);

        Assert.False(store.LoadFailed);
        Assert.True(store.Save());
        Assert.Equal(1, new FlagStore(Path_).Flags.Count);
    }

    [Fact]
    public void A_first_run_creates_the_file()
    {
        var store = new FlagStore(Path_);

        Assert.Equal("no file", store.LoadError);
        Assert.False(store.LoadFailed);      // nothing to protect
        Assert.True(store.Save());
        Assert.True(File.Exists(Path_));
    }
}
