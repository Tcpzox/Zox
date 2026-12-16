using CheatProbe;
using Zox.Core.Cheats;
using Zox.Core.Memory;
using Zox.Core.Storage;

// Live diagnostic for the memory features. Reads the running client through the
// same GameSession the app uses, then checks every root it depends on by CLASS
// NAME and scans for the offsets that matter, so a wrong dump entry shows up as
// "the field is not there" instead of a finished-looking zero.

const long MaxPtr = 0x7FFF_FFFF_FFFF;

var pids = ProcessLocator.FindPids();
Console.WriteLine($"roblox processes: {string.Join(", ", pids)}");
if (pids.Count == 0)
{
    Console.WriteLine("nothing to probe — start Roblox first");
    return 2;
}

// --dump derives the table for THIS client instead of trusting a downloaded
// one: every value is checked against a structural invariant. The scan lives
// in Zox.Core (LocalOffsetDumper) so the shipped Offsets tab runs the same code.
if (args.Contains("--dump"))
{
    var dump = LocalOffsetDumper.DumpRunning("", line => Console.WriteLine(line));
    Console.WriteLine();
    Console.WriteLine(dump.Message);
    Console.WriteLine("{\"offsets\":{");
    int index = 0;
    foreach (var (key, value) in dump.Values.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        Console.WriteLine($"  \"{key}\": {value}{(++index < dump.Values.Count ? "," : "")}");
    Console.WriteLine("}}");
    return dump.Ok ? 0 : 2;
}

var (cached, version) = new CheatOffsetStore().Load();
var table = cached is null ? CheatOffsetTable.Defaults : Merge(cached);
Console.WriteLine($"table: {table.Count} keys (cache version '{version}')");
Console.WriteLine($"  Player.ModelInstance = {table.PlayerModelInstance}, " +
                  $"LocalPlayer = {table.PlayerLocalPlayer}, " +
                  $"Camera.FieldOfView = {table.CameraFieldOfView}, " +
                  $"Workspace.CurrentCamera = {table.WorkspaceCurrentCamera}");

foreach (uint pid in pids)
{
    Console.WriteLine();
    Console.WriteLine($"================ pid {pid} ================");

    using var session = new GameSession(new ProcessMemory(null), table, null);
    if (!session.Attach(pid, retries: 2))
    {
        Console.WriteLine("attach failed");
        continue;
    }

    Console.WriteLine(session.DescribeResolution());
    Console.WriteLine(session.LastVisualEngineNote);

    var r = session.Reader;
    var dm = Rx(session.DataModel, r, table);
    var ws = Rx(session.Workspace, r, table);
    var players = Rx(session.Players, r, table);

    Console.WriteLine($"dm class '{dm.ClassName}' name '{dm.Name}'");
    Console.WriteLine($"ws class '{ws.ClassName}' name '{ws.Name}'");
    Console.WriteLine($"players class '{players.ClassName}' name '{players.Name}'");
    Console.WriteLine($"viewport {session.Viewport.X:0}x{session.Viewport.Y:0} " +
                      $"view finite={session.ViewMatrix.IsFinite}");

    DumpChildren("dm", dm, 200);
    DumpChildren("ws", ws, 40);
    DumpChildren("players", players, 40);

    // ---- DataModel hunt ---------------------------------------------------
    // The desktop app hosts LuaApp in a real engine; joining a place gives the
    // process a SECOND DataModel. FakeDataModel.Pointer resolves to the app's,
    // so the game one has to be found by class.
    long fake = session.ModuleBase == 0
        ? 0
        : r.ReadInt64((long)session.ModuleBase + table.FakeDataModelPointer);
    Console.WriteLine($"fakeDataModel 0x{fake:X} (module 0x{(long)session.ModuleBase:X})");

    foreach (long from in new[] { fake, session.DataModel })
    {
        if (from == 0)
            continue;
        foreach (var hit in ScanClass(from, r, table, 0, 3000, "DataModel"))
            Console.WriteLine($"  DataModel at 0x{from:X}+{hit.Offset}: '{hit.Name}' " +
                              $"workspace children={hit.WorkspaceChildren}");
    }

    // Module-wide hunt: every pointer in the data around the fake-DataModel RVA
    // that lands on something whose class is DataModel. The game's is the one
    // with a big Workspace.
    foreach (var (label, at) in new (string, long)[]
             {
                 ("visual engine", session.VisualEngine),
                 ("fake dm", fake),
                 ("dm", session.DataModel),
             })
    {
        if (at == 0)
            continue;
        foreach (var hit in ScanClass(at, r, table, 0, 16384, "DataModel"))
            Console.WriteLine($"  {label}+{hit.Offset}: DataModel '{hit.Name}' " +
                              $"workspace children={hit.WorkspaceChildren}");
    }

    long descriptor = r.ReadInt64(session.DataModel + table.InstanceClassDescriptor);
    Console.WriteLine($"DataModel descriptor 0x{descriptor:X}");
    foreach (long candidate in MemoryScan.FindByDescriptor(pid, descriptor, Console.WriteLine))
    {
        var inst = Rx(candidate, r, table);
        var wsCandidate = inst.FindFirstChild("Workspace");
        int wsCount = wsCandidate?.GetChildren().Count ?? -1;
        Console.WriteLine($"  DataModel 0x{candidate:X} '{inst.Name}' " +
                          $"workspace children={wsCount}");
        if (wsCandidate is { } w)
            foreach (var kid in w.GetChildren().Take(12))
                Console.WriteLine($"      {kid.ClassName,-16} '{kid.Name}'");

        // The one with a real map is the game's. Ask who points at it, so the
        // app can reach it by a fixed path instead of scanning the heap.
        if (wsCount >= 10)
        {
            long moduleBase = (long)session.ModuleBase;
            Console.WriteLine($"  -> game DataModel 0x{candidate:X}; references:");
            foreach (long reference in MemoryScan.FindValue(pid, candidate, Console.WriteLine))
            {
                string where = reference >= moduleBase && reference < moduleBase + 0x4000_0000
                    ? $"module+0x{reference - moduleBase:X} (rva 0x{reference - moduleBase:X})"
                    : $"heap 0x{reference:X}";
                Console.WriteLine($"     {where}");
            }
        }
    }

    // ---- engine chains ----------------------------------------------------
    // A VisualEngine/RenderJob names the DataModel ITS engine context renders.
    // If the game runs in a second context, this is the cheap way to it.
    void Describe(string label, long address)
    {
        if (address is <= 0 or >= MaxPtr)
        {
            Console.WriteLine($"  {label}: null");
            return;
        }
        var inst = Rx(address, r, table);
        var w = inst.FindFirstChild("Workspace");
        Console.WriteLine($"  {label}: 0x{address:X} class '{inst.ClassName}' " +
                          $"name '{inst.Name}' ws children={w?.GetChildren().Count ?? -1}");
    }

    long veFake = session.VisualEngine == 0 ? 0
        : r.ReadInt64(session.VisualEngine + table.Get("VisualEngine.FakeDataModel"));
    Console.WriteLine($"ve+{table.Get("VisualEngine.FakeDataModel")} -> 0x{veFake:X}");
    Describe("  ve fake+504", r.ReadInt64(veFake + table.RealDataModel));

    long renderView = session.DataModel == 0 ? 0
        : r.ReadInt64(session.DataModel + table.Get("DataModel.ToRenderView1"));
    Console.WriteLine($"dm+{table.Get("DataModel.ToRenderView1")} -> 0x{renderView:X} " +
                      $"class '{Rx(renderView, r, table).ClassName}'");
    Describe("  renderview+56(fake)+504",
        r.ReadInt64(r.ReadInt64(renderView + table.Get("RenderJob.FakeDataModel")) +
                    table.RealDataModel));
    Describe("  renderview+496(real)",
        r.ReadInt64(renderView + table.Get("RenderJob.RealDataModel")));

    // ---- camera -----------------------------------------------------------
    long camera = session.CameraAddress;
    Console.WriteLine($"camera +{table.WorkspaceCurrentCamera} -> 0x{camera:X} " +
                      $"class '{Rx(camera, r, table).ClassName}'");
    Console.WriteLine($"  pos {session.CameraPosition} fov " +
                      $"{session.ReadFov():0.0000} rad ({session.ReadFov() * 180 / MathF.PI:0.0}°)");

    string[] cameraOffsets = Scan("Camera", ws, r, table, 0, 1600);
    Console.WriteLine($"  Workspace fields holding a Camera: {Join(cameraOffsets)}");

    // ---- local player -----------------------------------------------------
    long local = session.LocalPlayerAddress;
    Console.WriteLine($"local player +{table.PlayerLocalPlayer} -> 0x{local:X} " +
                      $"class '{Rx(local, r, table).ClassName}' name '{Rx(local, r, table).Name}'");

    string[] playerOffsets = Scan("Player", players, r, table, 0, 800);
    Console.WriteLine($"  Players fields holding a Player: {Join(playerOffsets)}");

    if (local == 0)
    {
        Console.WriteLine("  no LocalPlayer — the client is not in a game yet");
        continue;
    }

    var lp = Rx(local, r, table);
    long model = r.ReadInt64(local + table.PlayerModelInstance);
    Console.WriteLine($"  Player.ModelInstance +{table.PlayerModelInstance} -> 0x{model:X} " +
                      $"class '{Rx(model, r, table).ClassName}' name '{Rx(model, r, table).Name}'");
    DumpChildren("local player", lp, 16);

    // Every field of the Player that points at a Model with a Humanoid: this is
    // the ModelInstance offset the dump SHOULD have said.
    var models = new List<string>();
    for (long off = 0; off <= 1600; off += 8)
    {
        long p = r.ReadInt64(local + off);
        if (p is <= 0 or >= MaxPtr)
            continue;

        var inst = Rx(p, r, table);
        if (inst.ClassName != "Model")
            continue;

        var hum = inst.FindFirstChildByClass("Humanoid");
        models.Add($"+{off}=0x{p:X} '{inst.Name}' humanoid=0x{hum?.Address ?? 0:X}");
    }
    Console.WriteLine($"  Model fields: {Join(models)}");

    // ---- character --------------------------------------------------------
    long charModel = 0;
    foreach (string s in models)
    {
        if (s.Contains("humanoid=0x0"))
            continue;
        charModel = Convert.ToInt64(s.Split('=')[1].Split(' ')[0], 16);
        break;
    }
    if (charModel == 0)
        charModel = model;

    if (charModel != 0)
    {
        var cm = Rx(charModel, r, table);
        var humanoid = cm.FindFirstChildByClass("Humanoid");
        Console.WriteLine($"  character '{cm.Name}' humanoid 0x{humanoid?.Address ?? 0:X}");
        DumpChildren("character", cm, 24);

        if (humanoid is { } h)
        {
            long ha = h.Address;
            Console.WriteLine($"    health +{table.HumanoidHealth} = " +
                              $"{r.ReadFloat(ha + table.HumanoidHealth):0.#} / " +
                              $"{r.ReadFloat(ha + table.HumanoidMaxHealth):0.#}");
            long hrp = r.ReadInt64(ha + table.HumanoidRootPart);
            Console.WriteLine($"    HumanoidRootPart +{table.HumanoidRootPart} -> 0x{hrp:X} " +
                              $"class '{Rx(hrp, r, table).ClassName}' name '{Rx(hrp, r, table).Name}'");

            var parts = new List<string>();
            for (long off = 0; off <= 1600; off += 8)
            {
                long p = r.ReadInt64(ha + off);
                if (p is <= 0 or >= MaxPtr)
                    continue;
                var inst = Rx(p, r, table);
                if (inst.ClassName is "Part" or "BasePart" or "MeshPart")
                    parts.Add($"+{off}='{inst.Name}'");
            }
            Console.WriteLine($"    Humanoid part fields: {Join(parts)}");
        }
    }

    // ---- what the ESP actually gets ---------------------------------------
    var list = session.ReadPlayers();
    Console.WriteLine($"  ReadPlayers: {session.LastPlayersNote}");
    foreach (var p in list)
    {
        Console.WriteLine($"    '{p.Name}' root {p.Root} health {p.Health:0.#} " +
                          $"parts {p.Parts.Count} local={p.Address == local}");
        foreach (var part in p.Parts.Take(6))
            Console.WriteLine($"      {part.Name,-18} {part.Position} size {part.Size}");
    }

    // ---- camera fields ----------------------------------------------------
    // A camera whose Position reads (0,1,0) is either the wrong object or the
    // wrong field. Compare against where the local character actually is.
    var me = list.FirstOrDefault(p => p.Address == local);
    if (me is not null && camera != 0)
    {
        var hits = new List<string>();
        for (long off = 0; off <= 3000; off += 4)
        {
            var v = ProcessGameReader.ReadVec3(r, camera + off);
            if (v.IsFinite && !v.IsZero && v.DistanceTo(me.Root) < 40f)
                hits.Add($"+{off} {v}");
        }
        Console.WriteLine($"  Camera fields near the local root {me.Root}: {Join(hits.Take(12))}");

        var rows = session.ViewMatrix.ToRowMajor();
        Console.WriteLine("  view matrix: " + string.Join(" ",
            rows.Select((f, i) => (i % 4 == 0 ? "\n    " : "") + f.ToString("0.0000"))));
        Console.WriteLine($"  implied fov from m11 {rows[5]:0.0000}: " +
                          $"{2 * MathF.Atan(1 / MathF.Abs(rows[5])) * 180 / MathF.PI:0.0}°");

        var fovs = new List<string>();
        for (long off = 0; off <= 3000; off += 4)
        {
            float f = r.ReadFloat(camera + off);
            if (f is > 0.2f and < 2.0f)
                fovs.Add($"+{off}={f:0.0000}");
        }
        Console.WriteLine($"  Camera plausible-FOV fields: {Join(fovs.Take(16))}");
    }

    // ---- FOV write test ---------------------------------------------------
    // If the field is the real FieldOfView, the view matrix changes with it.
    if (args.Contains("--fovtest") && camera != 0 && session.VisualEngine != 0)
    {
        long fovAt = camera + table.CameraFieldOfView;
        float original = r.ReadFloat(fovAt);
        float before = ImpliedFov(session.ViewMatrix);

        ProcessGameReader.WriteFloat(r, fovAt, 120f * (MathF.PI / 180f));
        Thread.Sleep(350);
        float after = ImpliedFov(session.ViewMatrix);
        float readBack = r.ReadFloat(fovAt);

        ProcessGameReader.WriteFloat(r, fovAt, original);

        Console.WriteLine($"  fov test at +{table.CameraFieldOfView}: wrote 120°, " +
                          $"read back {readBack * 180 / MathF.PI:0.0}°, " +
                          $"view implied {before:0.0}° -> {after:0.0}° (was {original * 180 / MathF.PI:0.0}°)");
    }

    // ---- camera field candidates -----------------------------------------
    if (camera != 0)
    {
        foreach (long off in new long[] { 216, 240 })
        {
            var m = ProcessGameReader.ReadMat3(r, camera + off);
            var rows = m.ToRowMajor();
            var lengths = new[]
            {
                MathF.Sqrt(rows[0] * rows[0] + rows[1] * rows[1] + rows[2] * rows[2]),
                MathF.Sqrt(rows[3] * rows[3] + rows[4] * rows[4] + rows[5] * rows[5]),
                MathF.Sqrt(rows[6] * rows[6] + rows[7] * rows[7] + rows[8] * rows[8]),
            };
            Console.WriteLine($"  Mat3 +{off}: finite={m.IsFinite} rows " +
                              $"[{lengths[0]:0.000} {lengths[1]:0.000} {lengths[2]:0.000}] " +
                              $"m33={rows[8]:0.0000}");
        }

        foreach (long off in new long[] { 252, 276 })
            Console.WriteLine($"  Vec3 +{off}: {ProcessGameReader.ReadVec3(r, camera + off)}");

        // Every orthonormal 3x3 in the camera: a rotation matrix has unit rows
        // that are mutually perpendicular.
        var rotations = new List<string>();
        for (long off = 0; off <= 0x400; off += 4)
        {
            if (!IsRotation(r, camera + off, out var rot))
                continue;
            var pos = ProcessGameReader.ReadVec3(r, camera + off + 36);
            rotations.Add($"+{off}(pos {pos.X:0},{pos.Y:0},{pos.Z:0})");
        }
        Console.WriteLine($"  orthonormal Mat3 offsets: {Join(rotations)}");

        // WHICH WAY DOES THE CAMERA LOOK? Ask the projection: the axis that
        // lands on the viewport centre is the forward one. That identifies both
        // the CFrame offset and the axis convention without guessing.
        var centre9 = new Vec2(session.Viewport.X / 2, session.Viewport.Y / 2);
        foreach (long off in new long[] { 192, 240 })
        {
            var pos = ProcessGameReader.ReadVec3(r, camera + off + 36);
            var m = ProcessGameReader.ReadMat3(r, camera + off).ToRowMajor();
            var axes = new (string Name, Vec3 V)[]
            {
                ("row0", new Vec3(m[0], m[1], m[2])), ("row1", new Vec3(m[3], m[4], m[5])),
                ("row2", new Vec3(m[6], m[7], m[8])), ("col0", new Vec3(m[0], m[3], m[6])),
                ("col1", new Vec3(m[1], m[4], m[7])), ("col2", new Vec3(m[2], m[5], m[8])),
            };

            var hits2 = new List<string>();
            foreach (var (name, vector) in axes)
            {
                foreach (float sign in new[] { 1f, -1f })
                {
                    var far = new Vec3(pos.X + vector.X * sign * 20, pos.Y + vector.Y * sign * 20,
                        pos.Z + vector.Z * sign * 20);
                    if (!GameMath.WorldToScreen(session.ViewMatrix, session.Viewport, far,
                            Vec2.Zero, out var screen))
                        continue;
                    if ((screen - centre9).Length < 40f)
                        hits2.Add($"{(sign > 0 ? "+" : "-")}{name}");
                }
            }

            Console.WriteLine($"  CFrame +{off} (pos {pos.X:0},{pos.Y:0},{pos.Z:0}): " +
                              $"axes pointing at the centre: {Join(hits2)}");
        }

        // End-to-end aim check: the camera must be looking where its own
        // rotation matrix says. Project a point 20 studs along that forward.
        var rot240 = ProcessGameReader.ReadMat3(r, camera + 240);
        var pos276 = ProcessGameReader.ReadVec3(r, camera + 276);
        var angles = GameMath.MatrixAngles(rot240);
        var basis = GameMath.AnglesToMatrix(angles.Yaw, angles.Pitch);
        var forward = new Vec3(-basis.M02, -basis.M12, -basis.M22);
        var ahead = new Vec3(pos276.X + forward.X * 20, pos276.Y + forward.Y * 20,
            pos276.Z + forward.Z * 20);
        Console.WriteLine($"  camera angles yaw {angles.Yaw:0.000} pitch {angles.Pitch:0.000}; " +
            $"forward point projects to " +
            (GameMath.WorldToScreen(session.ViewMatrix, session.Viewport, ahead, Vec2.Zero, out var proj)
                ? $"{proj.X:0},{proj.Y:0}"
                : "behind") + $" (centre {session.Viewport.X / 2:0},{session.Viewport.Y / 2:0})");
    }

    // ---- view matrix ------------------------------------------------------
    // The view matrix has to put YOUR OWN head near the middle of the viewport.
    // Scanning for the offset that does is how a wrong entry is caught without
    // eyeballing boxes.
    if (me is not null && session.VisualEngine != 0)
    {
        var head = me.Part("Head")?.Position ?? me.Root;
        var centre = new Vec2(session.Viewport.X / 2, session.Viewport.Y / 2);

        string Project(Zox.Core.Cheats.Mat4 m)
        {
            if (!m.IsFinite)
                return "not finite";
            return GameMath.WorldToScreen(m, session.Viewport, head, Vec2.Zero, out var s)
                ? $"{s.X:0},{s.Y:0}"
                : "behind";
        }

        Console.WriteLine($"  view matrix at +{table.VisualEngineViewMatrix} projects head to " +
                          $"{Project(session.ViewMatrix)} (centre {centre.X:0},{centre.Y:0})");

        var ranked = new List<(float Error, long Offset, Vec2 Screen)>();
        for (long off = 0; off <= 4000; off += 4)
        {
            var m = ProcessGameReader.ReadMat4(r, session.VisualEngine + off);
            if (!m.IsFinite)
                continue;
            if (!GameMath.WorldToScreen(m, session.Viewport, head, Vec2.Zero, out var s))
                continue;

            float error = (s - centre).Length;
            if (error < 60f)
                ranked.Add((error, off, s));
        }

        Console.WriteLine("  candidate view matrices (head near centre): " + Join(
            ranked.OrderBy(x => x.Error)
                .Take(8)
                .Select(x => $"+{x.Offset}={x.Screen.X:0},{x.Screen.Y:0} err {x.Error:0.0}")));
    }

    // ---- aim angles -------------------------------------------------------
    // LookAngles → AnglesToMatrix must point at the target, or every aim tick
    // turns the wrong way.
    var other = list.FirstOrDefault(p => p.Address != local);
    if (other is not null)
    {
        var camPos = session.CameraPosition;
        var angles = GameMath.LookAngles(camPos, other.Root);
        var basis = GameMath.AnglesToMatrix(angles.Yaw, angles.Pitch);
        var forward = new Vec3(-basis.M02, -basis.M12, -basis.M22);
        var direction = Normalise(other.Root - camPos);
        var target = session.PickTarget(new AimOptions(), new Vec2(
            session.Viewport.X / 2, session.Viewport.Y / 2));

        Console.WriteLine($"  aim: angles yaw {angles.Yaw:0.000} pitch {angles.Pitch:0.000}, " +
                          $"dot(forward, to-target) {Dot(forward, direction):0.0000}, " +
                          $"PickTarget {(target is null ? "none" : $"'{target.PlayerName}' at " +
                              $"{target.Screen.X:0},{target.Screen.Y:0}")}");
    }

    var frame = session.BuildEsp(new EspOptions(), Vec2.Zero);
    Console.WriteLine($"  BuildEsp: {frame.Players.Count} player(s), " +
                      $"viewport {frame.Viewport.X:0}x{frame.Viewport.Y:0}");
    foreach (var p in frame.Players)
    {
        Console.WriteLine($"    '{p.Name}' box {p.BoxX:0},{p.BoxY:0} " +
                          $"{p.BoxW:0}x{p.BoxH:0} dist {p.Distance:0.#} alpha {p.Alpha:0.00}");

        var snapshot = list.FirstOrDefault(s => s.Name == p.Name);
        if (snapshot is null)
            continue;

        // Which part blows the box up: each one's own screen extent.
        foreach (var part in snapshot.Parts)
        {
            var corners = new List<Vec2>();
            foreach (var corner in GameMath.BoxCorners(part.Position, part.Size))
            {
                if (GameMath.WorldToScreen(session.ViewMatrix, session.Viewport, corner,
                        Vec2.Zero, out var sc))
                    corners.Add(sc);
            }

            if (!GameMath.TryScreenBounds(corners, out float x0, out float y0, out float x1, out float y1))
                continue;

            if (x1 - x0 > 200f || y1 - y0 > 200f)
                Console.WriteLine($"      {part.Name,-18} {x1 - x0:0}x{y1 - y0:0} at " +
                                  $"{x0:0},{y0:0} size {part.Size.X:0.##},{part.Size.Y:0.##},{part.Size.Z:0.##}");
        }
    }
}

