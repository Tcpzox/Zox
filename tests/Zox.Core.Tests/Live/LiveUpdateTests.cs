using Zox.Core.Updates;
using Xunit;
using Xunit.Abstractions;

namespace Zox.Core.Tests;

/// <summary>
/// LIVE check of what UpdateHost calls at launch: GitHub's /releases/latest
/// must parse into a release with a Zox.exe asset, and a deliberately older
/// version must be offered as an update. Skipped unless ZOX_LIVE_ROBLOX=1.
/// </summary>
public sealed class LiveUpdateTests
{
    private readonly ITestOutputHelper _out;

    public LiveUpdateTests(ITestOutputHelper output) => _out = output;

    [LiveFact]
    public async Task Latest_release_on_github_parses_and_offers_an_exe()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var updater = new GitHubUpdater(http);

        ReleaseInfo? release = await updater.GetLatestAsync();

        Assert.NotNull(release);
        _out.WriteLine($"latest tag: {release!.Tag} ({release.Assets.Count} asset(s))");
        foreach (var a in release.Assets)
            _out.WriteLine($"  {a.Name}  {a.Size:N0} bytes");

        Assert.NotNull(GitHubUpdater.ParseVersion(release.Tag));
        UpdateAsset? asset = GitHubUpdater.PickAsset(release);
        Assert.NotNull(asset);
        Assert.EndsWith("Zox.exe", asset!.Name, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(release.Assets, a =>
            a.Name.Equals("Zox-Setup.zip", StringComparison.OrdinalIgnoreCase));

        Assert.NotNull(GitHubUpdater.NewerVersion("0.0.1", release));
        Assert.Null(GitHubUpdater.NewerVersion("999.0.0", release));
    }
}
