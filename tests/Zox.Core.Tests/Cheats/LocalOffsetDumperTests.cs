using Zox.Core.Cheats;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// The pure verification rule the local offset dumper uses to recognise a
/// camera rotation matrix without trusting a candidate address's context.
/// </summary>
public class LocalOffsetDumperTests
{
    [Fact]
    public void Identity_is_an_orthonormal_rotation()
    {
        Assert.True(LocalOffsetDumper.IsRotationMatrix(Mat3.Identity));
    }

    [Fact]
    public void A_right_angle_rotation_is_accepted()
    {
        // 90 degrees about Z: rows remain unit length and mutually orthogonal.
        var m = new Mat3(0, -1, 0,
                         1, 0, 0,
                         0, 0, 1);
        Assert.True(LocalOffsetDumper.IsRotationMatrix(m));
    }

    [Fact]
    public void A_scaled_matrix_is_rejected()
    {
        var scaled = new Mat3(2, 0, 0,
                              0, 2, 0,
                              0, 0, 2);
        Assert.False(LocalOffsetDumper.IsRotationMatrix(scaled));
    }

    [Fact]
    public void Skewed_rows_are_rejected()
    {
        // Unit-length rows but not orthogonal.
        var m = new Mat3(1, 0, 0,
                         0.5f, 0.866f, 0,
                         0, 0, 1);
        Assert.False(LocalOffsetDumper.IsRotationMatrix(m));
    }

    [Fact]
    public void Non_finite_matrix_is_rejected()
    {
        var m = new Mat3(float.NaN, 0, 0,
                         0, 1, 0,
                         0, 0, 1);
        Assert.False(LocalOffsetDumper.IsRotationMatrix(m));
    }
}
