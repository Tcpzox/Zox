using Zox.Core.Deployment;
using Xunit;
using Xunit.Abstractions;

namespace Zox.Core.Tests;

/// <summary>
/// LIVE check of the downgrade picker's source: the real DeployHistory.txt +
/// setup-rbxcdn WindowsPlayer.json, returning 7 distinct builds newest-first,
/// and the newest build's GUID resolving to a real manifest on Roblox's CDN.
/// Skipped unless ZOX_LIVE_ROBLOX=1.
/// </summary>
public sealed class LiveVersionHistoryTests
{
    private readonly ITestOutputHelper _out;

    public LiveVersionHistoryTests(ITestOutputHelper output) => _out = output;

    [LiveFact]
    public async Task Recent_releases_resolve_to_real_cdn_manifests()
    {
        using var http = new HttpClient();
        var history = new VersionHistory(http);

        var recent = await history.GetRecentAsync(7);
        foreach (var release in recent)
            _out.WriteLine($"{release.FileVersion} -> {release.VersionGuid}");

        Assert.Equal(7, recent.Count);
        Assert.Equal(recent.Count, recent.Select(r => r.FileVersion).Distinct().Count());
        Assert.Equal(recent.Count, recent.Select(r => r.VersionGuid).Distinct().Count());

        for (int i = 1; i < recent.Count; i++)
        {
            Assert.True(Version.TryParse(recent[i - 1].FileVersion, out var newer)
                && Version.TryParse(recent[i].FileVersion, out var older)
                && newer >= older,
                $"{recent[i - 1].FileVersion} should sort above {recent[i].FileVersion}");
        }

        var cdn = new CdnClient(http);
        var manifest = await cdn.FetchManifestAsync(recent[0].VersionGuid);
        Assert.NotEmpty(manifest);
        _out.WriteLine($"newest manifest packages: {manifest.Count}");
    }
}
