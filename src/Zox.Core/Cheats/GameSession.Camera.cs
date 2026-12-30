using Zox.Core.Logging;
using Zox.Core.Memory;

namespace Zox.Core.Cheats;

public sealed partial class GameSession : IDisposable
{
    // ------------------------------------------------------------- camera

    public long CameraAddress
    {
        get
        {
            if (_workspace == 0)
                return 0;
            long camera = _reader.ReadInt64(_workspace + Offsets.WorkspaceCurrentCamera);
            // Camera objects are heap pointers; reject the sentinels.
            return camera is > 0 and < 0x7FFF_FFFF_FFFF ? camera : 0;
        }
    }

    public Vec3 CameraPosition
    {
        get
        {
            long camera = CameraAddress;
            if (camera == 0)
                return Vec3.Zero;

            ResolveCameraFrame(camera);
            return ProcessGameReader.ReadVec3(_reader, camera + _cameraPositionOffset);
        }
    }

    public Mat3 CameraRotation
    {
        get
        {
            long camera = CameraAddress;
            if (camera == 0)
                return Mat3.Identity;

            ResolveCameraFrame(camera);
            return ProcessGameReader.ReadMat3(_reader, camera + _cameraRotationOffset);
        }
    }

    // The camera's CFrame, found per camera object rather than trusted from a
    // dump: layout numbers move between builds, and a wrong pair here is silent
    // — Position read (0,1,0) and Rotation read a non-orthonormal block, so the
    // aimbot smoothed from a camera that was not there.
    private long _cameraResolvedFor = -1;
    private long _cameraRotationOffset;
    private long _cameraPositionOffset;

    private void ResolveCameraFrame(long camera)
    {
        if (_cameraResolvedFor == camera)
            return;

        _cameraResolvedFor = camera;
        _cameraRotationOffset = 0;
        _cameraPositionOffset = 0;

        var view = ViewMatrix;
        var viewport = Viewport;
        var centre = new Vec2(viewport.X * 0.5f, viewport.Y * 0.5f);
        bool canTest = view.IsFinite && viewport.X > 1f && viewport.Y > 1f;

        // The dump's number first, then the object scanned for the geometry.
        var order = new List<long>(160) { Offsets.CameraRotation };
        for (long offset = 0; offset <= 0x400; offset += 4)
        {
            if (offset != Offsets.CameraRotation)
                order.Add(offset);
        }

        long fallback = 0;

        foreach (long offset in order)
        {
            if (offset < 0 || !IsRotationMatrix(camera + offset, out var rotation))
                continue;

            var position = ProcessGameReader.ReadVec3(_reader, camera + offset + 36);
            if (!position.IsFinite || position.IsZero)
                continue;

            long rotationOffset = offset;

            if (!canTest)
            {
                Accept(rotationOffset);
                return;
            }

            // A CFrame's forward is its third column negated. Staring along it
            // must land on the middle of the viewport — that is what makes this
            // the camera and not another orthonormal block in the object.
            var m = rotation.ToRowMajor();
            var forward = new Vec3(-m[2], -m[5], -m[8]);
            var ahead = new Vec3(position.X + forward.X * 20f,
                position.Y + forward.Y * 20f, position.Z + forward.Z * 20f);

            if (GameMath.WorldToScreen(view, viewport, ahead, Vec2.Zero, out var screen) &&
                (screen - centre).Length < viewport.X * 0.15f)
            {
                Accept(rotationOffset);
                return;
            }

            if (fallback == 0)
                fallback = rotationOffset;
        }

        if (fallback != 0)
            Accept(fallback);

        void Accept(long rotationOffset)
        {
            _cameraRotationOffset = rotationOffset;
            _cameraPositionOffset = rotationOffset + 36;
        }
    }

    /// <summary>A CFrame's rotation: three unit rows, mutually perpendicular.
    /// A non-orthonormal block is a different field whose floats merely look
    /// finite — the exact failure that made the FOV/aim camera read garbage.</summary>
    private bool IsRotationMatrix(long address, out Mat3 rotation)
    {
        rotation = ProcessGameReader.ReadMat3(_reader, address);
        if (!rotation.IsFinite)
            return false;

        var v = rotation.ToRowMajor();

        float Length(int row) => MathF.Sqrt(v[row * 3] * v[row * 3] +
                                            v[row * 3 + 1] * v[row * 3 + 1] +
                                            v[row * 3 + 2] * v[row * 3 + 2]);
        float Dot(int a, int b) => v[a * 3] * v[b * 3] + v[a * 3 + 1] * v[b * 3 + 1] +
                                   v[a * 3 + 2] * v[b * 3 + 2];

        return MathF.Abs(Length(0) - 1f) < 0.02f &&
               MathF.Abs(Length(1) - 1f) < 0.02f &&
               MathF.Abs(Length(2) - 1f) < 0.02f &&
               MathF.Abs(Dot(0, 1)) < 0.02f &&
               MathF.Abs(Dot(0, 2)) < 0.02f &&
               MathF.Abs(Dot(1, 2)) < 0.02f;
    }

    /// <summary>
    /// Write the camera's look direction. This is the whole aimbot: no mouse
    /// input, no hook, no injected code — the engine applies the new rotation
    /// on its next frame.
    /// </summary>
    public bool WriteCameraRotation(in Mat3 rotation)
    {
        long camera = CameraAddress;
        if (camera == 0 || !rotation.IsFinite)
            return false;

        ResolveCameraFrame(camera);
        return ProcessGameReader.WriteMat3(_reader, camera + _cameraRotationOffset, rotation);
    }

    public Mat4 ViewMatrix
    {
        get
        {
            long offset = _viewMatrixOffset > 0 ? _viewMatrixOffset : Offsets.VisualEngineViewMatrix;
            return _visualEngine == 0 || offset <= 0 ? default
                : ProcessGameReader.ReadMat4(_reader, _visualEngine + offset);
        }
    }

    public Vec2 Viewport
    {
        get
        {
            if (_visualEngine == 0)
                return Vec2.Zero;
            Vec3 v = ProcessGameReader.ReadVec3(_reader, _visualEngine + Offsets.VisualEngineDimensions);
            return new Vec2(v.X, v.Y);
        }
    }

    // ------------------------------------------------------------- fov

    /// <summary>The camera's current FOV, in radians (0 when there is none).</summary>
    public float ReadFov()
    {
        long camera = CameraAddress;
        return camera == 0 ? 0f : _reader.ReadFloat(camera + Offsets.CameraFieldOfView);
    }

    /// <summary>Degrees, clamped where the engine stops accepting them.</summary>
    public bool TrySetFov(float degrees)
    {
        long camera = CameraAddress;
        if (camera == 0)
            return false;

        float radians = Math.Clamp(degrees, 10f, 120f) * (MathF.PI / 180f);

        if (!_fovCached)
        {
            float original = _reader.ReadFloat(camera + Offsets.CameraFieldOfView);
            _originalFov = float.IsFinite(original) && original > 0f ? original : 1.2217305f;
            _fovCached = true;
        }

        return ProcessGameReader.WriteFloat(_reader, camera + Offsets.CameraFieldOfView, radians);
    }
}
