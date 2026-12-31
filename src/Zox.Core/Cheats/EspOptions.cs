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

    /// <summary>Snaplines start at the centre of the client instead of the bottom edge.</summary>
    public bool TracersFromCenter { get; init; } = false;

    /// <summary>Corner radar of nearby players.</summary>
    public bool Radar { get; init; } = false;
    public int RadarRange { get; init; } = EspRadar.DefaultRange;

    /// <summary>Box colour rule - see <see cref="EspColorRules"/>.</summary>
    public string ColorRule { get; init; } = EspColorRules.DefaultLabel;

    /// <summary>Name/distance labels for matching BaseParts in Workspace.</summary>
    public bool Objects { get; init; } = false;
    public string ObjectFilter { get; init; } = "";
    public int ObjectMaxDistance { get; init; } = 500;

    /// <summary>Team checking is deliberately absent: the reference reads a
    /// team reference from the character at +28, which is a per-build offset
    /// with no name in the offset dump, so it cannot be kept honest here.</summary>
    public bool TeamCheck => false;
}
