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
    public void CleanPrefix_strips_known_prefixes(string name, string expected)
    {
        Assert.Equal(expected, FlagTypes.CleanPrefix(name));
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
