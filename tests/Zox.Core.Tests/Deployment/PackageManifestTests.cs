using Zox.Core.Deployment;
using Xunit;

namespace Zox.Core.Tests;

public class PackageManifestTests
{
    /// <summary>
    /// Captured verbatim from
    /// https://setup.rbxcdn.com/version-02c37bc51a384b8f-rbxPkgManifest.txt
    /// on 2026-10-02 (first 3 records, real CRLF). This is the ground truth
    /// the parser was written against — note signature is the SECOND line.
    /// </summary>
    private const string RealManifest =
        "v0\r\n" +
        "RobloxApp.zip\r\n" +
        "ee01379730057fe6c967687ebef5c0e3\r\n" +
        "135315213\r\n" +
        "172418603\r\n" +
        "content-avatar.zip\r\n" +
        "2e92dd1487819341ac2688e24ec8fa11\r\n" +
        "293631\r\n" +
        "1047884\r\n" +
        "content-configs.zip\r\n" +
        "a63670c685cab41a9385147773566425\r\n" +
        "306510\r\n" +
        "1805511\r\n";

    [Fact]
    public void Parse_reads_the_live_manifest_shape()
    {
        var packages = PackageManifest.Parse(RealManifest);

        Assert.Equal(3, packages.Count);
        Assert.Equal("RobloxApp.zip", packages[0].Name);
        Assert.Equal("ee01379730057fe6c967687ebef5c0e3", packages[0].Signature);
        Assert.Equal(135_315_213, packages[0].PackedSize);
        Assert.Equal(172_418_603, packages[0].Size);
    }

    [Fact]
    public void Parse_accepts_bare_LF_line_endings()
    {
        var packages = PackageManifest.Parse(
            RealManifest.Replace("\r\n", "\n", StringComparison.Ordinal));

        Assert.Equal(3, packages.Count);
    }

