using Zox.Core.Logging;
using Zox.Core.Memory;

namespace Zox.Core.Cheats;

/// <summary>One part of a character, as cached from the object tree. <paramref
/// name="Address"/> is the BasePart instance itself, which is where a
/// non-primitive field such as CanCollide is written.</summary>
public sealed record PartInfo(string Name, long Address, long Primitive,
    Vec3 Position, Vec3 Size, Vec3 Velocity);

/// <summary>A character as read this tick: root, humanoid and every part.</summary>
public sealed class PlayerSnapshot
{
    public long Address { get; init; }
    public string Name { get; init; } = "";
    public long ModelAddress { get; init; }
    public long HumanoidAddress { get; init; }
    public long RootPrimitive { get; init; }
    public Vec3 Root { get; init; }
    public float Health { get; init; }
    public float MaxHealth { get; init; }
    public bool IsR15 { get; init; }
    public IReadOnlyList<PartInfo> Parts { get; init; } = [];

    public PartInfo? Part(string name)
    {
        foreach (var part in Parts)
        {
            if (string.Equals(part.Name, name, StringComparison.Ordinal))
                return part;
        }
        return null;
    }

    public bool HasPart(string name) => Part(name) is not null;
}

/// <summary>
/// Everything the ESP needs for one enemy, already projected to screen space.
/// The overlay only paints this; it never touches memory.
/// </summary>
public sealed class EspPlayer
{
    /// <summary>The Player instance address - the same key the player list and
    /// the aimbot's priority target use.</summary>
    public long Address { get; init; }

    public string Name { get; init; } = "";
    public float Health { get; init; }
    public float MaxHealth { get; init; }
    public float Distance { get; init; }
    public float Alpha { get; init; } = 1f;

    public bool OnScreen { get; init; }
    public float BoxX { get; init; }
    public float BoxY { get; init; }
    public float BoxW { get; init; }
    public float BoxH { get; init; }

    public Vec2 Head { get; init; }
    public Vec2 Root { get; init; }

    /// <summary>World-space root position, used by the radar.</summary>
    public Vec3 World { get; init; }

    public IReadOnlyList<(Vec2 From, Vec2 To)> Skeleton { get; init; } = [];
    public IReadOnlyList<List<Vec2>> PartHulls { get; init; } = [];
}

/// <summary>One matched BasePart from the optional object scan, projected to screen.</summary>
public sealed class EspObject
{
    public string Name { get; init; } = "";
    public float Distance { get; init; }
    public Vec2 Screen { get; init; }
}

/// <summary>One frame of ESP data plus the view it was built with.</summary>
public sealed class EspFrame
{
    public static readonly EspFrame Empty = new();

    public IReadOnlyList<EspPlayer> Players { get; init; } = [];
    public IReadOnlyList<EspObject> Objects { get; init; } = [];
    public Vec2 Viewport { get; init; }
    public Vec2 WindowOrigin { get; init; }

    /// <summary>Camera root and yaw for the radar.</summary>
    public Vec3 CameraPosition { get; init; }
    public float CameraYaw { get; init; }

    /// <summary>The aimbot's FOV circle, in client pixels, or 0 to draw none.</summary>
    public float AimFovRadius { get; init; }

    /// <summary>The switches this frame was built with, so the overlay paints
    /// exactly what the Unfair page asked for instead of every element.</summary>
    public EspOptions Options { get; init; } = new();
}

/// <summary>What the aimbot is allowed to shoot at.</summary>
public sealed record AimOptions(
    string TargetPart = AimParts.Nearest,
    float FovRadius = 150f,
    bool UseFov = true,
    bool Prediction = false,
    float PredictionFactor = 1f,
    IReadOnlyList<string>? IgnoreNames = null,
    float MaxDistance = 0f);

/// <summary>
/// A chosen target: which player it belongs to, the part's primitive (so the
/// lock can follow that exact bone), where it was on screen, and where it was
/// in the world. <see cref="Player"/> is what makes a lock verifiable — a name
/// is not unique, and the address is what the read pass keys on.
/// </summary>
public sealed record AimTarget(string PlayerName, long Primitive, Vec3 World,
    Vec2 Screen, float ScreenDistance, long Player = 0);

/// <summary>The target-part labels, stored as text in settings.json.</summary>
public static class AimParts
{
    public const string Nearest = "Nearest part";
    public const string Head = "Head";
    public const string HumanoidRootPart = "HumanoidRootPart";
    public const string LeftUpperArm = "Left upper arm";
    public const string RightUpperArm = "Right upper arm";

    public static readonly string[] Labels =
        [Nearest, Head, HumanoidRootPart, LeftUpperArm, RightUpperArm];

    public static string DefaultLabel => Head;

    public static bool IsKnown(string? label) => Array.IndexOf(Labels, label) >= 0;

    /// <summary>The Roblox part name a label means, or null for "nearest".</summary>
    public static string? PartName(string? label) => label switch
    {
        Head => "Head",
        HumanoidRootPart => "HumanoidRootPart",
        LeftUpperArm => "LeftUpperArm",
        RightUpperArm => "RightUpperArm",
        _ => null,
    };
}
