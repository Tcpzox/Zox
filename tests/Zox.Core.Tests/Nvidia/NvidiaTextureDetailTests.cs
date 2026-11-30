using Xunit;
using Zox.Core.Nvidia;

namespace Zox.Core.Tests.Nvidia;

/// <summary>
/// The LOD bias slider's arithmetic. The driver calls themselves need a real
/// NVIDIA GPU, but the value the user reads and the range the slider can send
/// must not drift from the driver's own scale (eighths of a bias, -32..120).
/// </summary>
public class NvidiaTextureDetailTests
{
    [Fact]
    public void Zero_is_the_driver_default()
    {
        Assert.Equal("Driver default", NvidiaTextureDetail.Describe(0));
    }

    [Theory]
    [InlineData(8, "LOD bias 1")]
    [InlineData(-8, "LOD bias -1")]
    [InlineData(120, "LOD bias 15")]
    [InlineData(-32, "LOD bias -4")]
    [InlineData(12, "LOD bias 1.5")]
    public void Values_are_shown_in_whole_bias_units(int stored, string label)
    {
        Assert.Equal(label, NvidiaTextureDetail.Describe(stored));
    }

    [Theory]
    [InlineData(-1000, -32)]
    [InlineData(1000, 120)]
    [InlineData(0, 0)]
    [InlineData(120, 120)]
    public void Clamp_matches_the_slider_range(int value, int expected)
    {
        Assert.Equal(expected, NvidiaTextureDetail.Clamp(value));
    }
}
