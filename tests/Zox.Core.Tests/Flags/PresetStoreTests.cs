using Zox.Core.Flags;
using Xunit;

namespace Zox.Core.Tests;

public class PresetStoreTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "zox-presets-" + Guid.NewGuid().ToString("N"));

    public PresetStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static List<FlagEntry> Sample() =>
    [
        new FlagEntry("DFIntCodecMaxIncomingPackets", "1000"),
        new FlagEntry("FFlagDebugEnabled", "false"),
    ];

    [Fact]
    public void Save_then_load_round_trips_every_flag()
    {
        var store = new PresetStore(_dir);

        Assert.True(store.Save("mini", Sample()));

        var loaded = store.Load("mini");
        Assert.Equal(2, loaded.Count);
        Assert.Equal("1000", loaded.Single(f => f.Name == "DFIntCodecMaxIncomingPackets").Value);
        Assert.Equal("false", loaded.Single(f => f.Name == "FFlagDebugEnabled").Value);
    }

    [Fact]
    public void Saved_preset_uses_the_plain_object_shape_vanta_reads()
    {
        // Interop is the whole point: the Python injector must be able to read
        // a preset written here, so the file must be {"name": "value"} and not
        // our internal [{"name":…,"value":…}] array.
        var store = new PresetStore(_dir);
        store.Save("mini", Sample());

        string json = File.ReadAllText(store.PathFor("mini"));

        Assert.StartsWith("{", json.TrimStart());
        Assert.Contains("\"DFIntCodecMaxIncomingPackets\": \"1000\"", json);
        Assert.DoesNotContain("\"type\"", json);
    }

    [Fact]
    public void List_returns_names_alphabetically_and_ignores_other_files()
    {
        var store = new PresetStore(_dir);
        store.Save("zulu", Sample());
        store.Save("alpha", Sample());
        File.WriteAllText(Path.Combine(_dir, "notes.txt"), "ignore me");

        Assert.Equal(new[] { "alpha", "zulu" }, store.List());
    }

    [Fact]
    public void Delete_removes_the_preset_and_is_false_the_second_time()
    {
        var store = new PresetStore(_dir);
        store.Save("mini", Sample());

        Assert.True(store.Delete("mini"));
        Assert.False(store.Exists("mini"));
        Assert.False(store.Delete("mini"));
    }

    [Fact]
    public void Saving_the_same_name_twice_replaces_rather_than_appends()
    {
        var store = new PresetStore(_dir);
        store.Save("mini", Sample());
        store.Save("mini", [new FlagEntry("FIntOnly", "7")]);

        var loaded = store.Load("mini");
        Assert.Single(loaded);
        Assert.Equal("FIntOnly", loaded[0].Name);
    }

    [Fact]
    public void Duplicate_flag_names_are_collapsed_on_save()
    {
        var store = new PresetStore(_dir);

        store.Save("dupes",
        [
            new FlagEntry("FFlagSame", "1"),
            new FlagEntry("FFlagSame", "2"),
        ]);

        var loaded = store.Load("dupes");
        Assert.Single(loaded);
        Assert.Equal("1", loaded[0].Value);   // first wins
    }

    [Fact]
    public void Empty_and_whitespace_flag_names_are_dropped()
    {
        var store = new PresetStore(_dir);

        store.Save("mixed",
        [
            new FlagEntry("FIntGood", "1"),
            new FlagEntry("   ", "2"),
            new FlagEntry("", "3"),
        ]);

        Assert.Single(store.Load("mixed"));
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("../escape")]
    [InlineData("sub/dir")]
    [InlineData(@"C:\windows\evil")]
    [InlineData("bad*name")]
    [InlineData("")]
    [InlineData("   ")]
    public void Names_that_could_escape_the_presets_folder_are_refused(string name)
    {
        Assert.False(PresetStore.IsValidName(name));

        var store = new PresetStore(_dir);
        Assert.False(store.Save(name, Sample()));
        Assert.Empty(store.Load(name));
        Assert.False(store.Delete(name));
    }

    [Fact]
    public void Traversal_attempt_writes_nothing_anywhere()
    {
        var store = new PresetStore(_dir);

        store.Save("../escaped", Sample());

        // nothing above the presets folder, and nothing inside either
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(_dir)!, "escaped.json")));
        Assert.Empty(store.List());
    }

    [Theory]
    [InlineData("mini")]
    [InlineData("My Preset")]
    [InlineData("my-preset_2")]
    [InlineData("patch (all)")]
    [InlineData("v1.2")]
    public void Ordinary_names_are_accepted(string name)
    {
        Assert.True(PresetStore.IsValidName(name));
    }

    [Fact]
    public void Overlong_names_are_refused()
    {
        Assert.False(PresetStore.IsValidName(new string('a', 65)));
        Assert.True(PresetStore.IsValidName(new string('a', 64)));
    }

    [Fact]
    public void Corrupt_preset_file_loads_as_empty_rather_than_throwing()
    {
        var store = new PresetStore(_dir);
        File.WriteAllText(store.PathFor("broken"), "{ not json !!!");

        Assert.Empty(store.Load("broken"));
        // and it must not break the list of healthy presets
        store.Save("healthy", Sample());
        Assert.Equal(new[] { "broken", "healthy" }, store.List());
    }

    [Fact]
    public void Missing_presets_directory_is_created_on_demand()
    {
        string nested = Path.Combine(_dir, "does", "not", "exist");
        var store = new PresetStore(nested);

        Assert.True(store.Save("mini", Sample()));
        Assert.Equal(new[] { "mini" }, store.List());
    }

    [Fact]
    public void Save_leaves_no_temp_file_behind()
    {
        var store = new PresetStore(_dir);
        store.Save("mini", Sample());

        Assert.False(File.Exists(store.PathFor("mini") + ".tmp"));
    }
}