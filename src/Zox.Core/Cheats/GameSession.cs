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

    public IReadOnlyList<(Vec2 From, Vec2 To)> Skeleton { get; init; } = [];
    public IReadOnlyList<List<Vec2>> PartHulls { get; init; } = [];
}

/// <summary>One frame of ESP data plus the view it was built with.</summary>
public sealed class EspFrame
{
    public static readonly EspFrame Empty = new();

    public IReadOnlyList<EspPlayer> Players { get; init; } = [];
    public Vec2 Viewport { get; init; }
    public Vec2 WindowOrigin { get; init; }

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
    float PredictionFactor = 1f);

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

/// <summary>
/// Target selection, as pure rules over already-read data.
///
/// Selection is screen-space: the nearest projected part to the cursor that is
/// inside the FOV circle. That is what makes the aim feel like it "sees" what
/// you see — a world-space nearest target can be behind you or through a wall.
/// </summary>
public static class AimRules
{
    public static bool InFov(Vec2 point, Vec2 cursor, float radius, bool useFov)
    {
        if (!useFov)
            return true;
        if (radius <= 0f || !float.IsFinite(radius))
            return false;
        return (point - cursor).Length <= radius;
    }

    /// <summary>
    /// Where to aim on this character. Nearest = the part closest to the root
    /// (the torso), which is the most forgiving; a named part is exact.
    ///
    /// Prediction is applied per part, from that part's own velocity.
    /// </summary>
    public static (Vec3 World, long Primitive)? AimPoint(PlayerSnapshot player,
        AimOptions options)
    {
        PartInfo? chosen = options.TargetPart switch
        {
            AimParts.Head => player.Part("Head"),
            AimParts.HumanoidRootPart => player.Part("HumanoidRootPart"),
            AimParts.LeftUpperArm => player.Part("LeftUpperArm"),
            AimParts.RightUpperArm => player.Part("RightUpperArm"),
            _ => NearestPart(player),
        };

        chosen ??= NearestPart(player);
        if (chosen is null)
            return null;

        Vec3 world = options.Prediction
            ? GameMath.Predict(chosen.Position, chosen.Velocity, options.PredictionFactor)
            : chosen.Position;

        if (world.IsZero || !world.IsFinite)
            return null;

        return (world, chosen.Primitive);
    }

    private static PartInfo? NearestPart(PlayerSnapshot player)
    {
        PartInfo? best = null;
        float bestDistance = float.MaxValue;

        foreach (var part in player.Parts)
        {
            if (part.Position.IsZero || !part.Position.IsFinite)
                continue;

            float d = part.Position.DistanceTo(player.Root);
            if (d < bestDistance)
            {
                bestDistance = d;
                best = part;
            }
        }

        // A character with no usable part positions still has a root.
        return best ?? player.Part("HumanoidRootPart");
    }

    /// <summary>
    /// The target nearest the cursor inside the FOV circle, or null.
    /// <paramref name="projects"/> turns a world point into client pixels.
    /// </summary>
    public static AimTarget? PickBest(
        IReadOnlyList<PlayerSnapshot> players,
        AimOptions options,
        Vec2 cursor,
        Func<Vec3, Vec2?> project,
        long localPlayer = 0)
    {
        AimTarget? best = null;
        float bestDistance = float.MaxValue;

        foreach (var player in players)
        {
            if (localPlayer != 0 && player.Address == localPlayer)
                continue;
            if (player.Root.IsZero || !player.Root.IsFinite)
                continue;

            var aimPoint = AimPoint(player, options);
            if (aimPoint is null)
                continue;

            var (world, primitive) = aimPoint.Value;
            if (project(world) is not { } screen)
                continue;

            float distance = (screen - cursor).Length;
            if (!InFov(screen, cursor, options.FovRadius, options.UseFov))
                continue;
            if (distance >= bestDistance)
                continue;

            bestDistance = distance;
            best = new AimTarget(player.Name, primitive, world, screen, distance,
                player.Address);
        }

        return best;
    }
}

/// <summary>
/// One attach to one Roblox client: the roots (DataModel, Workspace, Players,
/// VisualEngine), the per-character cache, and the camera read/write.
///
/// This is the whole external foothold — no code is injected and no game
/// function is called. Everything above it (aimbot, ESP, FOV) is arithmetic on
/// what this class reads.
/// </summary>
public sealed class GameSession : IDisposable
{
    /// <summary>The parts a Roblox character is actually made of, R6 and R15.
    /// Anything else is not drawn and is not a target.</summary>
    private static readonly HashSet<string> RigParts = new(StringComparer.Ordinal)
    {
        "HumanoidRootPart", "Head", "Torso",
        "UpperTorso", "LowerTorso",
        "Left Arm", "Right Arm", "Left Leg", "Right Leg",
        "LeftUpperArm", "LeftLowerArm", "LeftHand",
        "RightUpperArm", "RightLowerArm", "RightHand",
        "LeftUpperLeg", "LeftLowerLeg", "LeftFoot",
        "RightUpperLeg", "RightLowerLeg", "RightFoot",
    };

    private readonly ProcessMemory _memory;
    private readonly IGameReader _reader;
    private readonly EventSink? _log;
    private readonly Dictionary<long, CachedCharacter> _characters = new();
    private List<PlayerSnapshot> _lastPlayers = [];
    private DateTime _lastPlayerRead = DateTime.MinValue;

    /// <summary>~66 Hz. Boxes do not need more, and the read budget does.</summary>
    private static readonly TimeSpan PlayerReadInterval = TimeSpan.FromMilliseconds(15);

    private long _dataModel;
    private long _workspace;
    private long _players;
    private long _visualEngine;
    private long _localPlayer;
    private long _lighting;
    private float _originalFov;
    private bool _fovCached;

    // Fullbright: the Lighting service's own values, saved once per Lighting
    // address so switching off puts the game's lighting back instead of
    // leaving a bright, fogless place behind.
    private long _fullbrightCachedFor;
    private bool _fullbrightCached;
    private float _originalBrightness;
    private Vec3 _originalAmbient;
    private Vec3 _originalOutdoorAmbient;
    private float _originalFogEnd;
    private float _originalFogStart;
    private bool _originalFogStartCached;
    private Vec3 _originalColorShiftTop;
    private bool _originalColorShiftTopCached;
    private Vec3 _originalColorShiftBottom;
    private bool _originalColorShiftBottomCached;
    private Vec3 _originalGradientTop;
    private bool _originalGradientTopCached;
    private Vec3 _originalGradientBottom;
    private bool _originalGradientBottomCached;
    private byte _originalGlobalShadows;
    private bool _originalGlobalShadowsCached;

    // Hitbox expander: every visible rig part's own Primitive.Size, saved per
    // primitive the first time it is touched, with the size we wrote into it.
    // Off puts the character back exactly as it was.
    private readonly Dictionary<long, SavedHitbox> _originalHitboxes = new();

    private sealed class SavedHitbox(Vec3 original)
    {
        public Vec3 Original { get; } = original;
        public Vec3 Target { get; set; } = original;
        public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
    }

    // Infinite jump: the Humanoid.Jump byte and JumpPower float before the
    // first write, per Humanoid, so off puts the character's own values back.
    private long _infJumpCachedFor;
    private bool _infJumpCached;
    private byte _originalJumpByte;
    private float _infJumpOriginalPower;
    private bool _infJumpOriginalPowerCached;
    private long _infJumpMirrorOffset;

    public GameSession(ProcessMemory memory, CheatOffsetTable offsets, EventSink? log = null)
    {
        _memory = memory ?? throw new ArgumentNullException(nameof(memory));
        _reader = new ProcessGameReader(memory);
        Offsets = offsets ?? throw new ArgumentNullException(nameof(offsets));
        _log = log;
    }

