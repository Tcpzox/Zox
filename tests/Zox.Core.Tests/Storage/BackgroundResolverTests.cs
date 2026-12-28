using Zox.Core.Storage;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// The skin rules. The important property across all of these is that a bad
/// background choice degrades to the packaged artwork instead of throwing or
/// leaving a window blank.
/// </summary>
public class BackgroundResolverTests : IDisposable
{
    private readonly string _scratch =
        Path.Combine(Path.GetTempPath(), "zox-skin-" + Guid.NewGuid().ToString("N"));

    public BackgroundResolverTests() => Directory.CreateDirectory(_scratch);

    public void Dispose()
    {
        try { Directory.Delete(_scratch, recursive: true); } catch { }
    }

    [Fact]
    public void Nothing_chosen_falls_back_to_the_packaged_artwork()
    {
        var (uri, _) = BackgroundResolver.Resolve(new ZoxSettings());

        Assert.Equal(BackgroundResolver.DefaultPackUri, uri);
        Assert.StartsWith("pack://", uri);
    }

    [Fact]
    public void Whitespace_counts_as_nothing_chosen()
    {
        var settings = new ZoxSettings { BackgroundImagePath = "   " };

        Assert.Null(BackgroundResolver.ResolveUserImage(settings));
    }

    [Fact]
    public void Chosen_file_on_disk_is_used()
    {
        string file = Path.Combine(_scratch, "mine.png");
        File.WriteAllBytes(file, new byte[] { 1, 2, 3 });

        var settings = new ZoxSettings { BackgroundImagePath = file };
        var (uri, _) = BackgroundResolver.Resolve(settings);

        Assert.Equal(new Uri(file).AbsoluteUri, uri);
    }

    [Fact]
    public void Chosen_file_that_vanished_falls_back_instead_of_failing()
    {
        // The user picked an image and then deleted or moved it. The window must
        // still come up, showing the shipped background.
        var settings = new ZoxSettings
        {
            BackgroundImagePath = Path.Combine(_scratch, "gone.png"),
        };

        Assert.Null(BackgroundResolver.ResolveUserImage(settings));
        Assert.Equal(BackgroundResolver.DefaultPackUri,
                     BackgroundResolver.Resolve(settings).SourceUri);
    }

    [Fact]
    public void Relative_path_is_anchored_to_the_data_folder_not_the_cwd()
    {
        Directory.CreateDirectory(Path.Combine(_scratch, "skins"));
        File.WriteAllBytes(Path.Combine(_scratch, "skins", "a.png"), new byte[] { 9 });

        var settings = new ZoxSettings { BackgroundImagePath = Path.Combine("skins", "a.png") };
        string? resolved = BackgroundResolver.ResolveUserImage(settings, root: _scratch);

        Assert.NotNull(resolved);
        // rooted where the data folder is, NOT where the process happens to be
        Assert.Equal(Path.GetFullPath(Path.Combine(_scratch, "skins", "a.png")), resolved);
    }

    [Fact]
    public void Relative_path_uses_the_singleton_root_by_default()
    {
        // No explicit root: this is the path the running app takes. It must not
        // throw and must not invent a file that does not exist.
        var settings = new ZoxSettings { BackgroundImagePath = "skins/definitely-absent.png" };

        Assert.Null(BackgroundResolver.ResolveUserImage(settings));
    }

    [Fact]
    public void Opacity_defaults_to_something_muted()
    {
        // The shipped artwork is bright; full strength would fight the text.
        Assert.InRange(new ZoxSettings().BackgroundOpacity, 0.0, 0.5);
    }

