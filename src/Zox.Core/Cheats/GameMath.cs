namespace Zox.Core.Cheats;

/// <summary>A screen-space point, in pixels relative to the Roblox client.</summary>
public readonly record struct Vec2(float X, float Y)
{
    public static readonly Vec2 Zero;

    public float Length => MathF.Sqrt(X * X + Y * Y);

    public bool IsFinite => float.IsFinite(X) && float.IsFinite(Y);

    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
}

/// <summary>A world-space point, in Roblox studs.</summary>
public readonly record struct Vec3(float X, float Y, float Z)
{
    public static readonly Vec3 Zero;

    public bool IsZero => X == 0f && Y == 0f && Z == 0f;

    public bool IsFinite => float.IsFinite(X) && float.IsFinite(Y) && float.IsFinite(Z);

    public float Length => MathF.Sqrt(X * X + Y * Y + Z * Z);

    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public static Vec3 operator *(Vec3 a, float s) => new(a.X * s, a.Y * s, a.Z * s);

    /// <summary>Distance from <paramref name="other"/>.</summary>
    public float DistanceTo(Vec3 other) => (this - other).Length;
}

/// <summary>
/// A 3×3 matrix, row-major. Roblox stores the camera's rotation this way:
/// column 0 is right, column 1 is up and column 2 is "back" (negative forward,
/// because Roblox's forward axis is -Z).
/// </summary>
public readonly struct Mat3
{
    public readonly float M00, M01, M02;
    public readonly float M10, M11, M12;
    public readonly float M20, M21, M22;

    public Mat3(float m00, float m01, float m02,
                float m10, float m11, float m12,
                float m20, float m21, float m22)
    {
        M00 = m00; M01 = m01; M02 = m02;
        M10 = m10; M11 = m11; M12 = m12;
        M20 = m20; M21 = m21; M22 = m22;
    }

    public static readonly Mat3 Identity = new(1, 0, 0, 0, 1, 0, 0, 0, 1);

    public bool IsFinite =>
        float.IsFinite(M00) && float.IsFinite(M01) && float.IsFinite(M02) &&
        float.IsFinite(M10) && float.IsFinite(M11) && float.IsFinite(M12) &&
        float.IsFinite(M20) && float.IsFinite(M21) && float.IsFinite(M22);

    /// <summary>Nine floats in row-major order — exactly the bytes written at
    /// <c>Camera.Rotation</c>.</summary>
    public float[] ToRowMajor() =>
        [M00, M01, M02, M10, M11, M12, M20, M21, M22];

    public static Mat3 FromRowMajor(ReadOnlySpan<float> v) =>
        new(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8]);
}

/// <summary>A 4×4 matrix, row-major — Roblox's world→clip view matrix.</summary>
public readonly struct Mat4
{
    public readonly float M00, M01, M02, M03;
    public readonly float M10, M11, M12, M13;
    public readonly float M20, M21, M22, M23;
    public readonly float M30, M31, M32, M33;

    public Mat4(float m00, float m01, float m02, float m03,
                float m10, float m11, float m12, float m13,
                float m20, float m21, float m22, float m23,
                float m30, float m31, float m32, float m33)
    {
        M00 = m00; M01 = m01; M02 = m02; M03 = m03;
        M10 = m10; M11 = m11; M12 = m12; M13 = m13;
        M20 = m20; M21 = m21; M22 = m22; M23 = m23;
        M30 = m30; M31 = m31; M32 = m32; M33 = m33;
    }

    /// <summary>Matrix × column vector (x, y, z, 1).</summary>
    public (float X, float Y, float Z, float W) Transform(Vec3 v)
    {
        float x = v.X, y = v.Y, z = v.Z;
        return (M00 * x + M01 * y + M02 * z + M03,
                M10 * x + M11 * y + M12 * z + M13,
                M20 * x + M21 * y + M22 * z + M23,
                M30 * x + M31 * y + M32 * z + M33);
    }

    public float[] ToRowMajor() =>
    [
        M00, M01, M02, M03, M10, M11, M12, M13,
        M20, M21, M22, M23, M30, M31, M32, M33,
    ];

    public static Mat4 FromRowMajor(ReadOnlySpan<float> v) =>
        new(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7],
            v[8], v[9], v[10], v[11], v[12], v[13], v[14], v[15]);

    public bool IsFinite
    {
        get
        {
            foreach (float f in ToRowMajor())
            {
                if (!float.IsFinite(f))
                    return false;
            }
            return true;
        }
    }
}