    [Fact]
    public void Signature_is_also_the_cache_filename()
    {
        var package = PackageManifest.Parse(RealManifest)[0];

        Assert.Equal(package.Signature, package.CacheFileName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Parse_of_empty_input_is_an_empty_list(string? data)
    {
        Assert.Empty(PackageManifest.Parse(data));
    }

    [Theory]
    [InlineData("v1\nA\nB\n1\n2\n")]
    [InlineData("v2\nA\nB\n1\n2\n")]
    [InlineData("nonsense")]
    public void Parse_rejects_an_unknown_manifest_version(string data)
    {
        var ex = Assert.Throws<NotSupportedException>(() => PackageManifest.Parse(data));
        Assert.Contains("manifest version", ex.Message);
    }

    [Fact]
    public void Parse_stops_at_the_launcher_sentinel()
    {
        const string data =
            "v0\nRobloxApp.zip\naaa\n1\n2\n" +
            "RobloxPlayerLauncher.exe\nbbb\n3\n4\n" +
            "AfterTheSentinel.zip\nccc\n5\n6\n";

        var packages = PackageManifest.Parse(data);

        Assert.Single(packages);
        Assert.Equal("RobloxApp.zip", packages[0].Name);
    }

    [Fact]
    public void Parse_stops_at_a_truncated_record()
    {
        // the final record is missing its size line
        const string data = "v0\nRobloxApp.zip\naaa\n1\n2\ncontent-sky.zip\nbbb\n3\n";

        var packages = PackageManifest.Parse(data);

        Assert.Single(packages);
    }

    [Fact]
    public void Parse_skips_a_record_with_non_numeric_sizes_but_keeps_going()
    {
        const string data =
            "v0\nBroken.zip\naaa\nnot-a-number\n2\nRobloxApp.zip\nbbb\n1\n2\n";

        var packages = PackageManifest.Parse(data);

        Assert.Single(packages);
        Assert.Equal("RobloxApp.zip", packages[0].Name);
    }

    [Fact]
    public void Parse_handles_sizes_beyond_Int32()
    {
        // Bloxstrap uses int.Parse and would throw here; we use long
        const string data = "v0\nHuge.zip\naaa\n3000000000\n4000000000\n";

        var package = PackageManifest.Parse(data)[0];

        Assert.Equal(3_000_000_000, package.PackedSize);
        Assert.Equal(4_000_000_000, package.Size);
    }

    [Fact]
    public void TotalPackedSize_sums_the_records()
    {
        var packages = PackageManifest.Parse(RealManifest);

        Assert.Equal(135_315_213L + 293_631L + 306_510L,
                     PackageManifest.TotalPackedSize(packages));
    }

    [Fact]
    public void Find_locates_a_package_by_name_case_insensitively()
    {
        var packages = PackageManifest.Parse(RealManifest);

        Assert.NotNull(PackageManifest.Find(packages, "robloxapp.zip"));
        Assert.Null(PackageManifest.Find(packages, "nope.zip"));
    }
}

public class PackageMapTests
{
    /// <summary>
    /// Every package that appeared in the live manifest, mapped to where it
    /// actually lands in a real install. Derived 2026-10-02 by opening the
    /// cached zips in %LOCALAPPDATA%\Voidstrap\Downloads and matching entries
    /// against the extracted tree. This test is the regression guard: if
    /// someone "simplifies" the map back to just RobloxApp.zip, it fails.
    /// </summary>
    [Theory]
    [InlineData("RobloxApp.zip", "")]
    [InlineData("WebView2.zip", "")]
    [InlineData("content-avatar.zip", "content/avatar")]
    [InlineData("content-configs.zip", "content/configs")]
    [InlineData("content-fonts.zip", "content/fonts")]
    [InlineData("content-models.zip", "content/models")]
    [InlineData("content-sky.zip", "content/sky")]
    [InlineData("content-sounds.zip", "content/sounds")]
    [InlineData("content-textures2.zip", "content/textures")]
    [InlineData("content-textures3.zip", "content/textures")]
    [InlineData("content-terrain.zip", "PlatformContent/pc/terrain")]
    [InlineData("content-platform-fonts.zip", "PlatformContent/pc/fonts")]
    [InlineData("content-platform-dictionaries.zip",
                "PlatformContent/pc/shared_compression_dictionaries")]
    [InlineData("extracontent-places.zip", "ExtraContent/places")]
    [InlineData("extracontent-luapackages.zip", "ExtraContent/LuaPackages")]
    [InlineData("extracontent-translations.zip", "ExtraContent/translations")]
    [InlineData("extracontent-models.zip", "ExtraContent/models")]
    [InlineData("extracontent-textures.zip", "ExtraContent/textures")]
    [InlineData("shaders.zip", "shaders")]
    [InlineData("ssl.zip", "ssl")]
    public void Every_installed_package_maps_to_its_real_directory(
        string package, string expected)
    {
        Assert.True(PackageMap.ShouldExtract(package));
        Assert.Equal(expected, PackageMap.DirectoryFor(package));
    }

    [Theory]
    [InlineData("RobloxPlayerInstaller.exe")]
    [InlineData("WebView2RuntimeInstaller.zip")]
    public void Installer_and_conditional_packages_are_deliberately_skipped(string name)
    {
        Assert.False(PackageMap.ShouldExtract(name));
        Assert.NotNull(PackageMap.SkipReason(name));
    }

    [Fact]
    public void An_unknown_package_is_skipped_rather_than_lumped_into_root()
    {
        // null means "skip", never "extract to root" — a new package Roblox
        // ships must not silently land in the version directory.
        Assert.Null(PackageMap.DirectoryFor("some-brand-new-package.zip"));
        Assert.Null(PackageMap.SkipReason("some-brand-new-package.zip"));
    }

    [Fact]
    public void Lookup_is_case_insensitive()
    {
        Assert.True(PackageMap.ShouldExtract("robloxapp.zip"));
        Assert.Equal("content/avatar", PackageMap.DirectoryFor("CONTENT-AVATAR.ZIP"));
    }

    [Fact]
    public void Both_texture_packages_share_one_directory()
    {
        Assert.Equal(PackageMap.DirectoryFor("content-textures2.zip"),
                     PackageMap.DirectoryFor("content-textures3.zip"));
    }
}