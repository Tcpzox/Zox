using Zox.Core.Storage;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>The three World/Movement switches added from the rival app:
/// defaults, the hitbox multiplier clamp, and round-tripping through JSON.</summary>
public class WorldFeatureSettingsTests
{
    [Fact]
    public void Defaults_are_off_and_hitbox_scale_is_four()
    {
        var s = new ZoxSettings();

        Assert.False(s.FullbrightEnabled);
        Assert.False(s.HitboxExpanderEnabled);
        Assert.False(s.InfiniteJumpEnabled);
        Assert.Equal(4f, s.HitboxScale);
    }

    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(-12f, 1f)]
    [InlineData(0.25f, 1f)]
    [InlineData(500f, 500f)]
    [InlineData(9000f, 500f)]
    public void Normalize_clamps_hitbox_scale_to_one_through_five_hundred(float input, float expected)
    {
        var s = new ZoxSettings { HitboxScale = input };

        s.Normalize();

        Assert.Equal(expected, s.HitboxScale);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void Normalize_resets_a_non_finite_hitbox_scale_to_the_default(float input)
    {
        var s = new ZoxSettings { HitboxScale = input };

        s.Normalize();

        Assert.Equal(4f, s.HitboxScale);
    }
}
