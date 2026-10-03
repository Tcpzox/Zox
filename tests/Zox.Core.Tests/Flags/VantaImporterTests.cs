using Zox.Core.Flags;
using Zox.Core.Storage;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// The Vanta folder shapes used here were read off a real install on this
/// machine, not guessed — see CODEBASE.md. Every fixture mirrors them.
/// </summary>
public class VantaImporterTests : IDisposable
{
    private readonly string _vanta =
        Path.Combine(Path.GetTempPath(), "zox-vanta-" + Guid.NewGuid().ToString("N"));

    private readonly string _target =
        Path.Combine(Path.GetTempPath(), "zox-target-" + Guid.NewGuid().ToString("N"));

    public VantaImporterTests()
    {
        Directory.CreateDirectory(_vanta);
        Directory.CreateDirectory(Path.Combine(_vanta, "presets"));
        Directory.CreateDirectory(_target);
    }

    public void Dispose()
    {
        try { Directory.Delete(_vanta, recursive: true); } catch { }
        try { Directory.Delete(_target, recursive: true); } catch { }
    }

    private void WriteVantaFile(string name, string content) =>
        File.WriteAllText(Path.Combine(_vanta, name), content);

    /// <summary>The exact shape of a real flags.json / preset: a name→value map.</summary>
    private const string RealFlagsJson = """
        {
          "DFIntCodecMaxIncomingPackets": "1000",
          "DFIntCodecMaxOutgoingFrames": "10000",
          "FFlagDebugEnabled": "false"
        }
        """;

    private ImportReport Run(FlagStore flags, PresetStore presets, ZoxSettings settings) =>
        new VantaImporter(_vanta).ImportAll(flags, presets, settings,
            offsetCacheDestination: Path.Combine(_target, "offset_cache.json"),
            officialFlagsDestination: Path.Combine(_target, "official_flags.json"));

    // ------------------------------------------------------------ happy path

    [Fact]
    public void Imports_flags_presets_offsets_settings_and_official_cache()
    {
        WriteVantaFile("flags.json", RealFlagsJson);
        WriteVantaFile("settings.json", """
            {
              "bool_size": 4,
              "verify": true,
              "vpex": false,
              "auto_inject": true,
              "reassert": true,
              "write_delay": 35,
              "batch_size": 25,
              "proxy_delay": 2,
              "fuzzy": true,
              "reassert_forever": true,
              "reassert_interval": 900
            }
            """);
        WriteVantaFile("offset_cache.json", """{"metadata":{},"offsets":{"DFIntA":16}}""");
        WriteVantaFile("official_flags.json", """{"ts":1790785114,"flags":{"FFlagA":true}}""");
        File.WriteAllText(Path.Combine(_vanta, "presets", "mini.json"), RealFlagsJson);
        File.WriteAllText(Path.Combine(_vanta, "presets", "quality.json"), RealFlagsJson);

        var flags = new FlagStore(Path.Combine(_target, "flags.json"));
        var presets = new PresetStore(Path.Combine(_target, "presets"));
        var settings = new ZoxSettings();

        var report = Run(flags, presets, settings);

        Assert.True(report.AllOk, report.Summary);
        Assert.Equal(3, report.FlagCount);
        Assert.Equal(2, report.PresetCount);

        Assert.Equal(3, flags.Flags.Count);
        Assert.Equal("1000",
            flags.Flags.Single(f => f.Name == "DFIntCodecMaxIncomingPackets").Value);

        Assert.Equal(new[] { "mini", "quality" }, presets.List());
        Assert.Equal(3, presets.Load("mini").Count);

        Assert.Equal(4, settings.BoolSize);
        Assert.True(settings.VerifyWrites);
        Assert.False(settings.VpexBypass);
        Assert.Equal(35, settings.WriteDelayMs);
        Assert.Equal(25, settings.BatchSize);
        Assert.Equal(2, settings.ProxyDelayMs);
        Assert.Equal(900, settings.ReassertIntervalMs);
        Assert.True(settings.ReassertForever);

        Assert.True(File.Exists(Path.Combine(_target, "offset_cache.json")));
        Assert.Contains("DFIntA", File.ReadAllText(Path.Combine(_target, "offset_cache.json")));
    }

    [Fact]
    public void Merge_mode_keeps_existing_flags_and_adds_the_new_ones()
    {
        WriteVantaFile("flags.json", RealFlagsJson);

        var flags = new FlagStore(Path.Combine(_target, "flags.json"));
        flags.Import([new FlagEntry("FIntMine", "99")]);

        var report = new VantaImporter(_vanta).ImportAll(
            flags,
            new PresetStore(Path.Combine(_target, "presets")),
            new ZoxSettings(),
            replaceFlags: false);

        Assert.Equal(3, report.FlagCount);
        Assert.Contains(flags.Flags, f => f.Name == "FIntMine");
        Assert.Contains(flags.Flags, f => f.Name == "DFIntCodecMaxIncomingPackets");
    }

    // ------------------------------------------------------------ partial installs

    [Fact]
    public void A_folder_with_only_flags_still_imports_those_and_says_what_it_skipped()
    {
        WriteVantaFile("flags.json", RealFlagsJson);

        var flags = new FlagStore(Path.Combine(_target, "flags.json"));
        var presets = new PresetStore(Path.Combine(_target, "presets"));

        var report = Run(flags, presets, new ZoxSettings());

        Assert.Equal(3, report.FlagCount);
        Assert.True(report.AnythingImported);
        Assert.False(report.AllOk);

        var skipped = report.Steps.Where(s => !s.Ok).Select(s => s.Label).ToList();
        Assert.Contains("Settings", skipped);
        Assert.Contains("Offset cache", skipped);
    }