/// <summary>Yaw/pitch look angles, radians. Yaw wraps; pitch is ±π/2.</summary>
public readonly record struct AimAngles(float Yaw, float Pitch);

/// <summary>
/// Every geometric rule the aimbot and the ESP need, as pure functions.
///
/// This is the half of the cheat that can be unit-tested: no Win32, no process
/// handle, no screen. The conventions are not invented here — they come from a
/// working external cheat (reference/dem/04-aimbot.md, 06-esp.md), where the
/// numbers are exact because they were decompiled, not derived:
///
///   * Roblox forward is -Z, so yaw is atan2(-x, -z).
///   * The camera rotation matrix's third column is BACK, not forward.
///   * The view matrix already contains the projection; a point is on screen
///     when w &gt; 0.1 and its NDC lands in [-1, 1].
/// </summary>
public static class GameMath
{
    /// <summary>
    /// Project a world point to client pixels.
    ///
    /// <paramref name="windowOrigin"/> is the Roblox client's top-left on the
    /// desktop. The ESP needs it (it draws in a window of its own); the aimbot
    /// does not, because it compares against the cursor in the same space and
    /// simply passes <see cref="Vec2.Zero"/>.
    /// </summary>
    public static bool WorldToScreen(in Mat4 view, Vec2 viewport, Vec3 world,
        Vec2 windowOrigin, out Vec2 screen, float minDepth = 0.1f)
    {
        screen = Vec2.Zero;

        if (viewport.X <= 1f || viewport.Y <= 1f || !view.IsFinite || !world.IsFinite)
            return false;

        var (x, y, _, w) = view.Transform(world);

        // w <= minDepth is behind the camera or so close to the eye that
        // dividing by it throws the point thousands of pixels off screen.
        // It would mirror the point to the wrong side of the screen too, which
        // is how a target behind you gets shot at.
        if (!float.IsFinite(w) || w < minDepth)
            return false;

        float invW = 1f / w;
        float ndcX = x * invW;
        float ndcY = y * invW;

        if (!float.IsFinite(ndcX) || !float.IsFinite(ndcY))
            return false;

        // NDC [-1,1] → pixels, Y flipped (screen Y grows downward).
        float px = viewport.X * 0.5f * ndcX + viewport.X * 0.5f + windowOrigin.X;
        float py = -viewport.Y * 0.5f * ndcY + viewport.Y * 0.5f + windowOrigin.Y;

        if (!float.IsFinite(px) || !float.IsFinite(py))
            return false;

        screen = new Vec2(px, py);
        return true;
    }

    /// <summary>
    /// A stable character box from the middle of the head and the middle of
    /// the feet, plus the character's world width/height ratio. Returns false
    /// when either point is behind the near plane or the box would be absurd
    /// (the camera is inside or right on top of the character).
    ///
    /// WHY NOT THE UNION OF PART CORNERS: a single part corner that lands just
    /// in front of the camera plane projects to tens of thousands of pixels, and
    /// the union turned that into a giant rectangle that jumped every frame.
    /// </summary>
    public static bool TryCharacterBox(in Mat4 view, Vec2 viewport, Vec2 windowOrigin,
        Vec3 topCenter, Vec3 bottomCenter, float worldWidth, float worldHeight,
        float minDepth, out float minX, out float minY, out float maxX, out float maxY)
    {
        minX = minY = maxX = maxY = 0f;

        if (!WorldToScreen(view, viewport, topCenter, windowOrigin, out var top, minDepth) ||
            !WorldToScreen(view, viewport, bottomCenter, windowOrigin, out var bottom, minDepth))
            return false;

        float height = MathF.Abs(bottom.Y - top.Y);
        if (!float.IsFinite(height) || height < 0.25f)
            return false;

        float ratio = worldWidth > 0f && worldHeight > 0.05f &&
                      float.IsFinite(worldWidth) && float.IsFinite(worldHeight)
            ? Math.Clamp(worldWidth / worldHeight, 0.25f, 1.25f)
            : 0.6f;
        float width = height * ratio;
        float centreX = (top.X + bottom.X) * 0.5f;

        minX = centreX - width * 0.5f;
        maxX = centreX + width * 0.5f;
        minY = MathF.Min(top.Y, bottom.Y);
        maxY = MathF.Max(top.Y, bottom.Y);

        if (!float.IsFinite(minX) || !float.IsFinite(maxX) ||
            !float.IsFinite(minY) || !float.IsFinite(maxY))
            return false;

        // A box larger than twice the viewport is not a box around a player;
        // it is the camera sitting inside the character.
        if (height > viewport.Y * 2f || width > viewport.X * 2f)
            return false;

        // Entirely off screen by more than a viewport: nothing to draw.
        if (maxX < -viewport.X || minX > viewport.X * 2f ||
            maxY < -viewport.Y || minY > viewport.Y * 2f)
            return false;

        return true;
    }

