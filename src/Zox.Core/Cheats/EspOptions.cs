using Zox.Core.Logging;
using Zox.Core.Memory;

namespace Zox.Core.Cheats;

/// <summary>Which ESP elements to build. Defaults match the shipped UI.</summary>
public sealed record EspOptions
{
    public bool Box { get; init; } = true;
    public bool Name { get; init; } = true;
    public bool Health { get; init; } = true;
    public bool Distance { get; init; } = true;
    public bool Skeleton { get; init; } = true;
    public bool Tracers { get; init; } = false;
    public bool Chams { get; init; } = false;
    public float MaxDistance { get; init; } = 2000f;

    /// <summary>Draw the aimbot's FOV circle while it is on.</summary>
    public bool ShowAimFov { get; init; } = true;
    public float AimFovRadius { get; init; }
    public bool SkipLocal { get; init; } = true;

    /// <summary>Team checking is deliberately absent: the reference reads a
    /// team reference from the character at +28, which is a per-build offset
    /// with no name in the offset dump, so it cannot be kept honest here.</summary>
    public bool TeamCheck => false;
}
