using Zox.Core.Flags;
using Xunit;

namespace Zox.Core.Tests;

public class FlagTypesTests
{
    [Theory]
    [InlineData("FFlagDebugDisplayFPS", "DebugDisplayFPS")]
    [InlineData("DFIntTaskSchedulerTargetFps", "TaskSchedulerTargetFps")]
    [InlineData("FStringPlaceName", "PlaceName")]
    [InlineData("SFFlagSomething", "Something")]
    [InlineData("NoPrefixAtAll", "NoPrefixAtAll")]
    [InlineData("DFInterpolationMaxDelayMSec", "DFInterpolationMaxDelayMSec")]
    public void CleanPrefix_strips_known_prefixes(string name, string expected)
    {
        Assert.Equal(expected, FlagTypes.CleanPrefix(name));
    }

    [Fact]
    public void A_name_that_starts_with_a_prefix_word_is_not_stripped()
    {
        // "DFInterpolation" starts with the letters "DFInt" but is not DFInt + "erpolation".
        Assert.Equal("DFInterpolationMaxDelayMSec",
            FlagTypes.CleanPrefix("DFInterpolationMaxDelayMSec"));
    }

    [Theory]
    [InlineData("FFlagDebugDisplayFPS", "bool")]
    [InlineData("DFFlagDebugDisplayFPS", "bool")]
    [InlineData("SFFlagDebugDisplayFPS", "bool")]
    [InlineData("FLogNetworkTraffic", "bool")]
    [InlineData("DFLogNetworkTraffic", "bool")]
    [InlineData("SFLogNetworkTraffic", "bool")]
    [InlineData("FIntTaskSchedulerTargetFps", "int")]
    [InlineData("DFIntTaskSchedulerTargetFps", "int")]
    [InlineData("SFIntTaskSchedulerTargetFps", "int")]
    [InlineData("FFloatCameraSensitivity", "float")]
    [InlineData("DFFloatCameraSensitivity", "float")]
    [InlineData("SFFloatCameraSensitivity", "float")]
    [InlineData("FStringPlaceName", "string")]
    [InlineData("DFStringPlaceName", "string")]
    [InlineData("SFStringPlaceName", "string")]
    [InlineData("NoPrefixAtAll", null)]
    public void TypeForName_uses_the_prefix(string name, string? expected)
    {
        Assert.Equal(expected, FlagTypes.TypeForName(name));
    }

    [Theory]
    [InlineData("FFloatCameraSensitivity", "1", "float")]
    [InlineData("FLogNetworkTraffic", "1", "bool")]
    [InlineData("FFlagDebugDisplayFPS", "1", "bool")]
    [InlineData("FIntTaskSchedulerTargetFps", "60", "int")]
    public void InferTypeForName_prefers_the_name_over_the_value(
        string name, string value, string expected)
    {
        Assert.Equal(expected, FlagTypes.InferTypeForName(name, value));
    }

    [Theory]
    [InlineData("True", "bool")]
    [InlineData("false", "bool")]
    [InlineData("123", "int")]
    [InlineData("-42", "int")]
    [InlineData("0x1F", "int")]
    [InlineData("3.14", "float")]
    [InlineData("1e5", "float")]
    [InlineData("en-us", "string")]
    [InlineData("", "string")]
    [InlineData(null, "string")]
    public void InferType_classifies_values(string? value, string expected)
    {
        Assert.Equal(expected, FlagTypes.InferType(value));
    }
}
