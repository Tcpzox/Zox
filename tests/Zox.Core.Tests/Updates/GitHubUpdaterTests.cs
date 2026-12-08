using System.Net;
using System.Net.Http;
using Xunit;
using Zox.Core.Updates;

namespace Zox.Core.Tests;

public class GitHubUpdaterTests
{
    private const string SampleRelease = """
    {
      "tag_name": "v0.2.0",
      "name": "Zox 0.2.0",
      "body": "Fixes and things.",
      "html_url": "https://github.com/Tcpzox/Zox/releases/tag/v0.2.0",
      "assets": [
        { "name": "Zox-Setup.exe", "browser_download_url": "https://example.test/setup", "size": 100 },
        { "name": "Zox.exe", "browser_download_url": "https://example.test/zox", "size": 200 }
      ]
    }
    """;

    [Fact]
    public void ParseRelease_reads_the_tag_and_every_asset()
    {
        var release = GitHubUpdater.ParseRelease(SampleRelease);

        Assert.NotNull(release);
        Assert.Equal("v0.2.0", release!.Tag);
        Assert.Equal("Zox 0.2.0", release.Name);
        Assert.Equal(2, release.Assets.Count);
        Assert.Equal(200, release.Assets[1].Size);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("not json")]
    public void ParseRelease_refuses_anything_that_is_not_a_release(string json)
    {
        Assert.Null(GitHubUpdater.ParseRelease(json));
    }

    [Theory]
    [InlineData("v0.2.0", "0.2.0")]
    [InlineData("0.2", "0.2.0")]
    [InlineData("Zox 1.10.3", "1.10.3")]
    [InlineData("V2.0.0", "2.0.0")]
    public void ParseVersion_accepts_the_tag_shapes_a_release_can_have(string tag, string expected)
    {
        Assert.Equal(expected, GitHubUpdater.ParseVersion(tag)?.ToString(3));
    }

    [Theory]
    [InlineData("nightly")]
    [InlineData("")]
    [InlineData("v")]
    public void ParseVersion_refuses_a_tag_with_no_version(string tag)
    {
        Assert.Null(GitHubUpdater.ParseVersion(tag));
    }

    [Theory]
    [InlineData("0.1.0", "v0.2.0", "0.2.0")]
    [InlineData("0.1.0", "v0.1.1", "0.1.1")]
    [InlineData("0.1.0", "v0.1.0", null)]
    [InlineData("0.2.0", "v0.1.9", null)]
    [InlineData("0.1.0", "nightly", null)]
    public void NewerVersion_only_reports_a_real_upgrade(string current, string tag, string? expected)
    {
        var release = new ReleaseInfo(tag, "", "", "", []);

        Assert.Equal(expected, GitHubUpdater.NewerVersion(current, release));
    }

    [Fact]
    public void NewerVersion_ignores_the_assembly_version_fourth_part()
    {
        // The shipped assembly version is 0.1.0.0; a v0.1.0 tag must not look
        // newer just because it has three parts.
        var release = new ReleaseInfo("v0.1.0", "", "", "", []);

        Assert.Null(GitHubUpdater.NewerVersion("0.1.0.0", release));
    }

    [Fact]
    public void PickAsset_prefers_the_bare_executable()
    {
        var release = GitHubUpdater.ParseRelease(SampleRelease)!;

        Assert.Equal("Zox.exe", GitHubUpdater.PickAsset(release)?.Name);
    }

    [Fact]
    public void PickAsset_never_chooses_the_setup_or_a_standalone()
    {
        var release = new ReleaseInfo("v1.0.0", "", "", "",
        [
            new UpdateAsset("Zox-Setup.exe", "https://example.test/s", 1),
            new UpdateAsset("Zox-standalone.exe", "https://example.test/a", 1),
            new UpdateAsset("notes.txt", "https://example.test/n", 1),
        ]);

        Assert.Null(GitHubUpdater.PickAsset(release));
    }

    [Fact]
    public async Task Download_writes_the_file_and_rejects_a_non_executable()
    {
        string dir = TempDir();
        try
        {
            var exe = new GitHubUpdater(new HttpClient(new BytesHandler([(byte)'M', (byte)'Z', 0, 0])));
            var asset = new UpdateAsset("Zox.exe", "https://example.test/zox", 4);

            string path = await exe.DownloadAsync(asset, dir);

            Assert.Equal([(byte)'M', (byte)'Z', 0, 0], await File.ReadAllBytesAsync(path));
            Assert.False(File.Exists(path + ".part"));

            var text = new GitHubUpdater(new HttpClient(new BytesHandler("hello"u8.ToArray())));
            string bad = Path.Combine(dir, "bad");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                text.DownloadAsync(new UpdateAsset("Zox.exe", "https://example.test/zox", 5), bad));
            Assert.False(File.Exists(Path.Combine(bad, "Zox.exe")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Apply_swaps_the_executable_and_keeps_the_old_one_for_cleanup()
    {
        string dir = TempDir();
        try
        {
            string target = Path.Combine(dir, "Zox.exe");
            string staged = Path.Combine(dir, "Zox-0.2.0.exe");
            File.WriteAllText(target, "old build");
            File.WriteAllText(staged, "new build");

            Assert.True(GitHubUpdater.Apply(staged, target));
            Assert.Equal("new build", File.ReadAllText(target));
            Assert.Equal("old build", File.ReadAllText(target + ".old"));

            GitHubUpdater.CleanupOld(target);
            Assert.False(File.Exists(target + ".old"));
            Assert.Equal("new build", File.ReadAllText(target));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Apply_replaces_an_old_backup_and_leaves_no_staging_file()
    {
        string dir = TempDir();
        try
        {
            string target = Path.Combine(dir, "Zox.exe");
            string staged = Path.Combine(dir, "Zox-0.3.0.exe");
            File.WriteAllText(target, "current build");
            File.WriteAllText(target + ".old", "an even older build");
            File.WriteAllText(staged, "new build");

            Assert.True(GitHubUpdater.Apply(staged, target));

            Assert.Equal("new build", File.ReadAllText(target));
            Assert.Equal("current build", File.ReadAllText(target + ".old"));
            Assert.False(File.Exists(target + ".new"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Apply_leaves_the_installed_build_alone_when_staging_fails()
    {
        string dir = TempDir();
        try
        {
            string target = Path.Combine(dir, "Zox.exe");
            string staged = Path.Combine(dir, "Zox-0.3.0.exe");
            File.WriteAllText(target, "current build");
            File.WriteAllText(staged, "new build");

            // The staging path exists as a DIRECTORY, so the copy cannot land.
            Directory.CreateDirectory(target + ".new");

            Assert.False(GitHubUpdater.Apply(staged, target, null, out string error));

            Assert.NotEmpty(error);
            Assert.Equal("current build", File.ReadAllText(target));
            Assert.False(File.Exists(target + ".old"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Apply_refuses_a_missing_staged_file()
    {
        string dir = TempDir();
        try
        {
            string target = Path.Combine(dir, "Zox.exe");
            File.WriteAllText(target, "old build");

            Assert.False(GitHubUpdater.Apply(Path.Combine(dir, "nope.exe"), target));
            Assert.Equal("old build", File.ReadAllText(target));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "zox-update-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private sealed class BytesHandler(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(body),
            });
    }
}
