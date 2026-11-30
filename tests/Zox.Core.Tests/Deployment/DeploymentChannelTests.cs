using Xunit;
using Zox.Core.Deployment;

namespace Zox.Core.Tests;

public class DeploymentChannelTests
{
    [Theory]
    [InlineData(null, "production")]
    [InlineData("", "production")]
    [InlineData("  ZLive  ", "zlive")]
    [InlineData("ZCANARY", "zcanary")]
    [InlineData("zlive/../../etc", "production")]
    [InlineData("production", "production")]
    public void Normalize_TrimsLowercasesAndRejectsUnsafeValues(string? input, string expected)
    {
        Assert.Equal(expected, DeploymentChannel.Normalize(input));
    }

    [Theory]
    [InlineData("production", "Production")]
    [InlineData("zlive", "ZLive (beta)")]
    [InlineData("zcanary", "ZCanary (experimental)")]
    [InlineData("zintegration", "ZIntegration")]
    [InlineData("bogus", "Production")]
    public void Label_NamesEveryChannel(string channel, string expected)
    {
        Assert.Equal(expected, DeploymentChannel.Label(channel));
    }

    [Fact]
    public void IdForLabel_RoundTripsEveryChannel()
    {
        foreach (string channel in DeploymentChannel.All)
            Assert.Equal(channel, DeploymentChannel.IdForLabel(DeploymentChannel.Label(channel)));
    }

    [Fact]
    public void IsKnown_OnlyAcceptsTheListedChannels()
    {
        Assert.True(DeploymentChannel.IsKnown("zlive"));
        Assert.False(DeploymentChannel.IsKnown("nightly"));
    }

    [Fact]
    public void UrlForChannel_ProductionKeepsThePlainEndpoint()
    {
        Assert.Equal(VersionCheck.DefaultUrl, VersionCheck.UrlForChannel("production"));
        Assert.Equal(VersionCheck.DefaultUrl, VersionCheck.UrlForChannel(null));
    }

    [Fact]
    public void UrlForChannel_AppendsTheChannelPath()
    {
        Assert.EndsWith("/channel/zlive", VersionCheck.UrlForChannel("zlive"));
        Assert.Contains("/WindowsPlayer", VersionCheck.UrlForChannel("ZCanary"));
        Assert.EndsWith("/channel/zcanary", VersionCheck.UrlForChannel("ZCanary"));
    }
}