    [Theory]
    [InlineData(-5.0, 0.0)]
    [InlineData(0.0, 0.0)]
    [InlineData(0.42, 0.42)]
    [InlineData(1.0, 1.0)]
    [InlineData(7.0, 1.0)]
    public void Opacity_is_clamped_to_zero_one(double input, double expected)
    {
        var settings = new ZoxSettings { BackgroundOpacity = input };

        Assert.Equal(expected, BackgroundResolver.ResolveOpacity(settings), 5);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Non_finite_opacity_falls_back_instead_of_reaching_the_ui(double input)
    {
        // UIElement.Opacity throws on NaN and infinity, and Math.Clamp passes
        // both straight through, so this guard is load-bearing.
        var settings = new ZoxSettings { BackgroundOpacity = input };

        Assert.Equal(BackgroundResolver.FallbackOpacity,
                     BackgroundResolver.ResolveOpacity(settings));
    }

    [Theory]
    [InlineData(null, "pure")]
    [InlineData("", "pure")]
    [InlineData("IMAGE", "pure")]
    [InlineData("pure", "pure")]
    [InlineData("image", "image")]
    public void Mode_is_closed_vocabulary_and_unknown_values_mean_pure(
        string? stored, string expected)
    {
        var settings = new ZoxSettings { AppearanceMode = stored! };

        Assert.Equal(expected, BackgroundResolver.ResolveMode(settings));
    }

    [Fact]
    public void Normalize_forces_an_unknown_mode_back_to_pure()
    {
        var settings = new ZoxSettings { AppearanceMode = "transparent" };

        settings.Normalize();

        Assert.Equal(ZoxSettings.AppearanceModes.Pure, settings.AppearanceMode);
    }

    [Theory]
    [InlineData(-8.0, 0.0)]
    [InlineData(0.0, 0.0)]
    [InlineData(20.0, 20.0)]
    [InlineData(40.0, 40.0)]
    [InlineData(120.0, 40.0)]
    public void Blur_is_clamped_to_the_supported_range(double input, double expected)
    {
        var settings = new ZoxSettings { BackgroundBlur = input };

        Assert.Equal(expected, BackgroundResolver.ResolveBlur(settings), 5);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Non_finite_blur_falls_back_instead_of_reaching_an_effect(double input)
    {
        var settings = new ZoxSettings { BackgroundBlur = input };

        Assert.Equal(BackgroundResolver.FallbackBlur,
                     BackgroundResolver.ResolveBlur(settings));
    }

    [Fact]
    public void Appearance_defaults_to_pure_black_with_blur()
    {
        var settings = new ZoxSettings();

        Assert.Equal(ZoxSettings.AppearanceModes.Pure, settings.AppearanceMode);
        Assert.Equal(8.0, settings.BackgroundBlur);
    }

    [Fact]
    public void Normalize_repairs_a_nan_opacity_and_a_null_path()
    {
        var settings = new ZoxSettings
        {
            BackgroundOpacity = double.NaN,
            BackgroundImagePath = null!,
        };

        settings.Normalize();

        Assert.False(double.IsNaN(settings.BackgroundOpacity));
        Assert.Equal(BackgroundResolver.FallbackOpacity, settings.BackgroundOpacity);
        Assert.Equal("", settings.BackgroundImagePath);
    }

    [Fact]
    public void Skin_settings_survive_a_save_and_load_round_trip()
    {
        string file = Path.Combine(_scratch, "settings.json");
        string skin = Path.Combine(_scratch, "custom.png");
        File.WriteAllBytes(skin, new byte[] { 4, 5 });

        var store = new SettingsStore(file);
        Assert.True(store.Save(new ZoxSettings
        {
            AppearanceMode = ZoxSettings.AppearanceModes.Image,
            BackgroundImagePath = skin,
            BackgroundOpacity = 0.18,
            BackgroundBlur = 12,
        }));

        var loaded = new SettingsStore(file).Load();

        Assert.Equal(ZoxSettings.AppearanceModes.Image, loaded.AppearanceMode);
        Assert.Equal(skin, loaded.BackgroundImagePath);
        Assert.Equal(0.18, loaded.BackgroundOpacity, 5);
        Assert.Equal(12.0, loaded.BackgroundBlur, 5);
    }

    [Fact]
    public void Null_settings_are_rejected_rather_than_swallowed()
    {
        Assert.Throws<ArgumentNullException>(() => BackgroundResolver.Resolve(null!));
        Assert.Throws<ArgumentNullException>(() => BackgroundResolver.ResolveUserImage(null!));
        Assert.Throws<ArgumentNullException>(() => BackgroundResolver.ResolveOpacity(null!));
        Assert.Throws<ArgumentNullException>(() => BackgroundResolver.ResolveMode(null!));
        Assert.Throws<ArgumentNullException>(() => BackgroundResolver.ResolveBlur(null!));
        Assert.Throws<ArgumentNullException>(() => BackgroundResolver.ResolveTint(null!));
        Assert.Throws<ArgumentNullException>(() => BackgroundResolver.ResolveTintOpacity(null!));
    }

    [Theory]
    [InlineData("#0b0b0d", "#0B0B0D")]
    [InlineData("0B0B0D", "#0B0B0D")]
    [InlineData("  #abc  ", "#AABBCC")]
    [InlineData("#12345", null)]
    [InlineData("#GGGGGG", null)]
    [InlineData("##abc", null)]
    [InlineData("##123456", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Tint_hex_accepts_only_real_colours(string? input, string? expected)
    {
        Assert.Equal(expected, BackgroundResolver.NormalizeTint(input));
    }

    [Theory]
    [InlineData("#abc", null)]
    [InlineData("##abcdef", null)]
    [InlineData("# abc ", null)]
    [InlineData(" abcdef ", "#ABCDEF")]
    [InlineData("#abcdef", "#ABCDEF")]
    public void Tint_preview_requires_six_digits(string input, string? expected)
    {
        Assert.Equal(expected, BackgroundResolver.NormalizeTint(input, allowShorthand: false));
    }

    [Fact]
    public void Tint_resolves_to_a_default_and_clamps_its_strength()
    {
        var bad = new ZoxSettings { BackgroundTint = "nope", BackgroundTintOpacity = 4.0 };
        Assert.Equal(BackgroundResolver.DefaultTint, BackgroundResolver.ResolveTint(bad));
        Assert.Equal(1.0, BackgroundResolver.ResolveTintOpacity(bad));

        var nan = new ZoxSettings { BackgroundTintOpacity = double.NaN };
        Assert.Equal(BackgroundResolver.FallbackTintOpacity,
            BackgroundResolver.ResolveTintOpacity(nan));

        nan.BackgroundTint = "#112233";
        nan.Normalize();
        Assert.Equal("#112233", nan.BackgroundTint);
        Assert.Equal(BackgroundResolver.FallbackTintOpacity, nan.BackgroundTintOpacity);
    }
}