    /// <summary>Test/fake constructor: any reader, no process handle.</summary>
    public GameSession(IGameReader reader, CheatOffsetTable offsets, EventSink? log = null)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _memory = null!;
        Offsets = offsets ?? throw new ArgumentNullException(nameof(offsets));
        _log = log;
    }

    public CheatOffsetTable Offsets { get; }

    public IGameReader Reader => _reader;

    public nuint ModuleBase => _memory?.BaseAddress ?? 0;

    public uint Pid => _memory?.Pid ?? 0;

    public bool IsAttached => _memory is not null && _memory.IsAttached;

    public bool IsAlive => _memory is null || _memory.IsAlive();

    public long DataModel => _dataModel;
    public long Workspace => _workspace;
    public long Players => _players;
    public long Lighting => _lighting;
    public long VisualEngine => _visualEngine;
    public long LocalPlayerAddress => _localPlayer;

    /// <summary>Players returned by the last ReadPlayers — for the log line that
    /// distinguishes "nobody to draw" from "everything is broken".</summary>
    public int LastPlayerCount { get; private set; }

    /// <summary>Where the last ReadPlayers pass stopped: how many children the
    /// Players service had, how many were Players, how many had a character
    /// model, and how many produced a snapshot. One line in the log is the
    /// difference between "nobody is in the game" and "the tree walk is dead
    /// at step 3".</summary>
    public string LastPlayersNote { get; private set; } = "";

    /// <summary>The LOCAL player's head (or root) from the last pass, or zero.
    ///
    /// It exists for one reason: the ESP skips you, so in a solo server the
    /// view matrix is never exercised and "nothing draws" cannot be told from
    /// "the projection is wrong". Projecting your own head proves it either
    /// way, without needing anyone else in the game.</summary>
    public Vec3 LocalHeadPosition { get; private set; }

    /// <summary>The roots are resolved. False means the client is still in its
    /// menu, in transition, or gone — not an error worth logging every tick.</summary>
    public bool IsReady => _dataModel != 0 && _workspace != 0 && _players != 0;

    /// <summary>The DataModel's class name: "Ugc"/game normally, "LuaApp" for
    /// the Roblox desktop shell that never holds a joined game.</summary>
    public string DataModelClass { get; private set; } = "";

    /// <summary>True when the attached DataModel is a real joined game rather
    /// than the desktop shell. World writes (fullbright, hitbox expander,
    /// infinite jump) only run against a game: the shell's Workspace is the
    /// home-page scene, nothing written there is a place, and its "players"
    /// are shell objects the engine did not expect another process to resize.</summary>
    public bool IsGameDataModel => _dataModel != 0 &&
        !string.Equals(DataModelClass, "LuaApp", StringComparison.Ordinal);

    /// <summary>
    /// Some roots only exist AFTER the client finishes loading: the VisualEngine
    /// (the renderer) and Players.LocalPlayer are both null while a game is
    /// joining. A session attached during the join therefore came up with
    /// visualEngine=0 and local=0, and because <see cref="IsReady"/> only asks
    /// for DataModel/Workspace/Players it never re-resolved: ESP had no view
    /// matrix (projected nothing) and the aimbot had no local player to skip and
    /// no world-to-screen to pick with — both silently dead while the log said
    /// "attached".
    /// </summary>
    public bool NeedsRootRefresh => _visualEngine == 0 || _localPlayer == 0;

    /// <summary>Attach to a client and find its roots. The caller supplies the
    /// offsets it wants; a table that is not <see cref="CheatOffsetTable.IsUsable"/>
    /// cannot resolve anything.</summary>
    public bool Attach(uint pid, int retries = 3)
    {
        if (_memory is null)
            return false;

        _characters.Clear();
        _lastPlayers = [];
        _lastPlayerRead = DateTime.MinValue;
        ResetRoots();
        _fovCached = false;

        if (!_memory.Attach(pid, retries))
            return false;

        return Refresh();
    }

    public void Detach()
    {
        _memory?.Detach();
        _characters.Clear();
        ResetRoots();
        _fovCached = false;
    }

    private void ResetRoots()
    {
        _dataModel = _workspace = _players = _visualEngine = _localPlayer = _lighting = 0;
        DataModelClass = "";
        _lastPlayers = [];
        _lastPlayerRead = DateTime.MinValue;
        _viewMatrixOffset = 0;
        _viewMatrixResolvedFor = -1;
    }

    /// <summary>
    /// Re-resolve the roots. Cheap and idempotent: this runs once per tick and
    /// must survive the client being in a teleport, where every pointer in the
    /// graph is valid one frame and gone the next.
    /// </summary>
    public bool Refresh()
    {
        if (!IsAttached || !Offsets.IsUsable)
            return false;

        nuint moduleBase = _memory.BaseAddress;
        if (moduleBase == 0)
            return false;

        long fakeDataModel = _reader.ReadInt64((long)moduleBase + Offsets.FakeDataModelPointer);
        long moduleModel = fakeDataModel != 0
            ? _reader.ReadInt64(fakeDataModel + Offsets.RealDataModel)
            : 0;

        _visualEngine = ResolveVisualEngine((long)moduleBase);
        long engineModel = EngineDataModel(_visualEngine);

        // PREFER THE ENGINE'S DATAMODEL. The module global is the desktop app's
        // data model while the app shell is up: it is a real DataModel with a
        // Workspace of its own and a Player with no character, so attaching to
        // it looks healthy and draws nothing. The VisualEngine names the
        // DataModel ITS engine renders, which is the game once one is joined.
        long realDataModel = engineModel != 0 ? engineModel : moduleModel;

        if (realDataModel == 0)
        {
            ResetRoots();
            return false;
        }

        _dataModel = realDataModel;

        // CLASS first, NAME second. Both are direct children of the DataModel
        // with the same name, and a build whose class-descriptor offset moved
        // can still read the name container. Without the fallback a single
        // broken field made IsReady permanently false — attach, then nothing,
        // for every feature at once.
        var dm = new RbxInstance(_dataModel, _reader, Offsets);
        DataModelClass = dm.ClassName;
        _workspace = (dm.FindFirstChildByClass("Workspace") ?? dm.FindFirstChild("Workspace"))?.Address
                     ?? _workspace;
        _players = (dm.FindFirstChildByClass("Players") ?? dm.FindFirstChild("Players"))?.Address
                   ?? _players;
        _lighting = (dm.FindFirstChildByClass("Lighting") ?? dm.FindFirstChild("Lighting"))?.Address
                    ?? 0;

        _localPlayer = _players != 0
            ? _reader.ReadInt64(_players + Offsets.PlayerLocalPlayer)
            : 0;

        ResolveViewMatrixOffset();

        return IsReady;
    }

    // The view-projection matrix offset is resolved per VisualEngine, not
    // trusted from the table: a table can name the plain view matrix (w row
    // [0,0,0,1]) instead of the view-projection matrix, and then every box is
    // thousands of pixels wide and the aimbot finds no target.
    private long _viewMatrixOffset;
    private long _viewMatrixResolvedFor = -1;

    private long ResolveViewMatrixOffset()
    {
        if (_visualEngine == 0)
            return 0;
        if (_viewMatrixResolvedFor == _visualEngine && _viewMatrixOffset > 0)
            return _viewMatrixOffset;

        // Before the client has a camera frame and a viewport, the geometric
        // test below cannot tell a view-projection matrix from any other
        // finite matrix with a perspective row. Locking the first such match
        // (or the table's offset) at that moment is how ESP ended up drawing
        // 4776-pixel boxes right after a join. Return no matrix for this tick
        // and resolve again once the camera is readable.
        if (!CameraFrameReady(out _, out _, out _, out _))
            return 0;

        long known = Offsets.VisualEngineViewMatrix;
        if (known > 0 && LooksLikeViewProjection(_visualEngine + known))
        {
            _viewMatrixOffset = known;
            _viewMatrixResolvedFor = _visualEngine;
            return _viewMatrixOffset;
        }

        for (long off = 0; off <= 16384; off += 4)
        {
            if (off == known)
                continue;
            if (LooksLikeViewProjection(_visualEngine + off))
            {
                _viewMatrixOffset = off;
                _viewMatrixResolvedFor = _visualEngine;
                return _viewMatrixOffset;
            }
        }

        _viewMatrixOffset = known;
        _viewMatrixResolvedFor = _visualEngine;
        return _viewMatrixOffset;
    }

    /// <summary>
    /// The camera, its rotation and position, and a real viewport are all
    /// readable. Only then can "does this matrix project the camera's forward
    /// axis to the centre" mean anything.
    /// </summary>
    private bool CameraFrameReady(out long camera, out Mat3 rotation,
        out Vec3 position, out Vec2 viewport)
    {
        camera = CameraAddress;
        rotation = default;
        position = default;
        viewport = Viewport;
        if (camera == 0 || Offsets.CameraRotation <= 0 || Offsets.CameraPosition <= 0)
            return false;
        if (viewport.X <= 1f || viewport.Y <= 1f)
            return false;
        if (!IsRotationMatrix(camera + Offsets.CameraRotation, out rotation))
            return false;
        position = ProcessGameReader.ReadVec3(_reader, camera + Offsets.CameraPosition);
        return position.IsFinite && !position.IsZero;
    }

    private bool LooksLikeViewProjection(long matrixAddress)
    {
        var m = ProcessGameReader.ReadMat4(_reader, matrixAddress);
        if (!m.IsFinite)
            return false;

        // A real view-projection matrix has a perspective row: w changes with
        // depth. The plain view matrix has [0,0,0,1] there, so w is always 1.
        if (MathF.Abs(m.M30) + MathF.Abs(m.M31) + MathF.Abs(m.M32) < 0.01f)
            return false;

        if (!CameraFrameReady(out _, out var rotation, out var pos, out var viewport))
            return false;

        var basis = rotation.ToRowMajor();
        var fwd = new Vec3(-basis[2], -basis[5], -basis[8]);
        var right = new Vec3(basis[0], basis[3], basis[6]);
        var up = new Vec3(basis[1], basis[4], basis[7]);
        Vec3 Add(Vec3 a, Vec3 d, float k) => new(a.X + d.X * k, a.Y + d.Y * k, a.Z + d.Z * k);

        var centre = new Vec2(viewport.X * 0.5f, viewport.Y * 0.5f);
        float tolerance = MathF.Min(viewport.X, viewport.Y) * 0.08f + 2f;
        var ahead = Add(pos, fwd, 20f);
        if (!GameMath.WorldToScreen(m, viewport, ahead, Vec2.Zero, out var c) ||
            (c - centre).Length > tolerance)
            return false;
        if (!GameMath.WorldToScreen(m, viewport, Add(pos, fwd, 40f), Vec2.Zero, out var c2) ||
            (c2 - centre).Length > tolerance)
            return false;
        if (GameMath.WorldToScreen(m, viewport, Add(pos, fwd, -20f), Vec2.Zero, out _))
            return false;
        if (!GameMath.WorldToScreen(m, viewport, Add(ahead, right, 5f), Vec2.Zero, out var rp) ||
            !GameMath.WorldToScreen(m, viewport, Add(ahead, up, 5f), Vec2.Zero, out var upS))
            return false;

        float rightPx = rp.X - c.X;
        float upPx = c.Y - upS.Y;
        return rightPx > 40f && rightPx < viewport.X * 0.9f &&
               upPx > 40f && upPx < viewport.Y * 0.9f;
    }

    /// <summary>
    /// Find the VisualEngine — the struct that carries the view matrix and the
    /// viewport size the ESP projects through.
    ///
    /// THE DUMP'S NAME LIES A LITTLE. `VisualEngine.Pointer` is a module-
    /// relative ADDRESS of the struct in the module's data section, not a
    /// pointer to read: reading it yields the object's first field (a vtable
    /// pointer), and every offset after that lands in unrelated heap memory.
    /// That failure is silent — the floats are still "finite" — so both forms
    /// are scored and the one that actually looks like a viewport and a matrix
    /// wins. If neither does, the ESP and aim are switched off for the tick
    /// instead of projecting through noise.
    /// </summary>
    private long ResolveVisualEngine(long moduleBase)
    {
        long inlineAddress = moduleBase + Offsets.VisualEnginePointer;
        long pointerAddress = _reader.ReadInt64(inlineAddress);

        int inlineScore = ScoreVisualEngine(inlineAddress);
        int pointerScore = ScoreVisualEngine(pointerAddress);

        // TWO ENGINES, ONE OF THEM THE APP. A scored address is not enough: the
        // desktop app and a joined game each have a VisualEngine, and the app's
        // renders an empty Workspace. The one whose DataModel owns a populated
        // Workspace is the game, so that wins before score does.
        long inlineModel = inlineScore >= VisualEngineMinScore
            ? EngineDataModel(inlineAddress)
            : 0;
        long pointerModel = pointerScore >= VisualEngineMinScore
            ? EngineDataModel(pointerAddress)
            : 0;

        int inlineChildren = WorkspaceChildren(inlineModel);
        int pointerChildren = WorkspaceChildren(pointerModel);

        bool inlineIsGame = inlineChildren >= GameWorkspaceChildren;
        bool pointerIsGame = pointerChildren >= GameWorkspaceChildren;

        bool takeInline = inlineScore < VisualEngineMinScore
            ? false
            : pointerScore < VisualEngineMinScore ||
              (inlineIsGame == pointerIsGame ? inlineScore >= pointerScore : inlineIsGame);

        long chosen = takeInline ? inlineAddress : pointerAddress;
        int best = takeInline ? inlineScore : pointerScore;
        int children = takeInline ? inlineChildren : pointerChildren;

        LastVisualEngineNote =
            $"ve inline 0x{inlineAddress:X} score {inlineScore} ws={inlineChildren}, " +
            $"deref 0x{pointerAddress:X} score {pointerScore} ws={pointerChildren} " +
            $"-> 0x{chosen:X} (ws {children})";

        return best >= VisualEngineMinScore ? chosen : 0;
    }

    /// <summary>A Workspace holding a real map has parts; the app shell's holds
    /// a camera, terrain and a debug value.</summary>
    private const int GameWorkspaceChildren = 8;

    /// <summary>The DataModel the engine behind this VisualEngine is running.
    /// Null when the link is missing or does not land on a DataModel.</summary>
    private long EngineDataModel(long visualEngine)
    {
        long link = Offsets.VisualEngineFakeDataModel;
        if (visualEngine is <= 0 or > 0x7FFF_FFFF_FFFF || link <= 0)
            return 0;

        long fake = _reader.ReadInt64(visualEngine + link);
        if (fake is <= 0x10000 or > 0x7FFF_FFFF_FFFF)
            return 0;

        long model = _reader.ReadInt64(fake + Offsets.RealDataModel);
        if (model is <= 0x10000 or > 0x7FFF_FFFF_FFFF)
            return 0;

        return string.Equals(new RbxInstance(model, _reader, Offsets).ClassName,
            "DataModel", StringComparison.Ordinal)
            ? model
            : 0;
    }

    private int WorkspaceChildren(long dataModel)
    {
        if (dataModel == 0)
            return -1;

        var dm = new RbxInstance(dataModel, _reader, Offsets);
        var workspace = dm.FindFirstChildByClass("Workspace") ?? dm.FindFirstChild("Workspace");
        return workspace?.GetChildren().Count ?? -1;
    }

    /// <summary>What a believable VisualEngine looks like: a real screen size,
    /// a finite matrix, mostly non-zero, with a sane projection term.</summary>
    private const int VisualEngineMinScore = 15;

    private int ScoreVisualEngine(long address)
    {
        if (address <= 0x10000 || address > 0x7FFF_FFFF_FFFF)
            return -1;

        var dims = ProcessGameReader.ReadVec3(_reader, address + Offsets.VisualEngineDimensions);
        var view = ProcessGameReader.ReadMat4(_reader, address + Offsets.VisualEngineViewMatrix);

        int score = 0;

        if (dims.X is > 200 and < 10000 && dims.Y is > 200 and < 10000)
            score += 10;

        if (view.IsFinite)
            score += 5;

        var rows = view.ToRowMajor();
        if (rows.Count(v => v != 0f) >= 8)
            score += 3;

        if (MathF.Abs(view.M33) <= 1.01f)
            score += 2;

        return score;
    }

    /// <summary>Last visual-engine decision, for the log when something is wrong.</summary>
    public string LastVisualEngineNote { get; private set; } = "";

    /// <summary>One line describing what resolved, for the attach log.</summary>
    public string DescribeResolution()
    {
        var viewport = Viewport;
        string name = _dataModel == 0 ? "" : new RbxInstance(_dataModel, _reader, Offsets).Name;
        return $"dm=0x{_dataModel:X} ('{name}') ws=0x{_workspace:X} players=0x{_players:X} " +
               $"local=0x{_localPlayer:X} ve=0x{_visualEngine:X} " +
               $"viewport={viewport.X:0}x{viewport.Y:0}";
    }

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

    // ------------------------------------------------------------- players

    /// <summary>
    /// Every other player's character, as read this tick.
    ///
    /// Two costs are separated here:
    ///
    ///  * STRUCTURE — the tree walk that finds the humanoid and every part's
    ///    primitive — is cached per Player and redone only when the character
    ///    model pointer changes (respawn). Walking it 250 times a second would
    ///    burn a core for the same answer.
    ///  * POSITIONS change every frame. They are re-read from the cached
    ///    primitives; caching them too was a real bug — boxes and aim froze at
    ///    wherever the player stood when first seen.
    ///
    /// The whole read is throttled to ~66 Hz. That is smooth for boxes and far
    /// more than the camera write needs, and it keeps the read count bounded no
    /// matter how fast the worker ticks.
    /// </summary>
    public List<PlayerSnapshot> ReadPlayers()
    {
        if (_players == 0)
            return [];

        var now = DateTime.UtcNow;
        if (_lastPlayers.Count > 0 && now - _lastPlayerRead < PlayerReadInterval)
            return _lastPlayers;
        _lastPlayerRead = now;

        var result = new List<PlayerSnapshot>();
        int children = 0, playerObjects = 0, withModel = 0;

        foreach (var player in new RbxInstance(_players, _reader, Offsets).GetChildren())
        {
            children++;

            // Players is a container of Players; a class read that failed says
            // "Unknown" and must not throw the player away (the reference does
            // not check the class here at all).
            string className = player.ClassName;
            if (className is not ("Player" or "Unknown"))
                continue;

            playerObjects++;

            long address = player.Address;
            long model = _reader.ReadInt64(address + Offsets.PlayerModelInstance);
            if (model is <= 0 or >= 0x7FFF_FFFF_FFFF)
                model = FindCharacterModel(address);
            if (model == 0)
            {
                // Dead or still loading. The character's primitives are gone,
                // so its cache entry must go too: keeping it was how the ESP
                // painted a corpse at the place it died.
                _characters.Remove(address);
                continue;
            }

            withModel++;

            if (!_characters.TryGetValue(address, out var cached) || cached.ModelAddress != model)
            {
                cached = BuildCharacter(address, model);

                // ONLY a complete character is cached. A model is replicated a
                // frame or two before its Humanoid and parts exist, and caching
                // that empty result (keyed by the model pointer, which then
                // never changes) made the player invisible for the whole life
                // of that character.
                if (cached.Snapshot is not null)
                    _characters[address] = cached;
            }
            else if (cached.Snapshot is { } previous)
            {
                // Positions are re-read from cached primitives. When a respawn
                // swaps the Humanoid or frees the parts without changing the
                // model pointer, those reads return the last living values —
                // the box that never updates. A null here means "the cache is
                // no longer describing a character", so rebuild it.
                var refreshed = RefreshPositions(previous);
                if (refreshed is null)
                {
                    cached = BuildCharacter(address, model);
                    if (cached.Snapshot is not null)
                        _characters[address] = cached;
                }
                else
                {
                    cached.Snapshot = refreshed;
                }
            }

            // A dead character stays readable for a few frames and its model is
            // still parented while it ragdolls. Health is the liveness signal:
            // without it the ESP and the aim both kept the corpse.
            if (cached.Snapshot is { } snapshot && snapshot.Health > 0f)
                result.Add(snapshot);
        }

        // Prune characters of players who left; without this the dictionary
        // grows for the life of the session.
        if (_characters.Count > result.Count + 8)
        {
            var live = result.Select(p => p.Address).ToHashSet();
            foreach (long key in _characters.Keys.Where(k => !live.Contains(k)).ToList())
                _characters.Remove(key);
        }

        ResolveLocalPlayer(result);

        _lastPlayers = result;
        LastPlayerCount = result.Count;
        LastPlayersNote = $"{children} children, {playerObjects} Player(s), " +
                          $"{withModel} with a model, {result.Count} read";
        return result;
    }

    /// <summary>
    /// Which of the read characters is the local player, and where its head is.
    ///
    /// <c>Player.LocalPlayer</c> is the fast answer and the one already known
    /// from Refresh, but it is read once per root refresh and it named the
    /// desktop app's player while only that DataModel was resolved — after the
    /// join swapped the DataModel it stayed a pointer into the app's Players,
    /// matched nothing, and "self head none" was the result. The ESP then drew
    /// a box around you and the aimbot was allowed to pick you.
    ///
    /// The camera names its subject, and that subject belongs to the local
    /// character: finding the read Humanoid equal to it identifies you without
    /// depending on a stale pointer. Either way the answer is cached back into
    /// <see cref="_localPlayer"/>, so the aimbot's self-skip is correct too.
    /// </summary>
    private void ResolveLocalPlayer(List<PlayerSnapshot> players)
    {
        PlayerSnapshot? local = null;

        if (_localPlayer != 0)
        {
            foreach (var player in players)
            {
                if (player.Address != _localPlayer)
                    continue;
                local = player;
                break;
            }
        }

        if (local is null)
        {
            long subject = CameraSubjectAddress;
            if (subject != 0)
            {
                foreach (var player in players)
                {
                    if (player.HumanoidAddress != subject &&
                        player.RootPrimitive != subject &&
                        !player.Parts.Any(part => part.Primitive == subject))
                        continue;

                    local = player;
                    _localPlayer = player.Address;
                    break;
                }
            }
        }

        HasLocalPlayer = local is not null;
        LocalHumanoidAddress = local?.HumanoidAddress ?? 0;
        LocalHeadPosition = local is null
            ? Vec3.Zero
            : local.Part("Head")?.Position ?? (local.Root.IsZero ? Vec3.Zero : local.Root);
    }

    /// <summary>Whether the last read pass found the local player's character.
    /// The ESP skips you, so without this "alone in the server" and "you were
    /// never found, so you are drawn like an enemy" look the same.</summary>
    public bool HasLocalPlayer { get; private set; }

    /// <summary>The local character's Humanoid, or 0. The ESP already resolves
    /// the local head; the movement writes need the Humanoid, which is the same
    /// object's owner.</summary>
    public long LocalHumanoidAddress { get; private set; }

    /// <summary>What the camera is looking at: a Humanoid for a character,
    /// or a part. This is the local player identification that does not depend
    /// on a pointer read at join time.</summary>
    private long CameraSubjectAddress
    {
        get
        {
            long camera = CameraAddress;
            if (camera == 0 || Offsets.CameraCameraSubject <= 0)
                return 0;

            long subject = _reader.ReadInt64(camera + Offsets.CameraCameraSubject);
            return subject is > 0 and < 0x7FFF_FFFF_FFFF ? subject : 0;
        }
    }

    /// <summary>
    /// The character Model child of a Player, for builds where
    /// <c>Player.ModelInstance</c> does not point at it any more.
    ///
    /// A player's children include PlayerScripts/PlayerGui/Backpack and the
    /// character; the character is the only Model that owns a Humanoid. This is
    /// the reference's own object-graph question asked one level differently, and
    /// it costs a handful of reads only while the offset yields nothing.
    /// </summary>
    private long FindCharacterModel(long playerAddress)
    {
        foreach (var child in new RbxInstance(playerAddress, _reader, Offsets).GetChildren())
        {
            if (!string.Equals(child.ClassName, "Model", StringComparison.Ordinal))
                continue;

            if (child.FindFirstChildByClass("Humanoid") is not null)
                return child.Address;
        }

        return 0;
    }

    /// <summary>Re-read the moving values of a cached character. The part
    /// primitives, the humanoid and the rig shape are reused.</summary>
    private PlayerSnapshot? RefreshPositions(PlayerSnapshot previous)
    {
        float health = _reader.ReadFloat(previous.HumanoidAddress + Offsets.HumanoidHealth);
        float maxHealth = _reader.ReadFloat(previous.HumanoidAddress + Offsets.HumanoidMaxHealth);

        // The Humanoid is the anchor of the cache. When it is gone the number
        // is not a health any more, and nothing read from the cached parts can
        // be trusted — the caller rebuilds instead of reusing this.
        if (!float.IsFinite(health) || !float.IsFinite(maxHealth) || maxHealth <= 0f)
            return null;

        var parts = new List<PartInfo>(previous.Parts.Count);
        Vec3 root = Vec3.Zero;
        long rootPrimitive = previous.RootPrimitive;

        foreach (var part in previous.Parts)
        {
            var position = ProcessGameReader.ReadVec3(_reader,
                part.Primitive + Offsets.PrimitivePosition);
            var velocity = ProcessGameReader.ReadVec3(_reader,
                part.Primitive + Offsets.PrimitiveVelocity);

            parts.Add(part with { Position = position, Velocity = velocity });

            if (string.Equals(part.Name, "HumanoidRootPart", StringComparison.Ordinal))
            {
                root = position;
                rootPrimitive = part.Primitive;
            }
        }

        if (root.IsZero)
        {
            var head = parts.FirstOrDefault(p => p.Name == "Head" && !p.Position.IsZero)
                       ?? parts.FirstOrDefault(p => !p.Position.IsZero);
            if (head is not null)
            {
                root = head.Position;
                rootPrimitive = head.Primitive;
            }
        }

        // Every part read zero. That is not a character standing at the origin,
        // it is freed primitives behind a still-valid model pointer.
        if (root.IsZero)
            return null;

        return new PlayerSnapshot
        {
            Address = previous.Address,
            Name = previous.Name,
            ModelAddress = previous.ModelAddress,
            HumanoidAddress = previous.HumanoidAddress,
            RootPrimitive = rootPrimitive,
            Root = root,
            Health = health,
            MaxHealth = maxHealth <= 0 ? previous.MaxHealth : maxHealth,
            IsR15 = previous.IsR15,
            Parts = parts,
        };
    }

    private sealed class CachedCharacter
    {
        public long ModelAddress { get; init; }
        public PlayerSnapshot? Snapshot { get; set; }
    }

    private CachedCharacter BuildCharacter(long playerAddress, long model)
    {
        var cache = new CachedCharacter { ModelAddress = model };

        var modelInstance = new RbxInstance(model, _reader, Offsets);
        var humanoid = modelInstance.FindFirstChildByClass("Humanoid")
                       ?? modelInstance.FindFirstChild("Humanoid");
        if (humanoid is null)
            return cache;                             // still loading

        long humanoidAddress = humanoid.Value.Address;
        float health = _reader.ReadFloat(humanoidAddress + Offsets.HumanoidHealth);
        float maxHealth = _reader.ReadFloat(humanoidAddress + Offsets.HumanoidMaxHealth);

        long rootPrimitive = 0;
        Vec3 root = Vec3.Zero;

        long hrpAddress = _reader.ReadInt64(humanoidAddress + Offsets.HumanoidRootPart);
        if (hrpAddress is > 0 and < 0x7FFF_FFFF_FFFF)
        {
            var hrp = new RbxInstance(hrpAddress, _reader, Offsets);
            rootPrimitive = hrp.Primitive;
            root = hrp.Position;
        }

        // Breadth-first over the character, capped: a rig is well under 100
        // nodes, and an uncapped walk on a corrupt pointer would not terminate.
        // ONLY the named parts of a rig are geometry. A character subtree also
        // holds non-BaseParts (scripts value objects, attachments, animation
        // controllers), and reading `Primitive` out of those lands on an
        // unrelated field that can look like a heap pointer — which produced
        // bogus parts at garbage positions, poisoned the ESP box bounds and
        // distorted "nearest part" aiming. The reference enumerates the rig's
        // named parts for exactly this reason.
        var parts = new List<PartInfo>(32);
        var queue = new Queue<RbxInstance>();
        var found = new HashSet<string>(StringComparer.Ordinal);
        queue.Enqueue(modelInstance);

        int visited = 0;
        while (queue.Count > 0 && visited < 512)
        {
            var node = queue.Dequeue();
            visited++;

            foreach (var child in node.GetChildren())
            {
                queue.Enqueue(child);

                long primitive = child.Primitive;
                if (primitive == 0)
                    continue;

                string name = child.Name;
                if (!RigParts.Contains(name) || !found.Add(name))
                    continue;

                parts.Add(new PartInfo(
                    name,
                    child.Address,
                    primitive,
                    ProcessGameReader.ReadVec3(_reader, primitive + Offsets.PrimitivePosition),
                    ProcessGameReader.ReadVec3(_reader, primitive + Offsets.PrimitiveSize),
                    ProcessGameReader.ReadVec3(_reader, primitive + Offsets.PrimitiveVelocity)));
            }
        }

        if (root.IsZero)
        {
            var head = parts.FirstOrDefault(p => p.Name == "Head" && !p.Position.IsZero)
                       ?? parts.FirstOrDefault(p => !p.Position.IsZero);
            if (head is not null)
            {
                root = head.Position;
                rootPrimitive = head.Primitive;
            }
        }

        string playerName = new RbxInstance(playerAddress, _reader, Offsets).Name;

        cache.Snapshot = new PlayerSnapshot
        {
            Address = playerAddress,
            Name = playerName,
            ModelAddress = model,
            HumanoidAddress = humanoidAddress,
            RootPrimitive = rootPrimitive,
            Root = root,
            Health = health,
            MaxHealth = maxHealth <= 0 ? 100f : maxHealth,
            IsR15 = parts.Any(p => p.Name == "UpperTorso"),
            Parts = parts,
        };

        return cache;
    }

    // ------------------------------------------------------------- aimbot

    /// <summary>
    /// Pick a target and return it, or null. <paramref name="cursor"/> is in
    /// the same pixel space as the projection, i.e. client-relative.
    /// </summary>
    public AimTarget? PickTarget(AimOptions options, Vec2 cursor)
    {
        var view = ViewMatrix;
        var viewport = Viewport;

        // Read first so LastPlayerCount/LastPlayersNote are populated even when
        // the viewport is broken — the aim diagnostic then says whether there
        // were no players or no view.
        var players = ReadPlayers();
        if (viewport.X <= 1f || viewport.Y <= 1f || !view.IsFinite)
            return null;
        if (players.Count == 0)
            return null;

        return AimRules.PickBest(players, options, cursor,
            world => GameMath.WorldToScreen(view, viewport, world, Vec2.Zero, out var s) ? s : null,
            _localPlayer);
    }

    /// <summary>
    /// Re-read a locked target, or null when it is gone.
    ///
    /// THE BUG THIS FIXES. A lock used to keep the <see cref="AimTarget"/> it
    /// picked, whose <see cref="AimTarget.World"/> is a snapshot of where the
    /// part was at that instant. Every later tick aimed at that frozen point:
    /// a moving player walked out of it, and after a kill the aim kept turning
    /// to the exact spot the body died on, forever. The bone (and the player)
    /// are re-read here, the way the ESP re-reads positions every pass, and a
    /// dead or unreachable target is dropped so the caller can pick again.
    /// </summary>
    public AimTarget? RefreshTarget(AimTarget target, AimOptions options, Vec2 cursor)
    {
        if (target.Primitive <= 0)
            return null;

        PlayerSnapshot? owner = null;
        foreach (var player in ReadPlayers())
        {
            bool match = target.Player != 0
                ? player.Address == target.Player
                : string.Equals(player.Name, target.PlayerName, StringComparison.Ordinal);

            if (!match)
                continue;

            owner = player;
            break;
        }

        // Absent from the read pass, or dead: the lock is over. ReadPlayers
        // already drops health <= 0, so being absent covers both.
        if (owner is null)
            return null;

        Vec3 position = ProcessGameReader.ReadVec3(_reader,
            target.Primitive + Offsets.PrimitivePosition);
        if (position.IsZero || !position.IsFinite)
            return null;

        if (options.Prediction)
        {
            var velocity = ProcessGameReader.ReadVec3(_reader,
                target.Primitive + Offsets.PrimitiveVelocity);
            position = GameMath.Predict(position, velocity, options.PredictionFactor);
        }

        // Keep the screen point current too: it is what the log reports, and it
        // is the only way to tell "the aim moved" from "the target moved".
        Vec2 screen = target.Screen;
        float distance = target.ScreenDistance;
        var view = ViewMatrix;
        var viewport = Viewport;
        if (GameMath.WorldToScreen(view, viewport, position, Vec2.Zero, out var projected))
        {
            screen = projected;
            distance = (projected - cursor).Length;
        }

        return target with { World = position, Screen = screen, ScreenDistance = distance };
    }

    /// <summary>
    /// Aim at a world point, optionally smoothing from where the camera already
    /// looks. Returns false when there is no camera to write.
    /// </summary>
    public bool AimAt(Vec3 target, float smoothing, float deltaSeconds)
    {
        Vec3 cameraPosition = CameraPosition;
        if (cameraPosition.IsZero || !cameraPosition.IsFinite || !target.IsFinite)
            return false;

        var desired = GameMath.LookAngles(cameraPosition, target);
        if (!float.IsFinite(desired.Yaw) || !float.IsFinite(desired.Pitch))
            return false;

        var angles = GameMath.Smooth(GameMath.MatrixAngles(CameraRotation),
            desired, smoothing, deltaSeconds);

        return WriteCameraRotation(GameMath.AnglesToMatrix(angles.Yaw, angles.Pitch));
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

    // ---------------------------------------------------------- movement

    // The pre-write values live with the Humanoid they came from: a respawn
    // gives you a new one with the game's own numbers already in it, and putting
    // the old character's speed back into the new one would be a bug of its own.
    private long _movementCachedFor;
    private float _originalWalkSpeed;
    private float _originalJumpPower;
    private long _walkCheckOffset;
    private long _jumpCheckOffset;

    /// <summary>Which mirror fields were resolved for the current character, for
    /// the log. "no mirror" is the line that explains a kick.</summary>
    public string MovementNote { get; private set; } = "";

    /// <summary>The speed the client is actually using right now, for the log:
    /// a game script that overwrites WalkSpeed every frame shows up here as the
    /// game's number instead of ours.</summary>
    public float CurrentWalkSpeed => LocalHumanoid() == 0
        ? 0f
        : _reader.ReadFloat(LocalHumanoid() + Offsets.HumanoidWalkSpeed);

    public float CurrentJumpPower => LocalHumanoid() == 0
        ? 0f
        : _reader.ReadFloat(LocalHumanoid() + Offsets.HumanoidJumpPower);

    /// <summary>
    /// The local Humanoid, resolved on demand when the ESP/aim read pass has
    /// not run. With only Walk speed, Jump or Noclip enabled that pass never
    /// ran, so the cached address was 0 and every write quietly did nothing.
    /// </summary>
    private long LocalHumanoid()
    {
        // The cached address can outlive the character (respawn, teleport): the
        // old code trusted it blindly, so every write went to a dead Humanoid
        // and movement worked "sometimes". Verify the class before using it,
        // and prefer the camera's subject, which always names the live Humanoid.
        if (LocalHumanoidAddress != 0 && IsHumanoid(LocalHumanoidAddress))
            return LocalHumanoidAddress;

        long subject = CameraSubjectAddress;
        if (subject != 0 && IsHumanoid(subject))
            return subject;

        long local = _localPlayer;
        if (local == 0)
            return 0;

        long model = _reader.ReadInt64(local + Offsets.PlayerModelInstance);
        if (model is <= 0 or > 0x7FFF_FFFF_FFFF)
            model = FindCharacterModel(local);
        if (model is <= 0 or > 0x7FFF_FFFF_FFFF)
            return 0;

        var instance = new RbxInstance(model, _reader, Offsets);
        var humanoid = instance.FindFirstChildByClass("Humanoid")
                       ?? instance.FindFirstChild("Humanoid");
        return humanoid?.Address ?? 0;
    }

    private bool IsHumanoid(long address) =>
        address is > 0 and < 0x7FFF_FFFF_FFFF &&
        string.Equals(new RbxInstance(address, _reader, Offsets).ClassName,
            "Humanoid", StringComparison.Ordinal);

    public bool TrySetWalkSpeed(float studsPerSecond)
    {
        long humanoid = LocalHumanoid();
        if (humanoid == 0 || Offsets.HumanoidWalkSpeed <= 0)
            return false;

        CacheMovement(humanoid);
        float value = Math.Clamp(studsPerSecond, 8f, 64f);

        bool ok = ProcessGameReader.WriteFloat(_reader,
            humanoid + Offsets.HumanoidWalkSpeed, value);

        // BOTH COPIES OR NONE. The client compares its own copy against
        // WalkSpeed and kicks when they disagree; writing only the first is the
        // bug that produced "unexpected client behaviour" on join.
        if (_walkCheckOffset > 0)
            ok &= ProcessGameReader.WriteFloat(_reader, humanoid + _walkCheckOffset, value);

        return ok;
    }

    public bool RestoreWalkSpeed()
    {
        long humanoid = LocalHumanoid();
        bool sameCharacter = humanoid != 0 && _movementCachedFor == humanoid;

        if (!sameCharacter)
        {
            _movementCachedFor = 0;
            return false;
        }

        bool ok = float.IsFinite(_originalWalkSpeed) && _originalWalkSpeed > 0f &&
                  ProcessGameReader.WriteFloat(_reader,
                      humanoid + Offsets.HumanoidWalkSpeed, _originalWalkSpeed);

        if (_walkCheckOffset > 0)
            ok &= ProcessGameReader.WriteFloat(_reader,
                humanoid + _walkCheckOffset, _originalWalkSpeed);

        return ok;
    }

    // ---- noclip -------------------------------------------------------

    /// <summary>The CanCollide byte each part had before noclip touched it,
    /// keyed by field address, so switching noclip off restores the game's
    /// own value instead of assuming every part collides.</summary>
    private readonly Dictionary<long, byte> _originalCollide = new();

    /// <summary>Whether the loaded table can find Primitive.Flags.</summary>
    public bool CanNoClip => Offsets.PrimitiveFlags > 0;

    /// <summary>
    /// Clear the CanCollide bit in every part's Primitive.Flags byte. On, the
    /// parts stop colliding and you walk through walls; off, each part gets the
    /// byte it had before.
    ///
    /// THIS IS THE FIX FOR "noclip does nothing". The first version looked for a
    /// "BasePart.CanCollide" OFFSET, which no dump carries: CanCollide is one bit
    /// of Primitive.Flags, and the dump spells it "PrimitiveFlags.CanCollide"
    /// with the value 8. Reading that number as an offset put the write 8 bytes
    /// into the part and nothing happened.
    /// </summary>
    public bool TrySetNoClip(bool enabled)
    {
        long flagsOffset = Offsets.PrimitiveFlags;
        if (flagsOffset <= 0)
            return false;

        byte bit = Offsets.PrimitiveCanCollideBit;

        // Do not depend on the ESP/aim read pass: when ONLY noclip is switched
        // on, ReadPlayers never runs, _lastPlayers is empty, and noclip stood
        // at "no local character parts" forever. The character is reachable
        // straight from the local Player, so resolve it here when the cache
        // has nothing.
        var parts = LocalCharacterPrimitives();
        if (parts.Count == 0)
            return false;

        bool wrote = false;
        foreach (var (_, primitive) in parts)
        {
            if (primitive == 0)
                continue;

            long field = primitive + flagsOffset;
            if (!_originalCollide.TryGetValue(field, out byte original))
            {
                var buffer = new byte[1];
                if (!_reader.ReadBytes(field, buffer, 1))
                    continue;
                original = buffer[0];
                _originalCollide[field] = original;
            }

            byte value = enabled ? (byte)(original & ~bit) : original;
            if (!_reader.WriteBytes(field, [value]))
                continue;

            // Read back: a write that did not land (or a wrong flags offset)
            // must not be reported as "noclip on".
            var check = new byte[1];
            if (_reader.ReadBytes(field, check, 1) && check[0] == value)
                wrote = true;
        }

        // Drop saved bytes for parts that no longer exist (respawns), so the
        // dictionary does not grow for the life of the session.
        if (enabled && _originalCollide.Count > parts.Count * 2)
        {
            var live = parts.Select(p => p.Primitive + flagsOffset).ToHashSet();
            foreach (long key in _originalCollide.Keys.Where(k => !live.Contains(k)).ToList())
                _originalCollide.Remove(key);
        }

        return wrote;
    }

    /// <summary>
    /// The local character's part primitives, from the ESP cache when it has
    /// them and straight from the object tree otherwise (so noclip works with
    /// every other Unfair feature off).
    /// </summary>
    private List<(string Name, long Primitive)> LocalCharacterPrimitives()
    {
        var list = new List<(string Name, long Primitive)>();

        foreach (var player in _lastPlayers)
        {
            if (player.Address != _localPlayer)
                continue;

            foreach (var part in player.Parts)
            {
                if (part.Primitive != 0)
                    list.Add((part.Name, part.Primitive));
            }
            if (list.Count > 0)
                return list;
        }

        long local = _localPlayer;
        long model = 0;
        if (local != 0)
        {
            model = _reader.ReadInt64(local + Offsets.PlayerModelInstance);
            if (model is <= 0 or > 0x7FFF_FFFF_FFFF)
                model = FindCharacterModel(local);
        }

        // _localPlayer can be stale/zero while the camera already names the
        // local Humanoid. Find the Player whose character owns that Humanoid.
        if ((model is <= 0 or > 0x7FFF_FFFF_FFFF) && _players != 0)
        {
            long subject = CameraSubjectAddress;
            if (subject != 0)
            {
                foreach (var player in new RbxInstance(_players, _reader, Offsets).GetChildren())
                {
                    if (player.ClassName is not ("Player" or "Unknown"))
                        continue;
                    long candidate = _reader.ReadInt64(player.Address + Offsets.PlayerModelInstance);
                    if (candidate is <= 0 or > 0x7FFF_FFFF_FFFF)
                        candidate = FindCharacterModel(player.Address);
                    if (candidate is <= 0 or > 0x7FFF_FFFF_FFFF)
                        continue;
                    var h = new RbxInstance(candidate, _reader, Offsets)
                        .FindFirstChildByClass("Humanoid");
                    if (h?.Address == subject)
                    {
                        model = candidate;
                        break;
                    }
                }
            }
        }

        if (model is <= 0 or > 0x7FFF_FFFF_FFFF)
            return list;

        var queue = new Queue<RbxInstance>();
        queue.Enqueue(new RbxInstance(model, _reader, Offsets));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int visited = 0;
        while (queue.Count > 0 && visited < 512)
        {
            var node = queue.Dequeue();
            visited++;
            foreach (var child in node.GetChildren())
            {
                queue.Enqueue(child);
                long primitive = child.Primitive;
                if (primitive == 0)
                    continue;
                string name = child.Name;
                if (!RigParts.Contains(name) || !seen.Add(name))
                    continue;
                list.Add((name, primitive));
            }
        }

        return list;
    }

    public bool TrySetJumpPower(float power)
    {
        long humanoid = LocalHumanoid();
        if (humanoid == 0 || Offsets.HumanoidJumpPower <= 0)
            return false;

        CacheMovement(humanoid);
        float value = Math.Clamp(power, 40f, 120f);

        bool ok = ProcessGameReader.WriteFloat(_reader,
            humanoid + Offsets.HumanoidJumpPower, value);

        if (_jumpCheckOffset > 0)
            ok &= ProcessGameReader.WriteFloat(_reader, humanoid + _jumpCheckOffset, value);

        return ok;
    }

    public bool RestoreJumpPower()
    {
        long humanoid = LocalHumanoid();
        bool sameCharacter = humanoid != 0 && _movementCachedFor == humanoid;

        if (!sameCharacter)
        {
            _movementCachedFor = 0;
            return false;
        }

        bool ok = float.IsFinite(_originalJumpPower) && _originalJumpPower > 0f &&
                  ProcessGameReader.WriteFloat(_reader,
                      humanoid + Offsets.HumanoidJumpPower, _originalJumpPower);

        if (_jumpCheckOffset > 0)
            ok &= ProcessGameReader.WriteFloat(_reader,
                humanoid + _jumpCheckOffset, _originalJumpPower);

        return ok;
    }

    // ---- fly ----------------------------------------------------------

    /// <summary>Whether the loaded table can place the root part's position.</summary>
    public bool CanFly => Offsets.PrimitivePosition > 0;

    /// <summary>
    /// Move the local character's root part by <paramref name="direction"/> *
    /// <paramref name="speed"/> * <paramref name="dt"/> and zero its velocity.
    /// Called every worker tick while Fly is on, so the character hovers when
    /// no key is pressed and gravity never gets a frame to pull it down.
    /// </summary>
    public bool TryFly(Vec3 direction, float speed, float dt)
    {
        if (Offsets.PrimitivePosition <= 0 || !float.IsFinite(speed) || !float.IsFinite(dt) || dt <= 0f)
            return false;

        long primitive = LocalRootPrimitive();
        if (primitive == 0)
            return false;

        var position = ProcessGameReader.ReadVec3(_reader, primitive + Offsets.PrimitivePosition);
        if (!position.IsFinite || position.IsZero)
            return false;

        dt = Math.Clamp(dt, 0.001f, 0.05f);
        float length = MathF.Sqrt(direction.X * direction.X + direction.Y * direction.Y +
                                  direction.Z * direction.Z);
        if (length > 1f)
            direction = new Vec3(direction.X / length, direction.Y / length, direction.Z / length);

        var next = new Vec3(position.X + direction.X * speed * dt,
                            position.Y + direction.Y * speed * dt,
                            position.Z + direction.Z * speed * dt);

        bool ok = ProcessGameReader.WriteVec3(_reader, primitive + Offsets.PrimitivePosition, next);
        if (Offsets.PrimitiveVelocity > 0)
            ok &= ProcessGameReader.WriteVec3(_reader, primitive + Offsets.PrimitiveVelocity, Vec3.Zero);
        return ok;
    }

    private long LocalRootPrimitive()
    {
        foreach (var (name, primitive) in LocalCharacterPrimitives())
            if (name == "HumanoidRootPart" && primitive != 0)
                return primitive;

        long humanoid = LocalHumanoid();
        if (humanoid == 0 || Offsets.HumanoidRootPart <= 0)
            return 0;

        long part = _reader.ReadInt64(humanoid + Offsets.HumanoidRootPart);
        if (part is <= 0 or > 0x7FFF_FFFF_FFFF)
            return 0;

        return new RbxInstance(part, _reader, Offsets).Primitive;
    }

    private void CacheMovement(long humanoid)
    {
        if (_movementCachedFor == humanoid)
            return;

        _movementCachedFor = humanoid;
        _originalWalkSpeed = _reader.ReadFloat(humanoid + Offsets.HumanoidWalkSpeed);
        _originalJumpPower = _reader.ReadFloat(humanoid + Offsets.HumanoidJumpPower);

        // The walk-speed mirror is named by the dump; the jump one is not, so it
        // is looked for by value and only accepted when exactly one field holds
        // the same number. A guess here would write a new speed into an unrelated
        // field, which is worse than not writing it at all.
        // Trust the dump's walk mirror only when it actually holds the walk
        // speed; otherwise find the field by value like the jump mirror.
        _walkCheckOffset = 0;
        long tableWalkCheck = Offsets.HumanoidWalkSpeedCheck;
        if (tableWalkCheck > 0 &&
            MathF.Abs(_reader.ReadFloat(humanoid + tableWalkCheck) - _originalWalkSpeed) < 0.001f)
            _walkCheckOffset = tableWalkCheck;
        else if (float.IsFinite(_originalWalkSpeed) && _originalWalkSpeed > 0f)
            _walkCheckOffset = FindUniqueMirror(humanoid, _originalWalkSpeed,
                Offsets.HumanoidWalkSpeed);

        _jumpCheckOffset = FindUniqueMirror(humanoid, _originalJumpPower,
            Offsets.HumanoidJumpPower);

        MovementNote = $"walk speed mirror +{_walkCheckOffset}, " +
                       (_jumpCheckOffset > 0
                           ? $"jump mirror +{_jumpCheckOffset}"
                           : "no jump mirror found");
    }

    /// <summary>The one other field holding <paramref name="value"/>, or 0 when
    /// there is none or more than one — ambiguity is not evidence.</summary>
    private long FindUniqueMirror(long humanoid, float value, long primary)
    {
        if (!float.IsFinite(value) || value <= 0f)
            return 0;

        long found = 0;
        for (long offset = 0; offset <= 0x1000; offset += 4)
        {
            if (offset == primary)
                continue;

            float field = _reader.ReadFloat(humanoid + offset);
            if (MathF.Abs(field - value) > 0.001f)
                continue;

            if (found != 0)
                return 0;

            found = offset;
        }

        return found;
    }

    // -------------------------------------------------------- fullbright

    /// <summary>Whether the loaded table can address the Lighting fields this
    /// feature writes. No shipped fallback: a table without them reports
    /// unavailable instead of writing into a guessed offset.</summary>
    public bool CanFullbright =>
        Offsets.LightingBrightness > 0 &&
        Offsets.LightingAmbient > 0 &&
        Offsets.LightingOutdoorAmbient > 0 &&
        Offsets.LightingFogEnd > 0;

    private long LightingAddress()
    {
        if (_lighting != 0 && IsClass(_lighting, "Lighting"))
            return _lighting;
        if (_dataModel == 0)
            return 0;

        var dm = new RbxInstance(_dataModel, _reader, Offsets);
        var lighting = dm.FindFirstChildByClass("Lighting") ?? dm.FindFirstChild("Lighting");
        _lighting = lighting?.Address ?? 0;
        return _lighting;
    }

    private bool IsClass(long address, string className) =>
        address is > 0 and < 0x7FFF_FFFF_FFFF &&
        string.Equals(new RbxInstance(address, _reader, Offsets).ClassName,
            className, StringComparison.Ordinal);

    /// <summary>
    /// Fullbright: save the Lighting service's own brightness, ambient colours,
    /// fog end and shadow flag once, then write a bright, fogless, shadowless
    /// set. Off restores exactly what was saved. Returns false when the table
    /// lacks the Lighting fields or no Lighting service is readable.
    /// </summary>
    public bool TrySetFullbright(bool enabled)
    {
        if (!CanFullbright)
            return false;
        if (enabled && !IsGameDataModel)
            return false;

        long lighting = LightingAddress();
        if (lighting == 0)
            return false;

        if (!_fullbrightCached || _fullbrightCachedFor != lighting)
        {
            float brightness = _reader.ReadFloat(lighting + Offsets.LightingBrightness);
            var ambient = ProcessGameReader.ReadVec3(_reader, lighting + Offsets.LightingAmbient);
            var outdoor = ProcessGameReader.ReadVec3(_reader,
                lighting + Offsets.LightingOutdoorAmbient);
            float fogEnd = _reader.ReadFloat(lighting + Offsets.LightingFogEnd);

            if (!float.IsFinite(brightness) || !ambient.IsFinite ||
                !outdoor.IsFinite || !float.IsFinite(fogEnd))
                return false;

            _originalBrightness = brightness;
            _originalAmbient = ambient;
            _originalOutdoorAmbient = outdoor;
            _originalFogEnd = fogEnd;

            _originalFogStartCached = false;
            if (Offsets.LightingFogStart > 0)
            {
                float fogStart = _reader.ReadFloat(lighting + Offsets.LightingFogStart);
                if (float.IsFinite(fogStart))
                {
                    _originalFogStart = fogStart;
                    _originalFogStartCached = true;
                }
            }

            _originalColorShiftTopCached = CacheColor(lighting, Offsets.LightingColorShiftTop,
                out _originalColorShiftTop);
            _originalColorShiftBottomCached = CacheColor(lighting, Offsets.LightingColorShiftBottom,
                out _originalColorShiftBottom);
            _originalGradientTopCached = CacheColor(lighting, Offsets.LightingGradientTop,
                out _originalGradientTop);
            _originalGradientBottomCached = CacheColor(lighting, Offsets.LightingGradientBottom,
                out _originalGradientBottom);

            _originalGlobalShadowsCached = false;
            if (Offsets.LightingGlobalShadows > 0)
            {
                var buf = new byte[1];
                if (_reader.ReadBytes(lighting + Offsets.LightingGlobalShadows, buf, 1))
                {
                    _originalGlobalShadows = buf[0];
                    _originalGlobalShadowsCached = true;
                }
            }

            _fullbrightCachedFor = lighting;
            _fullbrightCached = true;
        }

        var white = new Vec3(1f, 1f, 1f);

        if (!enabled)
        {
            bool restored =
                ProcessGameReader.WriteFloat(_reader, lighting + Offsets.LightingBrightness,
                    _originalBrightness) &&
                ProcessGameReader.WriteVec3(_reader, lighting + Offsets.LightingAmbient,
                    _originalAmbient) &&
                ProcessGameReader.WriteVec3(_reader, lighting + Offsets.LightingOutdoorAmbient,
                    _originalOutdoorAmbient) &&
                ProcessGameReader.WriteFloat(_reader, lighting + Offsets.LightingFogEnd,
                    _originalFogEnd);

            if (_originalFogStartCached)
                restored &= ProcessGameReader.WriteFloat(_reader,
                    lighting + Offsets.LightingFogStart, _originalFogStart);
            if (_originalColorShiftTopCached)
                restored &= ProcessGameReader.WriteVec3(_reader,
                    lighting + Offsets.LightingColorShiftTop, _originalColorShiftTop);
            if (_originalColorShiftBottomCached)
                restored &= ProcessGameReader.WriteVec3(_reader,
                    lighting + Offsets.LightingColorShiftBottom, _originalColorShiftBottom);
            if (_originalGradientTopCached)
                restored &= ProcessGameReader.WriteVec3(_reader,
                    lighting + Offsets.LightingGradientTop, _originalGradientTop);
            if (_originalGradientBottomCached)
                restored &= ProcessGameReader.WriteVec3(_reader,
                    lighting + Offsets.LightingGradientBottom, _originalGradientBottom);
            if (_originalGlobalShadowsCached)
                restored &= _reader.WriteBytes(lighting + Offsets.LightingGlobalShadows,
                    [_originalGlobalShadows]);

            _fullbrightCached = false;
            _fullbrightCachedFor = 0;
            return restored;
        }

        // Brightness 10 and white ambient/colour-shift/gradient fields is what
        // the reference writes: ambient alone barely moves a place that has its
        // own sky or ambient tint, and the colour shifts tint every surface.
        // Fog start and end are pushed past any world distance, not just end.
        bool ok =
            ProcessGameReader.WriteFloat(_reader, lighting + Offsets.LightingBrightness, 10f) &&
            ProcessGameReader.WriteVec3(_reader, lighting + Offsets.LightingAmbient, white) &&
            ProcessGameReader.WriteVec3(_reader, lighting + Offsets.LightingOutdoorAmbient, white) &&
            ProcessGameReader.WriteFloat(_reader, lighting + Offsets.LightingFogEnd, 100000f);

        if (Offsets.LightingFogStart > 0)
            ok &= ProcessGameReader.WriteFloat(_reader, lighting + Offsets.LightingFogStart, 100000f);
        if (Offsets.LightingColorShiftTop > 0)
            ok &= ProcessGameReader.WriteVec3(_reader, lighting + Offsets.LightingColorShiftTop, white);
        if (Offsets.LightingColorShiftBottom > 0)
            ok &= ProcessGameReader.WriteVec3(_reader, lighting + Offsets.LightingColorShiftBottom, white);
        if (Offsets.LightingGradientTop > 0)
            ok &= ProcessGameReader.WriteVec3(_reader, lighting + Offsets.LightingGradientTop, white);
        if (Offsets.LightingGradientBottom > 0)
            ok &= ProcessGameReader.WriteVec3(_reader, lighting + Offsets.LightingGradientBottom, white);

        if (ok && _originalGlobalShadowsCached)
            ok &= _reader.WriteBytes(lighting + Offsets.LightingGlobalShadows, [0]);

        return ok;
    }

    private bool CacheColor(long lighting, long offset, out Vec3 value)
    {
        value = Vec3.Zero;
        if (offset <= 0)
            return false;
        var color = ProcessGameReader.ReadVec3(_reader, lighting + offset);
        if (!color.IsFinite)
            return false;
        value = color;
        return true;
    }

    // ---------------------------------------------------- hitbox expander

    /// <summary>Whether the loaded table can write Primitive.Size.</summary>
    public bool CanExpandHitbox => Offsets.PrimitiveSize > 0;

    /// <summary>
    /// Resize every other player's WHOLE RIG — every visible part (Head, torso,
    /// limbs) plus the root — by one factor so that the root's largest
    /// dimension becomes <paramref name="scale"/> studs.
    ///
    /// WHY THE WHOLE RIG AND NOT THE ROOT ALONE. <c>HumanoidRootPart</c> has no
    /// geometry: scaling only it changed the ESP box and the hit volume in
    /// memory, but nothing on the character itself moved on screen, so it read
    /// as "the feature does nothing". The visible parts are what the renderer
    /// draws and what a client-side hit test touches.
    ///
    /// Scaling by a common factor keeps the rig's proportions and its joints
    /// lined up. Originals are saved per primitive the first time it is
    /// touched; switching off restores every size exactly. The local player is
    /// never touched. Returns whether at least one part was written;
    /// <paramref name="partsWritten"/> counts them.
    /// </summary>
    public bool TryExpandHitboxes(float scale, out int partsWritten)
    {
        partsWritten = 0;
        if (!CanExpandHitbox || !float.IsFinite(scale) || !IsGameDataModel)
            return false;

        scale = Math.Clamp(scale, 1f, 500f);

        var players = ReadPlayers();
        var seen = new HashSet<long>();
        var utcNow = DateTime.UtcNow;
        bool wrote = false;

        foreach (var player in players)
        {
            if (player.Address != 0 && player.Address == _localPlayer)
                continue;
            if (LocalHumanoidAddress != 0 && player.HumanoidAddress == LocalHumanoidAddress)
                continue;

            if (!TryOriginalExtent(player, out float extent))
                continue;

            float factor = scale / extent;
            if (!float.IsFinite(factor) || factor <= 0f)
                continue;

            foreach (var part in player.Parts)
            {
                if (part.Primitive == 0 || !RigParts.Contains(part.Name))
                    continue;

                long sizeAddress = part.Primitive + Offsets.PrimitiveSize;
                if (!_originalHitboxes.TryGetValue(part.Primitive, out var saved))
                {
                    var size = ProcessGameReader.ReadVec3(_reader, sizeAddress);
                    if (!SanePartSize(size))
                        continue;

                    saved = new SavedHitbox(size);
                    _originalHitboxes[part.Primitive] = saved;
                }

                saved.LastSeenUtc = utcNow;
                seen.Add(part.Primitive);

                var target = ClampPartSize(Multiply(saved.Original, factor));
                saved.Target = target;
                if (ProcessGameReader.WriteVec3(_reader, sizeAddress, target))
                {
                    wrote = true;
                    partsWritten++;
                }
            }
        }

        // Drop saved state for primitives not seen for a while (their player
        // left the server). Nothing is written to them on the way out: their
        // memory may already belong to something else. The grace period is
        // load-bearing — ONE missed read of a living player must not drop the
        // saved original, or the next read would save the ALREADY ENLARGED
        // size as the original and the character would stay giant after off.
        if (_originalHitboxes.Count > 0)
        {
            foreach (long key in _originalHitboxes.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                if (utcNow - _originalHitboxes[key].LastSeenUtc > TimeSpan.FromSeconds(5))
                    _originalHitboxes.Remove(key);
            }
        }

        return wrote;
    }

    /// <summary>
    /// The largest dimension of the player's root part as it was BEFORE the
    /// expander touched it. Later ticks must use the saved original (the live
    /// value is now the scaled one), or the factor would compound every tick.
    /// </summary>
    private bool TryOriginalExtent(PlayerSnapshot player, out float extent)
    {
        extent = 0f;

        long rootPrimitive = player.Part("HumanoidRootPart")?.Primitive ?? player.RootPrimitive;
        if (rootPrimitive != 0)
        {
            Vec3 size = _originalHitboxes.TryGetValue(rootPrimitive, out var saved)
                ? saved.Original
                : ProcessGameReader.ReadVec3(_reader, rootPrimitive + Offsets.PrimitiveSize);
            if (SanePartSize(size))
                extent = MaxComponent(size);
        }

        if (extent > 0f)
            return true;

        // Root unreadable: fall back to the rig's largest part.
        foreach (var part in player.Parts)
        {
            if (part.Primitive == 0)
                continue;
            Vec3 size = _originalHitboxes.TryGetValue(part.Primitive, out var saved)
                ? saved.Original
                : ProcessGameReader.ReadVec3(_reader, part.Primitive + Offsets.PrimitiveSize);
            if (!SanePartSize(size))
                continue;
            extent = MathF.Max(extent, MaxComponent(size));
        }

        return extent > 0f;
    }

    private static Vec3 Multiply(Vec3 v, float factor) =>
        new(v.X * factor, v.Y * factor, v.Z * factor);

    private static float MaxComponent(Vec3 v) =>
        MathF.Max(MathF.Abs(v.X), MathF.Max(MathF.Abs(v.Y), MathF.Abs(v.Z)));

    /// <summary>Keep a written size inside the range the reader will believe:
    /// a part larger than this is a torn value, not geometry.</summary>
    private static Vec3 ClampPartSize(Vec3 v)
    {
        const float limit = 500f;
        return new Vec3(
            Math.Clamp(v.X, -limit, limit),
            Math.Clamp(v.Y, -limit, limit),
            Math.Clamp(v.Z, -limit, limit));
    }

    /// <summary>
    /// Put every saved part size back. Only a primitive still holding the size
    /// WE wrote is reclaimed; anything else (the game set its own size, or the
    /// address was freed and reused) is left untouched.
    /// </summary>
    public bool RestoreHitboxes()
    {
        bool restored = false;
        if (Offsets.PrimitiveSize > 0)
        {
            foreach (var (primitive, saved) in _originalHitboxes)
            {
                long sizeAddress = primitive + Offsets.PrimitiveSize;
                var current = ProcessGameReader.ReadVec3(_reader, sizeAddress);
                if (!current.IsFinite || current.IsZero)
                    continue;
                if (SameSize(current, saved.Target, 0.02f))
                    restored |= ProcessGameReader.WriteVec3(_reader, sizeAddress, saved.Original);
            }
        }

        _originalHitboxes.Clear();
        return restored;
    }

    private static bool SanePartSize(Vec3 size) =>
        size.IsFinite &&
        MathF.Abs(size.X) <= 512f &&
        MathF.Abs(size.Y) <= 512f &&
        MathF.Abs(size.Z) <= 512f &&
        !size.IsZero;

    private static bool SameSize(Vec3 a, Vec3 b, float tolerance) =>
        Near(a.X, b.X, tolerance) && Near(a.Y, b.Y, tolerance) && Near(a.Z, b.Z, tolerance);

    private static bool Near(float a, float b, float tolerance)
    {
        float scale = MathF.Max(1f, MathF.Max(MathF.Abs(a), MathF.Abs(b)));
        return MathF.Abs(a - b) <= tolerance * scale;
    }

    // ------------------------------------------------------ infinite jump

    /// <summary>The jump-power floor the reference keeps while the feature is
    /// on, so a place that sets JumpPower low still clears height.</summary>
    private const float InfiniteJumpPowerFloor = 50f;

    /// <summary>Whether the loaded table can write Humanoid.Jump or
    /// Humanoid.JumpPower.</summary>
    public bool CanInfiniteJump => Offsets.HumanoidJump > 0 || Offsets.HumanoidJumpPower > 0;

    /// <summary>
    /// Hold the local Humanoid in a jumpable state while enabled: the Jump
    /// byte reads 1 (a jump is requested again every tick) and JumpPower is
    /// raised to at least <see cref="InfiniteJumpPowerFloor"/> when the game
    /// left it lower or non-finite. Both originals are saved per Humanoid and
    /// written back when switched off.
    /// </summary>
    public bool TrySetInfiniteJump(bool enabled)
    {
        if (!CanInfiniteJump)
            return false;
        if (enabled && !IsGameDataModel)
            return false;

        long humanoid = LocalHumanoid();
        if (humanoid == 0)
            return false;

        long jumpOffset = Offsets.HumanoidJump;
        long powerOffset = Offsets.HumanoidJumpPower;

        if (!_infJumpCached || _infJumpCachedFor != humanoid)
        {
            if (jumpOffset > 0)
            {
                var buf = new byte[1];
                if (!_reader.ReadBytes(humanoid + jumpOffset, buf, 1))
                    return false;
                _originalJumpByte = buf[0];
            }

            _infJumpOriginalPowerCached = false;
            _infJumpMirrorOffset = 0;
            if (powerOffset > 0)
            {
                float power = _reader.ReadFloat(humanoid + powerOffset);
                if (float.IsFinite(power))
                {
                    _infJumpOriginalPower = power;
                    _infJumpOriginalPowerCached = true;
                    if (power > 0f)
                        _infJumpMirrorOffset = FindUniqueMirror(humanoid, power, powerOffset);
                }
            }

            _infJumpCached = true;
            _infJumpCachedFor = humanoid;
        }

        bool ok = false;
        long mirrorField = _infJumpMirrorOffset > 0 ? humanoid + _infJumpMirrorOffset : 0;

        if (enabled)
        {
            if (jumpOffset > 0)
                ok |= _reader.WriteBytes(humanoid + jumpOffset, [1]);

            if (powerOffset > 0)
            {
                float current = _reader.ReadFloat(humanoid + powerOffset);
                if (!float.IsFinite(current) || current < InfiniteJumpPowerFloor)
                {
                    ok |= ProcessGameReader.WriteFloat(_reader,
                        humanoid + powerOffset, InfiniteJumpPowerFloor);
                    if (mirrorField != 0)
                        ok |= ProcessGameReader.WriteFloat(_reader,
                            mirrorField, InfiniteJumpPowerFloor);
                }
            }

            return ok;
        }

        // Off: restore both fields when they still hold our values (or the
        // byte is 1), so a game script that changed them in the meantime is
        // not clobbered.
        if (jumpOffset > 0)
        {
            var buf = new byte[1];
            if (_reader.ReadBytes(humanoid + jumpOffset, buf, 1) &&
                (buf[0] == 1 || buf[0] == _originalJumpByte))
            {
                if (buf[0] != _originalJumpByte)
                    ok |= _reader.WriteBytes(humanoid + jumpOffset, [_originalJumpByte]);
                ok = true;
            }
        }

        if (powerOffset > 0 && _infJumpOriginalPowerCached)
        {
            float current = _reader.ReadFloat(humanoid + powerOffset);
            if (float.IsFinite(current) &&
                (MathF.Abs(current - InfiniteJumpPowerFloor) < 0.01f ||
                 MathF.Abs(current - _infJumpOriginalPower) < 0.01f))
            {
                if (MathF.Abs(current - _infJumpOriginalPower) >= 0.01f)
                {
                    ok |= ProcessGameReader.WriteFloat(_reader,
                        humanoid + powerOffset, _infJumpOriginalPower);
                    if (mirrorField != 0)
                        ok |= ProcessGameReader.WriteFloat(_reader,
                            mirrorField, _infJumpOriginalPower);
                }
                ok = true;
            }
        }

        _infJumpCached = false;
        _infJumpCachedFor = 0;
        _infJumpOriginalPowerCached = false;
        _infJumpMirrorOffset = 0;
        return ok;
    }

    /// <summary>Put the camera's own FOV back before the feature is switched off.</summary>
    public bool RestoreFov()
    {
        if (!_fovCached)
            return false;

        long camera = CameraAddress;
        _fovCached = false;
        if (camera == 0 || !float.IsFinite(_originalFov) || _originalFov <= 0f)
            return false;

        return ProcessGameReader.WriteFloat(_reader, camera + Offsets.CameraFieldOfView,
            _originalFov);
    }

    // ------------------------------------------------------------- esp

    /// <summary>
    /// Build one ESP frame: every other player projected to screen, with the
    /// box, health, distance, skeleton and (optionally) per-part silhouettes
    /// the overlay paints.
    /// </summary>
    public EspFrame BuildEsp(EspOptions options, Vec2 windowOrigin)
    {
        var view = ViewMatrix;
        var viewport = Viewport;

        // Read the players BEFORE the viewport check. The old order returned
        // early on a broken view matrix, so ReadPlayers never ran: the log said
        // "0 player(s)" and "found=False" even though the Players tree was
        // fine, which hid the real fault (a dead VisualEngine pointer) and made
        // the local player/noclip look broken too.
        var players = ReadPlayers();

        if (viewport.X <= 1f || viewport.Y <= 1f || !view.IsFinite)
            return new EspFrame
            {
                Viewport = viewport,
                WindowOrigin = windowOrigin,
                Options = options,
            };

        Vec3 cameraPosition = CameraPosition;
        var output = new List<EspPlayer>(players.Count);

        foreach (var player in players)
        {
            if (options.SkipLocal && player.Address == _localPlayer)
                continue;
            if (player.Root.IsZero || !player.Root.IsFinite)
                continue;

            float distance = cameraPosition.IsZero
                ? 0f
                : player.Root.DistanceTo(cameraPosition);

            float alpha = GameMath.DistanceAlpha(distance, options.MaxDistance);
            if (alpha <= 0.01f)
                continue;

            // A part's primitive can be stale or point at unrelated memory; a
            // part that is not near the character is not part of its box or rig.
            static bool Sane(PartInfo part, Vec3 root) =>
                part.Primitive > 0 && part.Position.IsFinite && !part.Position.IsZero &&
                part.Size.IsFinite &&
                MathF.Abs(part.Size.X) <= 64f && MathF.Abs(part.Size.Y) <= 64f &&
                MathF.Abs(part.Size.Z) <= 64f &&
                part.Position.DistanceTo(root) <= 64f;

            // Character extents from the parts themselves: top of the head to
            // the bottom of the feet, and the widest horizontal spread. The box
            // is then two projected centre-line points plus that geometry's
            // pixel ratio — never a union of raw part corners, which exploded
            // into a giant rectangle whenever a corner neared the camera plane.
            float topY = float.NegativeInfinity, bottomY = float.PositiveInfinity;
            float minPartX = float.PositiveInfinity, maxPartX = float.NegativeInfinity;
            float minPartZ = float.PositiveInfinity, maxPartZ = float.NegativeInfinity;
            int usableParts = 0;

            foreach (var part in player.Parts)
            {
                if (!Sane(part, player.Root))
                    continue;

                usableParts++;
                float halfY = MathF.Abs(part.Size.Y) * 0.5f;
                topY = MathF.Max(topY, part.Position.Y + halfY);
                bottomY = MathF.Min(bottomY, part.Position.Y - halfY);
                float halfX = MathF.Abs(part.Size.X) * 0.5f;
                float halfZ = MathF.Abs(part.Size.Z) * 0.5f;
                minPartX = MathF.Min(minPartX, part.Position.X - halfX);
                maxPartX = MathF.Max(maxPartX, part.Position.X + halfX);
                minPartZ = MathF.Min(minPartZ, part.Position.Z - halfZ);
                maxPartZ = MathF.Max(maxPartZ, part.Position.Z + halfZ);
            }

            if (usableParts == 0)
                continue;

            float worldHeight = topY - bottomY;
            float worldWidth = MathF.Max(maxPartX - minPartX, maxPartZ - minPartZ);
            if (!float.IsFinite(worldHeight) || worldHeight < 0.1f)
                continue;

            Vec3 topCenter = new(player.Root.X, topY, player.Root.Z);
            Vec3 bottomCenter = new(player.Root.X, bottomY, player.Root.Z);

            // 0.5 studs of depth: anything nearer is the camera sitting inside
            // the character and projects to screen-filling garbage.
            const float boxMinDepth = 0.5f;
            // TryCharacterBox returns the box CORNERS (min/max), not its size.
            if (!GameMath.TryCharacterBox(view, viewport, windowOrigin,
                    topCenter, bottomCenter, worldWidth, worldHeight, boxMinDepth,
                    out float minX, out float minY, out float maxX, out float maxY))
                continue;

            float boxX = minX;
            float boxY = minY;
            float boxW = maxX - minX;
            float boxH = maxY - minY;

            bool TryProject(Vec3 world, out Vec2 screen) =>
                GameMath.WorldToScreen(view, viewport, world, windowOrigin, out screen, boxMinDepth);

            Vec2 Project(Vec3 world) =>
                GameMath.WorldToScreen(view, viewport, world, windowOrigin, out var screen, boxMinDepth)
                    ? screen
                    : new Vec2(float.NaN, float.NaN);

            var hulls = new List<List<Vec2>>();

            if (options.Chams)
            {
                foreach (var part in player.Parts)
                {
                    if (!Sane(part, player.Root))
                        continue;

                    var partCorners = new List<Vec2>(8);
                    foreach (var corner in GameMath.BoxCorners(part.Position, part.Size))
                    {
                        if (TryProject(corner, out var screen))
                            partCorners.Add(screen);
                    }

                    // A hull missing corners is cut by the camera plane and
                    // would stretch across the screen. Skip it.
                    if (partCorners.Count < 8)
                        continue;

                    var hull = GameMath.ConvexHull(partCorners);
                    if (hull.Count >= 3)
                        hulls.Add(hull);
                }
            }

            Vec2 headPoint = player.Part("Head") is { } head &&
                             head.Position.IsFinite && !head.Position.IsZero &&
                             TryProject(head.Position, out var hp)
                ? hp
                : new Vec2(float.NaN, float.NaN);
            Vec2 rootPoint = TryProject(player.Root, out var rp) ? rp : new Vec2(float.NaN, float.NaN);

            var skeleton = options.Skeleton
                ? BuildSkeleton(player, Project, player.Root)
                : new List<(Vec2 From, Vec2 To)>();

            output.Add(new EspPlayer
            {
                Name = player.Name,
                Health = player.Health,
                MaxHealth = player.MaxHealth,
                Distance = distance,
                Alpha = alpha,
                OnScreen = true,
                BoxX = boxX,
                BoxY = boxY,
                BoxW = boxW,
                BoxH = boxH,
                Head = headPoint,
                Root = rootPoint,
                Skeleton = skeleton,
                PartHulls = hulls,
            });
        }

        return new EspFrame
        {
            Players = output,
            Viewport = viewport,
            WindowOrigin = windowOrigin,
            AimFovRadius = options.ShowAimFov ? options.AimFovRadius : 0f,
            Options = options,
        };
    }

    /// <summary>
    /// The skeleton, as lines between named joints. R15 and R6 are separate
    /// rigs with different part names; an unknown rig gets no skeleton rather
    /// than meaningless lines across the screen.
    /// </summary>
    private static List<(Vec2 From, Vec2 To)> BuildSkeleton(PlayerSnapshot player,
        Func<Vec3, Vec2> project, Vec3 root)
    {
        var segments = new List<(Vec2, Vec2)>(12);
        var points = new Dictionary<string, Vec2>(StringComparer.Ordinal);

        foreach (var part in player.Parts)
        {
            if (part.Position.IsZero || !part.Position.IsFinite ||
                part.Position.DistanceTo(root) > 64f)
                continue;

            Vec2 projected = project(part.Position);
            if (projected.IsFinite)
                points[part.Name] = projected;
        }

        void Connect(string a, string b)
        {
            if (points.TryGetValue(a, out var pa) && points.TryGetValue(b, out var pb))
                segments.Add((pa, pb));
        }

        if (player.IsR15)
        {
            Connect("Head", "UpperTorso");
            Connect("UpperTorso", "LowerTorso");
            Connect("UpperTorso", "LeftUpperArm");
            Connect("LeftUpperArm", "LeftLowerArm");
            Connect("LeftLowerArm", "LeftHand");
            Connect("UpperTorso", "RightUpperArm");
            Connect("RightUpperArm", "RightLowerArm");
            Connect("RightLowerArm", "RightHand");
            Connect("LowerTorso", "LeftUpperLeg");
            Connect("LeftUpperLeg", "LeftLowerLeg");
            Connect("LeftLowerLeg", "LeftFoot");
            Connect("LowerTorso", "RightUpperLeg");
            Connect("RightUpperLeg", "RightLowerLeg");
            Connect("RightLowerLeg", "RightFoot");
        }
        else
        {
            Connect("Head", "Torso");
            Connect("Torso", "Left Arm");
            Connect("Torso", "Right Arm");
            Connect("Torso", "Left Leg");
            Connect("Torso", "Right Leg");
        }

        return segments;
    }

    public void Dispose()
    {
        _characters.Clear();
        _memory?.Dispose();
    }
}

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