    [Fact]
    public void A_missing_source_folder_is_reported_not_thrown()
    {
        string absent = Path.Combine(_vanta, "not-here");

        var report = new VantaImporter(absent).ImportAll(
            new FlagStore(Path.Combine(_target, "flags.json")),
            new PresetStore(Path.Combine(_target, "presets")),
            new ZoxSettings());

        Assert.False(report.AnythingImported);
        Assert.False(report.AllOk);
        Assert.Contains("No Vanta data folder", report.Summary);
    }

    // ------------------------------------------------------------ damage

    [Fact]
    public void Corrupt_flags_file_is_reported_and_imports_nothing_for_that_step()
    {
        WriteVantaFile("flags.json", "{ not json at all");

        var flags = new FlagStore(Path.Combine(_target, "flags.json"));

        var report = Run(flags, new PresetStore(Path.Combine(_target, "presets")),
                         new ZoxSettings());

        Assert.Equal(0, report.FlagCount);
        Assert.Contains(report.Steps, s => s.Label == "Flags" && !s.Ok);
    }

    [Fact]
    public void A_corrupt_offset_cache_never_overwrites_a_good_one()
    {
        string destination = Path.Combine(_target, "offset_cache.json");
        File.WriteAllText(destination, """{"metadata":{},"offsets":{"GOOD":16}}""");

        WriteVantaFile("offset_cache.json", "{ truncated garbage");

        Run(new FlagStore(Path.Combine(_target, "flags.json")),
            new PresetStore(Path.Combine(_target, "presets")),
            new ZoxSettings());

        Assert.Contains("GOOD", File.ReadAllText(destination));
    }

    [Fact]
    public void A_preset_with_an_unusable_name_is_skipped_not_written()
    {
        // a file that tries to escape the presets folder
        File.WriteAllText(Path.Combine(_vanta, "presets", "..evil.json"), RealFlagsJson);
        File.WriteAllText(Path.Combine(_vanta, "presets", "good.json"), RealFlagsJson);

        var presets = new PresetStore(Path.Combine(_target, "presets"));

        var report = Run(new FlagStore(Path.Combine(_target, "flags.json")),
                         presets, new ZoxSettings());

        Assert.Equal(1, report.PresetCount);
        Assert.Equal(new[] { "good" }, presets.List());
        Assert.False(File.Exists(Path.Combine(_target, "escaped.json")));
    }

    [Fact]
    public void Settings_with_unknown_and_missing_keys_are_tolerated()
    {
        WriteVantaFile("settings.json", """
            { "bool_size": 4, "something_new": 99, "verify": true }
            """);

        var settings = new ZoxSettings { WriteDelayMs = 77 };

        Run(new FlagStore(Path.Combine(_target, "flags.json")),
            new PresetStore(Path.Combine(_target, "presets")), settings);

        Assert.Equal(4, settings.BoolSize);
        Assert.True(settings.VerifyWrites);
        Assert.Equal(77, settings.WriteDelayMs);   // untouched, not reset
    }

    [Fact]
    public void Settings_are_normalized_after_import()
    {
        WriteVantaFile("settings.json", """{"proxy_delay": -50, "reassert_interval": 1}""");

        var settings = new ZoxSettings();
        Run(new FlagStore(Path.Combine(_target, "flags.json")),
            new PresetStore(Path.Combine(_target, "presets")), settings);

        Assert.Equal(0, settings.ProxyDelayMs);
        Assert.Equal(200, settings.ReassertIntervalMs);
    }

    [Fact]
    public void Python_style_numeric_booleans_are_understood()
    {
        WriteVantaFile("settings.json", """{"verify": 1, "vpex": 0}""");

        var settings = new ZoxSettings();
        Run(new FlagStore(Path.Combine(_target, "flags.json")),
            new PresetStore(Path.Combine(_target, "presets")), settings);

        Assert.True(settings.VerifyWrites);
        Assert.False(settings.VpexBypass);
    }

    [Fact]
    public void Source_root_is_reported_for_display()
    {
        Assert.Equal(_vanta, new VantaImporter(_vanta).SourceRoot);
        Assert.True(new VantaImporter(_vanta).SourceExists);
    }

    [Fact]
    public void An_import_never_touches_the_real_data_folder()
    {
        // Regression guard, and the reason it exists: ImportOfficialFlags used
        // to hard-code AppPaths.Instance.OfficialFlagsFile while the offset
        // cache took an injected destination. A unit test therefore wrote a
        // FAKE one-flag cache into the developer's real %LOCALAPPDATA%\Zox, and
        // the app dutifully displayed "1 flags" in the Flag Editor. Every
        // destination must be injectable, or a test will write to real user
        // data the moment someone runs the suite.
        string realCache = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Zox", "cache", "official_flags.json");
        bool existedBefore = File.Exists(realCache);
        DateTime before = existedBefore ? File.GetLastWriteTimeUtc(realCache) : DateTime.MinValue;

        WriteVantaFile("official_flags.json", """{"ts":1,"flags":{"FIntSentinel":1}}""");
        WriteVantaFile("flags.json", RealFlagsJson);

        Run(new FlagStore(Path.Combine(_target, "flags.json")),
            new PresetStore(Path.Combine(_target, "presets")),
            new ZoxSettings());

        // the import landed in the scratch folder...
        Assert.True(File.Exists(Path.Combine(_target, "official_flags.json")));
        // ...and the real one is exactly as it was
        Assert.Equal(existedBefore, File.Exists(realCache));
        if (existedBefore)
            Assert.Equal(before, File.GetLastWriteTimeUtc(realCache));
    }
}