return 0;

static CheatOffsetTable Merge(CheatOffsetTable table)
{
    var merged = CheatOffsetTable.Defaults;
    merged.Merge(table.Snapshot());
    return merged;
}

static RbxInstance Rx(long address, IGameReader reader, CheatOffsetTable table) =>
    new(address, reader, table);

static (long Offset, string Name, int WorkspaceChildren)[] ScanClass(long container,
    IGameReader reader, CheatOffsetTable table, long from, long to, string className)
{
    var hits = new List<(long, string, int)>();
    for (long off = from; off <= to; off += 8)
    {
        long p = reader.ReadInt64(container + off);
        if (p is <= 0 or >= MaxPtr)
            continue;

        var inst = new RbxInstance(p, reader, table);
        if (!string.Equals(inst.ClassName, className, StringComparison.Ordinal))
            continue;

        int wsChildren = 0;
        if (inst.FindFirstChild("Workspace") is { } ws)
            wsChildren = ws.GetChildren().Count;

        hits.Add((off, inst.Name, wsChildren));
    }
    return hits.ToArray();
}

// Scan the module's data around a known global for 8-byte values that point at
// an Instance whose class is DataModel. This is how the OTHER engine's
// DataModel is found when the one FakeDataModel names belongs to the app shell.
static void HuntDataModels(long center, long knownDm, IGameReader reader,
    CheatOffsetTable table)
{
    const long window = 32 * 1024 * 1024;     // ±32 MB around the global
    const int chunk = 64 * 1024;

    // Every object of this client lives in one heap arena, so the top bits of a
    // pointer are constant. Without this filter the scan is millions of reads.
    long prefix = knownDm >> 24;

    var buffer = new byte[chunk];
    var seen = new HashSet<long>();
    var found = new List<string>();
    long chunks = 0, unreadable = 0, candidates = 0;

    for (long start = center - window; start < center + window; start += chunk)
    {
        chunks++;
        if (!reader.ReadBytes(start, buffer, chunk))
        {
            unreadable++;
            continue;
        }

        for (int i = 0; i + 8 <= chunk; i += 8)
        {
            long p = BitConverter.ToInt64(buffer, i);
            if (p is <= 0x10000 or >= MaxPtr || (p & 7) != 0 || (p >> 24) != prefix)
                continue;
            candidates++;

            // Class first: two reads reject nearly everything.
            long descriptor = reader.ReadInt64(p + table.InstanceClassDescriptor);
            if (descriptor is <= 0x10000 or >= MaxPtr)
                continue;

            string className = RbxInstance.ReadRbxString(reader,
                reader.ReadInt64(descriptor + table.InstanceClassName));
            if (className != "DataModel" || !seen.Add(p))
                continue;

            var inst = new RbxInstance(p, reader, table);
            var ws = inst.FindFirstChild("Workspace");
            found.Add($"0x{p:X} at 0x{start + i:X} '{inst.Name}' " +
                      $"workspace children={(ws?.GetChildren().Count ?? -1)}");
        }
    }

    Console.WriteLine($"  hunt: {chunks} chunk(s), {unreadable} unreadable, " +
                      $"{candidates} candidate(s), {found.Count} DataModel(s)");
    foreach (string line in found.Take(40))
        Console.WriteLine($"    {line}");
}