    /// <summary>The yaw/pitch that looks from <paramref name="from"/> at
    /// <paramref name="to"/>.</summary>
    public static AimAngles LookAngles(Vec3 from, Vec3 to)
    {
        Vec3 d = to - from;
        float len = d.Length;
        if (len < 0.0001f || !float.IsFinite(len))
            return new AimAngles(0, 0);

        float nx = d.X / len, ny = d.Y / len, nz = d.Z / len;
        float yaw = MathF.Atan2(-nx, -nz);
        float pitch = MathF.Asin(Math.Clamp(ny, -1f, 1f));
        return new AimAngles(yaw, pitch);
    }

    /// <summary>
    /// The camera basis for a look direction. Verbatim from the decompiled
    /// <c>CheatsService.AnglesToMatrix</c>; do not "simplify" the signs.
    /// </summary>
    public static Mat3 AnglesToMatrix(float yaw, float pitch)
    {
        float cy = MathF.Cos(yaw), sy = MathF.Sin(yaw);
        float cp = MathF.Cos(pitch), sp = MathF.Sin(pitch);

        return new Mat3(
            cy, sy * sp, sy * cp,
            0f, cp, -sp,
            -sy, cy * sp, cy * cp);
    }

    /// <summary>Inverse of <see cref="AnglesToMatrix"/>: read the back vector
    /// (third column, negated) back out. Used for smoothing from the camera's
    /// current aim.</summary>
    public static AimAngles MatrixAngles(in Mat3 m)
    {
        float bx = -m.M02, by = -m.M12, bz = -m.M22;
        float len = MathF.Sqrt(bx * bx + by * by + bz * bz);
        if (len < 0.0001f || !float.IsFinite(len))
            return new AimAngles(0, 0);

        bx /= len; by /= len; bz /= len;
        float yaw = MathF.Atan2(-bx, -bz);
        float pitch = MathF.Asin(Math.Clamp(by, -1f, 1f));
        return new AimAngles(yaw, pitch);
    }

    /// <summary>Signed smallest turn from one yaw to another, in (-π, π].</summary>
    public static float ShortestAngleDelta(float from, float to)
    {
        float d = (to - from) % (MathF.PI * 2f);
        if (d > MathF.PI)
            d -= MathF.PI * 2f;
        else if (d < -MathF.PI)
            d += MathF.PI * 2f;
        return d;
    }

    /// <summary>
    /// Frame-rate independent approach from the current aim toward the target.
    /// <paramref name="smoothing"/> is the setting's 1..20 slider: 1 means
    /// instant, higher means slower. Alpha is clamped, so a stalled tick can
    /// never overshoot.
    /// </summary>
    public static AimAngles Smooth(AimAngles current, AimAngles target,
        float smoothing, float dtSeconds)
    {
        if (smoothing <= 1.01f)
            return target;

        float tau = Math.Clamp(smoothing, 1f, 50f) * 0.008f;
        float alpha = 1f - MathF.Exp(-Math.Max(0f, dtSeconds) / tau);
        alpha = Math.Clamp(alpha, 0f, 1f);

        float yaw = current.Yaw + ShortestAngleDelta(current.Yaw, target.Yaw) * alpha;
        float pitch = current.Pitch + (target.Pitch - current.Pitch) * alpha;
        return new AimAngles(yaw, pitch);
    }

