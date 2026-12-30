using Zox.Core.Logging;
using Zox.Core.Memory;

namespace Zox.Core.Cheats;

/// <summary>
/// One attach to one Roblox client: the roots (DataModel, Workspace, Players,
/// VisualEngine), the per-character cache, and the camera read/write.
///
/// This is the whole external foothold — no code is injected and no game
/// function is called. Everything above it (aimbot, ESP, FOV) is arithmetic on
/// what this class reads.
/// </summary>
public sealed partial class GameSession : IDisposable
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

    /// <summary>Write path forwarded to the process handle so Unfair tools
    /// follow the Settings write-method choice too.</summary>
    public InjectionMethod MemoryWriteMethod
    {
        get => _memory.Method;
        set => _memory.Method = value;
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
}