static float ImpliedFov(Zox.Core.Cheats.Mat4 view)
{
    var m = view.ToRowMajor();
    float scale = MathF.Max(MathF.Abs(m[5]), MathF.Abs(m[0]));
    return scale < 0.0001f ? 0f : 2f * MathF.Atan(1f / scale) * 180f / MathF.PI;
}

static Vec3 Normalise(Vec3 v)
{
    float len = v.Length;
    return len < 0.0001f ? v : new Vec3(v.X / len, v.Y / len, v.Z / len);
}

static float Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

// A rotation matrix: three unit rows, mutually perpendicular.
static bool IsRotation(IGameReader reader, long address, out Zox.Core.Cheats.Mat3 rotation)
{
    rotation = ProcessGameReader.ReadMat3(reader, address);
    if (!rotation.IsFinite)
        return false;

    var v = rotation.ToRowMajor();
    float L(int row) => MathF.Sqrt(v[row * 3] * v[row * 3] +
                                   v[row * 3 + 1] * v[row * 3 + 1] +
                                   v[row * 3 + 2] * v[row * 3 + 2]);

    float l0 = L(0), l1 = L(1), l2 = L(2);
    if (MathF.Abs(l0 - 1f) > 0.02f || MathF.Abs(l1 - 1f) > 0.02f ||
        MathF.Abs(l2 - 1f) > 0.02f)
        return false;

    float Dot(int a, int b) => v[a * 3] * v[b * 3] + v[a * 3 + 1] * v[b * 3 + 1] +
                              v[a * 3 + 2] * v[b * 3 + 2];

    return MathF.Abs(Dot(0, 1)) < 0.02f && MathF.Abs(Dot(0, 2)) < 0.02f &&
           MathF.Abs(Dot(1, 2)) < 0.02f;
}

static string Join(IEnumerable<string> items)
{
    var list = items.ToList();
    return list.Count == 0 ? "(none)" : string.Join(", ", list);
}

static void DumpChildren(string label, RbxInstance node, int max)
{
    var kids = node.GetChildren();
    Console.WriteLine($"  {label}: {kids.Count} child(ren)");
    foreach (var kid in kids.Take(max))
        Console.WriteLine($"    {kid.ClassName,-24} '{kid.Name}' 0x{kid.Address:X}");
}

// The decisive check: which field of a container actually points at an object
// of the class we expect. If the dump's offset is missing from this list, the
// offset is wrong for this build — that is the whole failure being diagnosed.
static string[] Scan(string className, RbxInstance container, IGameReader reader,
    CheatOffsetTable table, long from, long to)
{
    var hits = new List<string>();
    for (long off = from; off <= to; off += 8)
    {
        long p = reader.ReadInt64(container.Address + off);
        if (p is <= 0 or >= MaxPtr)
            continue;

        var inst = new RbxInstance(p, reader, table);
        if (!string.Equals(inst.ClassName, className, StringComparison.Ordinal))
            continue;

        hits.Add($"+{off}='{inst.Name}'");
    }
    return hits.ToArray();
}