    /// <summary>One frame of velocity lead (16 ms, 60 Hz) scaled by the
    /// setting. A zero or non-finite velocity is not a prediction.</summary>
    public static Vec3 Predict(Vec3 position, Vec3 velocity, float factor)
    {
        if (velocity.IsZero || !velocity.IsFinite || !position.IsFinite)
            return position;

        float f = float.IsFinite(factor) && factor > 0f ? factor : 1f;
        float t = 0.016f * f;
        return new Vec3(position.X + velocity.X * t,
                        position.Y + velocity.Y * t,
                        position.Z + velocity.Z * t);
    }

    /// <summary>The eight corners of an axis-aligned box, in the order
    /// (x,y,z) = all ± combinations.</summary>
    public static Vec3[] BoxCorners(Vec3 center, Vec3 size)
    {
        float hx = size.X * 0.5f, hy = size.Y * 0.5f, hz = size.Z * 0.5f;

        return
        [
            new(center.X - hx, center.Y - hy, center.Z - hz),
            new(center.X + hx, center.Y - hy, center.Z - hz),
            new(center.X - hx, center.Y + hy, center.Z - hz),
            new(center.X + hx, center.Y + hy, center.Z - hz),
            new(center.X - hx, center.Y - hy, center.Z + hz),
            new(center.X + hx, center.Y - hy, center.Z + hz),
            new(center.X - hx, center.Y + hy, center.Z + hz),
            new(center.X + hx, center.Y + hy, center.Z + hz),
        ];
    }

    /// <summary>Screen-space union of projected points. Returns false when no
    /// point projected (the box is entirely behind the camera).</summary>
    public static bool TryScreenBounds(IReadOnlyList<Vec2> points,
        out float minX, out float minY, out float maxX, out float maxY)
    {
        minX = float.MaxValue; minY = float.MaxValue;
        maxX = float.MinValue; maxY = float.MinValue;
        bool any = false;

        foreach (var p in points)
        {
            if (!p.IsFinite)
                continue;
            any = true;
            minX = Math.Min(minX, p.X);
            minY = Math.Min(minY, p.Y);
            maxX = Math.Max(maxX, p.X);
            maxY = Math.Max(maxY, p.Y);
        }

        return any;
    }

    /// <summary>
    /// Andrew's monotone chain. The ESP fills this as the silhouette of a limb
    /// instead of drawing a fat box around it.
    /// </summary>
    public static List<Vec2> ConvexHull(List<Vec2> points)
    {
        if (points.Count <= 3)
            return [.. points];

        var sorted = points
            .Where(p => p.IsFinite)
            .OrderBy(p => p.Y)
            .ThenBy(p => p.X)
            .ToList();

        if (sorted.Count <= 3)
            return sorted;

        var hull = new List<Vec2>(sorted.Count * 2);

        static float Cross(Vec2 o, Vec2 a, Vec2 b) =>
            (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

        foreach (var p in sorted)
        {
            while (hull.Count >= 2 && Cross(hull[^2], hull[^1], p) <= 0f)
                hull.RemoveAt(hull.Count - 1);
            hull.Add(p);
        }

        int lower = hull.Count + 1;
        for (int i = sorted.Count - 1; i >= 0; i--)
        {
            var p = sorted[i];
            while (hull.Count >= lower && Cross(hull[^2], hull[^1], p) <= 0f)
                hull.RemoveAt(hull.Count - 1);
            hull.Add(p);
        }

        hull.RemoveAt(hull.Count - 1);
        return hull;
    }

    /// <summary>Distance fade for the ESP: 1 until 70 % of the limit, then a
    /// straight ramp down to 0. A limit of 0 (or an absurd one) means no fade.</summary>
    public static float DistanceAlpha(float distance, float maxDistance)
    {
        if (maxDistance is <= 0f or >= 10000f || distance <= 0f || !float.IsFinite(distance))
            return 1f;

        float fadeStart = maxDistance * 0.7f;
        if (distance >= maxDistance)
            return 0f;
        if (distance <= fadeStart)
            return 1f;

        return 1f - (distance - fadeStart) / (maxDistance - fadeStart);
    }
}
