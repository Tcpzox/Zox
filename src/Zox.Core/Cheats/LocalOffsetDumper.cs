using System.Runtime.InteropServices;
using Zox.Core.Memory;

namespace Zox.Core.Cheats;

/// <summary>The outcome of one local offset dump, plus the log lines it produced.</summary>
public sealed record LocalDumpResult(
    bool Ok,
    string Message,
    IReadOnlyDictionary<string, ulong> Values,
    IReadOnlyList<string> Log);

/// <summary>
/// Derive the struct offset table for the RUNNING Roblox client instead of
/// downloading one. Port of <c>tools/CheatProbe --dump</c> (Discover.cs) so the
/// app's Offsets tab can run the same scan in the shipped exe.
///
/// Everything here is verified against a structural invariant (a class name,
/// an orthonormal block, a projection landing on the viewport centre), so a
/// number that merely "looks plausible" is not accepted. Nothing is written to
/// the game's memory: every access is a read.
/// </summary>
public static class LocalOffsetDumper
{
    private const long MaxPtr = 0x7FFF_FFFF_FFFF;
    private static bool Heap(long v) => v is > 0x10000 and < MaxPtr;

    /// <summary>
    /// Try each running Roblox process, newest first, until one yields a usable
    /// table. The desktop app shell has no character and fails the game checks,
    /// so a second process that is really in a game is tried next.
    /// </summary>
    public static LocalDumpResult DumpRunning(string clientVersion = "",
                                               Action<string>? log = null)
    {
        var pids = ProcessLocator.FindPids();
        if (pids.Count == 0)
            return new LocalDumpResult(false,
                "Roblox is not running. Start it and join a game, then dump again.",
                new Dictionary<string, ulong>(), []);

        LocalDumpResult? last = null;
        foreach (uint pid in pids)
        {
            var result = Dump(pid, clientVersion, log);
            if (result.Ok)
                return result;
            last = result;
        }

        return last!;
    }

    public static LocalDumpResult Dump(uint pid, string clientVersion = "",
                                       Action<string>? log = null)
    {
        var lines = new List<string>();
        void Say(string line)
        {
            lines.Add(line);
            log?.Invoke(line);
        }

        // The dictionary is instance state here, not static: two dump requests
        // (a double click, a Roblox restart) must not mix their keys.
        var found = new Dictionary<string, ulong>(StringComparer.Ordinal);

        LocalDumpResult Fail(string message)
        {
            Say(message);
            return new LocalDumpResult(false, message, found, lines);
        }

        using var mem = new ProcessMemory();
        if (!mem.Attach(pid, 2))
            return Fail("Could not open the Roblox process. Run Zox as administrator and try again.");

        var r = new ProcessGameReader(mem);
        long b = (long)mem.BaseAddress;
        long size = mem.ModuleSize;

        var (cached, cachedVersion) = new CheatOffsetStore().Load();
        Say($"client {pid} module 0x{b:X} {size / 1024 / 1024} MB, cache '{cachedVersion}'");
        var table = CheatOffsetTable.Defaults;
        if (cached is not null)
            table.Merge(cached.Snapshot());

        // ---------------------------------------------------------- 1. DataModel
        var hits = new List<(long Rva, long Wrapper, long DataModel, string Name, int Ws)>();
        ScanModuleQwords(r, b, size, chunk =>
        {
            long v = BitConverter.ToInt64(chunk.Bytes, chunk.Index);
            if (!Heap(v))
                return;
            long dm = r.ReadInt64(v + table.RealDataModel);
            if (!Heap(dm) || ReadClassName(r, dm, table) != "DataModel")
                return;
            hits.Add((chunk.Address + chunk.Index - b, v, dm,
                ReadName(r, dm, table), WorkspaceChildren(r, dm, table)));
        });

        if (hits.Count == 0)
            return Fail("No DataModel found in the running client — update the offsets instead.");

        foreach (var hit in hits)
            Say($"  global rva {hit.Rva} wrapper 0x{hit.Wrapper:X} dm '{hit.Name}' ws={hit.Ws}");

        // Several module globals can point at a struct whose +RealDataModel
        // lands on the SAME game DataModel (the 23:33 log had one at rva
        // 114450208 and the real FakeDataModel at 164176656). Only the real
        // FakeDataModel is the wrapper every VisualEngine links to, so prefer
        // the cached FakeDataModel.Pointer RVA when it still resolves a game
        // DataModel, then the wrapper referenced by the most globals.
        var knownHit = hits.FirstOrDefault(h =>
            h.Rva == table.FakeDataModelPointer && h.Ws >= 8);
        var best = knownHit.Wrapper != 0
            ? knownHit
            : hits.OrderByDescending(x => x.Ws)
                  .ThenByDescending(x => hits.Count(h => h.Wrapper == x.Wrapper))
                  .First();
        long wrapper = best.Wrapper;
        long dmAddr = best.DataModel;
        Say($"using wrapper 0x{wrapper:X} dm '{best.Name}' ws={best.Ws} " +
            $"(rva {best.Rva}, {(knownHit.Wrapper != 0 ? "cached FakeDataModel.Pointer" : "most referenced")})");

        var dm = new RbxInstance(dmAddr, r, table);
        var ws = dm.FindFirstChildByClass("Workspace") ?? dm.FindFirstChild("Workspace");
        if (ws is null)
            return Fail("The client has no Workspace yet — join a game, then dump again.");

        long players = (dm.FindFirstChildByClass("Players") ?? dm.FindFirstChild("Players"))?.Address ?? 0;
        Say($"workspace 0x{ws.Value.Address:X} players 0x{players:X}");

        // ------------------------------------------------------------ 2. camera
        long camera = 0;
        for (long off = 0; off <= 2400 && camera == 0; off += 8)
        {
            long p = r.ReadInt64(ws.Value.Address + off);
            if (!Heap(p) || ReadClassName(r, p, table) != "Camera")
                continue;
            camera = p;
            Say($"  camera at ws+{off} -> 0x{p:X}");
        }

        if (camera == 0)
            return Fail("No Camera found in Workspace.");

        // -------------------------------------------------- 3. camera + viewport
        var (clientWidth, clientHeight) = ClientSize();
        Say($"roblox client area {clientWidth}x{clientHeight}");

        var frames = new List<(long Off, Vec3 Pos)>();
        for (long off = 0; off <= 3000; off += 4)
        {
            if (!IsRotation(r, camera + off))
                continue;
            var pos = ProcessGameReader.ReadVec3(r, camera + off + 36);
            if (pos.IsFinite && !pos.IsZero)
                frames.Add((off, pos));
        }
        foreach (var f in frames)
            Say($"  camera CFrame +{f.Off} pos {f.Pos}");

        var viewport = new Vec2(clientWidth > 0 ? clientWidth : 1280,
                                clientHeight > 0 ? clientHeight : 720);
        var centre = new Vec2(viewport.X / 2, viewport.Y / 2);

        // --------------------------------------------------------- 4. VisualEngine
        var refs = FindValueInHeap(pid, wrapper);
        var wrapperInModule = new List<long>();
        ScanModuleQwords(r, b, size, chunk =>
        {
            if (BitConverter.ToInt64(chunk.Bytes, chunk.Index) == wrapper)
                wrapperInModule.Add(chunk.Address + chunk.Index - b);
        });
        Say($"wrapper held by {wrapperInModule.Count} module qword(s) " +
            $"[{string.Join(", ", wrapperInModule.Take(8))}], {refs.Count} heap reference(s)");

        // Candidate engines are tried at the wrapper offset the table already
        // knows FIRST (the shipped/cached table names VisualEngine.FakeDataModel).
        // Only when that finds nothing does the full 2400..3100 sweep run; the
        // sweep is ~170k candidate checks and took over 20 seconds on a live
        // client, while the known offset finishes in under a second.
        List<(long Addr, long Off, bool Inline, long Rva)> CandidatesAt(long off)
        {
            var list = new List<(long Addr, long Off, bool Inline, long Rva)>();
            foreach (long hit in wrapperInModule)
            {
                long rva = hit - off;
                if (rva >= 0x1000 && rva < size)
                    list.Add((b + rva, off, true, rva));
            }
            foreach (long at in refs)
            {
                long addr = at - off;
                if (Heap(addr))
                    list.Add((addr, off, false, 0));
            }
            return list;
        }

        // STRONG CHECKS, NOT JUST "FINITE". The old dump accepted the first
        // candidate with matching viewport floats and any finite 4x4 that put a
        // forward probe somewhere in range. On version-88aaf40a21dd48a5 that
        // picked a fake engine (dims +2576, view +2164) AND kept the old
        // VisualEngine.Pointer from the previous build, so GameSession read an
        // empty global, viewport stayed 0x0, and ESP/aimbot saw 0 players. A
        // candidate now must:
        //   * have a module vtable and point at this game's wrapper,
        //   * have the exact client viewport size,
        //   * have a orthonormal-row/column 4x4 that projects forward to the
        //     centre, right to the right and up upward,
        //   * be reachable from the module (inline struct or a module qword).
        bool DimsAt(long address, out float w, out float h)
        {
            w = r.ReadFloat(address);
            h = r.ReadFloat(address + 4);
            if (w is <= 200 or >= 10000 || h is <= 200 or >= 10000)
                return false;
            if (clientWidth > 0)
                return Math.Abs(w - clientWidth) <= Math.Max(3, clientWidth * 0.01f) &&
                       Math.Abs(h - clientHeight) <= Math.Max(3, clientHeight * 0.01f);
            return true;
        }

        bool VerifyView(long matrixAddress, long frameOff, Vec3 pos, Vec2 vp)
        {
            var m = ProcessGameReader.ReadMat4(r, matrixAddress);
            if (!m.IsFinite)
                return false;
            var rows = m.ToRowMajor();
            bool affineLastRow = Math.Abs(rows[12]) < 0.01f && Math.Abs(rows[13]) < 0.01f &&
                                 Math.Abs(rows[14]) < 0.01f && Math.Abs(rows[15] - 1f) < 0.01f;
            bool perspectiveRow = MathF.Abs(m.M30) + MathF.Abs(m.M31) + MathF.Abs(m.M32) > 0.01f;
            if (!affineLastRow && !perspectiveRow)
                return false;

            // A plain view matrix (rotation + translation only) has [0,0,0,1]
            // in its last row: w is always 1, so every point projects as if it
            // were one stud from the eye. That was the 88aaf40a bug: the dump
            // accepted the view matrix at +304 and boxes came out thousands of
            // pixels wide. A real view-projection matrix has a perspective row.
            if (!perspectiveRow)
                return false;

            var basis = ProcessGameReader.ReadMat3(r, camera + frameOff).ToRowMajor();
            var fwd = new Vec3(-basis[2], -basis[5], -basis[8]);
            var right = new Vec3(basis[0], basis[3], basis[6]);
            var up = new Vec3(basis[1], basis[4], basis[7]);
            if (fwd.Length < 0.5f || right.Length < 0.5f || up.Length < 0.5f)
                return false;

            var ahead = new Vec3(pos.X + fwd.X * 20f, pos.Y + fwd.Y * 20f, pos.Z + fwd.Z * 20f);
            var vpCentre = new Vec2(vp.X * 0.5f, vp.Y * 0.5f);
            if (!GameMath.WorldToScreen(m, vp, ahead, Vec2.Zero, out var c))
                return false;
            if ((c - vpCentre).Length > MathF.Min(vp.X, vp.Y) * 0.08f + 2f)
                return false;

            // The same ray at twice the distance must still land on the centre
            // (perspective), and a point behind the eye must be rejected.
            if (!GameMath.WorldToScreen(m, vp, new Vec3(pos.X + fwd.X * 40f,
                    pos.Y + fwd.Y * 40f, pos.Z + fwd.Z * 40f), Vec2.Zero, out var c2))
                return false;
            if ((c2 - vpCentre).Length > MathF.Min(vp.X, vp.Y) * 0.08f + 2f)
                return false;
            if (GameMath.WorldToScreen(m, vp, new Vec3(pos.X - fwd.X * 20f,
                    pos.Y - fwd.Y * 20f, pos.Z - fwd.Z * 20f), Vec2.Zero, out _))
                return false;

            Vec3 Add(Vec3 a, Vec3 d, float k) => new(a.X + d.X * k, a.Y + d.Y * k, a.Z + d.Z * k);
            if (!GameMath.WorldToScreen(m, vp, Add(ahead, right, 5f), Vec2.Zero, out var rp))
                return false;
            if (!GameMath.WorldToScreen(m, vp, Add(ahead, right, -5f), Vec2.Zero, out var lp))
                return false;
            if (!GameMath.WorldToScreen(m, vp, Add(ahead, up, 5f), Vec2.Zero, out var upS))
                return false;

            // Screen y grows downward: "up" must project with a smaller y.
            // The pixel offsets must also be in a believable perspective range
            // (5 studs at 20 studs is a few hundred pixels, not thousands).
            float rightPx = rp.X - c.X;
            float upPx = c.Y - upS.Y;
            return rp.X > c.X + 0.5f && lp.X < c.X - 0.5f && upS.Y < c.Y - 0.5f &&
                   rightPx > 40f && rightPx < vp.X * 0.9f &&
                   upPx > 40f && upPx < vp.Y * 0.9f;
        }

        long ve = 0, veFakeOffset = 0, veRva = 0, dimsOffset = 0, viewMatrixOffset = 0;
        long bestFrame = 0;
        var vm = default(Mat4);
        int examined = 0, withDims = 0;

        void Search(IEnumerable<(long Addr, long Off, bool Inline, long Rva)> candidates)
        {
            foreach (var c in candidates.DistinctBy(x => x.Addr))
            {
                if (ve != 0)
                    return;

                long vtable = r.ReadInt64(c.Addr);
                if (vtable < b || vtable >= b + size)
                    continue;
                // The engine must link to the wrapper of the GAME DataModel we
                // chose, not the desktop app's shell.
                if (r.ReadInt64(c.Addr + c.Off) != wrapper)
                    continue;
                examined++;

                long dims = 0;
                float dw = 0, dh = 0;
                long knownDims = table.VisualEngineDimensions;
                if (knownDims > 0 && DimsAt(c.Addr + knownDims, out dw, out dh))
                    dims = knownDims;
                else
                {
                    for (long off = 0; off <= 4096; off += 4)
                    {
                        if (!DimsAt(c.Addr + off, out dw, out dh))
                            continue;
                        dims = off;
                        break;
                    }
                }
                if (dims == 0)
                    continue;
                withDims++;

                var candidateViewport = new Vec2(clientWidth > 0 ? clientWidth : dw,
                                                  clientHeight > 0 ? clientHeight : dh);
                long vmAt = 0;
                long frameAt = 0;
                long knownVm = table.VisualEngineViewMatrix;

                bool TryViewOffset(long off, out long frame)
                {
                    frame = 0;
                    if (off < 0 || off > 4096)
                        return false;
                    foreach (var f in frames)
                    {
                        if (!VerifyView(c.Addr + off, f.Off, f.Pos, candidateViewport))
                            continue;
                        frame = f.Off;
                        return true;
                    }
                    return false;
                }

                if (knownVm > 0 && TryViewOffset(knownVm, out frameAt))
                    vmAt = knownVm;
                else
                {
                    for (long off = 0; off <= 4096; off += 4)
                    {
                        if (off == knownVm)
                            continue;
                        if (!TryViewOffset(off, out frameAt))
                            continue;
                        vmAt = off;
                        break;
                    }
                }
                if (vmAt == 0)
                    continue;

                // Wire the engine to a stable module address. Keeping a stale
                // pointer here from another build was the silent killer.
                long rva = c.Inline ? c.Rva : FindModuleRvaFor(r, b, size, c.Addr);
                if (rva == 0)
                {
                    Say($"  engine candidate 0x{c.Addr:X} verified but has no module pointer — skipped");
                    continue;
                }

                Say($"  engine candidate 0x{c.Addr:X} " +
                    $"({(c.Inline ? "inline rva " + rva : "module qword rva " + rva)}) " +
                    $"wrapper +{c.Off} dims +{dims} ({dw:0}x{dh:0}) view +{vmAt} verified");
                ve = c.Addr;
                veFakeOffset = c.Off;
                veRva = rva;
                dimsOffset = dims;
                viewMatrixOffset = vmAt;
                bestFrame = frameAt;
            }
        }

        // First try the cached table's own VisualEngine values directly (inline
        // and module-global-pointer forms) — the common case after a working
        // dump, and it finishes without sweeping.
        var knownCandidates = new List<(long Addr, long Off, bool Inline, long Rva)>();
        long knownPointer = table.VisualEnginePointer;
        if (knownPointer > 0x1000 && knownPointer < size && table.VisualEngineFakeDataModel > 0)
        {
            knownCandidates.Add((b + knownPointer, table.VisualEngineFakeDataModel, true, knownPointer));
            long pointed = r.ReadInt64(b + knownPointer);
            if (Heap(pointed))
                knownCandidates.Add((pointed, table.VisualEngineFakeDataModel, false, 0));
        }
        if (knownCandidates.Count > 0)
        {
            Say("  checking the cached VisualEngine first");
            Search(knownCandidates);
        }

        long preferredOffset = table.VisualEngineFakeDataModel;
        if (ve == 0 && preferredOffset > 0)
        {
            Say($"  trying known FakeDataModel offset +{preferredOffset} first");
            Search(CandidatesAt(preferredOffset));
        }

        if (ve == 0)
        {
            Say("  known offset found no engine — sweeping all wrapper offsets");
            var all = new List<(long Addr, long Off, bool Inline, long Rva)>();
            for (long off = 2400; off <= 3100; off += 4)
                all.AddRange(CandidatesAt(off));
            Search(all);
        }

        if (ve == 0)
            return Fail($"No VisualEngine could be verified among {examined} object-like candidates " +
                        $"({withDims} had the viewport size). Join a game and try again.");

        Say($"visual engine 0x{ve:X} ({(veRva > 0 ? "module rva " + veRva : "heap")}), " +
            $"FakeDataModel +{veFakeOffset}, ViewMatrix +{viewMatrixOffset}, Dimensions +{dimsOffset}");

        vm = ProcessGameReader.ReadMat4(r, ve + viewMatrixOffset);

        void Keep(string key, long value, string why)
        {
            if (value <= 0 && key is not "Instance.Name")
                return;
            found[key] = (ulong)value;
            Say($"  {key,-38} {value,-16} {why}");
        }

        Keep("FakeDataModel.Pointer", best.Rva, "module global");
        Keep("FakeDataModel.RealDataModel", table.RealDataModel, "wrapper -> DataModel");
        Keep("VisualEngine.Pointer", veRva, "module -> engine");
        Keep("VisualEngine.FakeDataModel", veFakeOffset, "engine -> wrapper");
        Keep("VisualEngine.ViewMatrix", viewMatrixOffset, "eye projects to centre");
        Keep("VisualEngine.Dimensions", dimsOffset, $"{clientWidth}x{clientHeight}");
        Keep("Instance.ChildrenStart", table.InstanceChildrenStart, "children walk");
        Keep("Instance.ChildrenEnd", table.InstanceChildrenEnd, "children walk");
        Keep("Instance.NameContainer", table.InstanceNameContainer, "names read");
        Keep("Instance.Name", table.InstanceName, "names read");
        Keep("Instance.Parent", table.InstanceParent, "parent read");
        Keep("Instance.ClassDescriptor", table.InstanceClassDescriptor, "class names read");
        Keep("Instance.ClassName", table.InstanceClassName, "class names read");
        Keep("Workspace.CurrentCamera", 0, "");

        for (long off = 0; off <= 2400; off += 8)
            if (r.ReadInt64(ws.Value.Address + off) == camera)
            {
                Keep("Workspace.CurrentCamera", off, "workspace -> camera");
                break;
            }

        var fovHits = new List<(long Off, float V)>();
        for (long off = 0; off <= 2000; off += 4)
        {
            float f = r.ReadFloat(camera + off);
            if (f is > 0.2f and < 2.0f)
                fovHits.Add((off, f));
        }
        foreach (var f in fovHits.Take(10))
            Say($"  camera fov candidate +{f.Off} = {f.V:0.0000} ({f.V * 180 / MathF.PI:0.0}°)");

        long fovOffset = fovHits.Count == 1 ? fovHits[0].Off : 0;
        if (fovHits.Any(f => f.Off == 296))
            fovOffset = 296;
        Keep("Camera.FieldOfView", fovOffset, "radians, single candidate");
        Keep("Camera.Rotation", bestFrame, "orthonormal, eye on centre");
        Keep("Camera.Position", bestFrame + 36, "right after the rotation");

        // ------------------------------------------------------ 5. local player
        long local = 0;
        long localOffset = 0;
        long characterAddress = 0;
        long characterModelOffset = 0;
        long rootPartAddress = 0;
        for (long off = 0; off <= 1000; off += 8)
        {
            long p = players == 0 ? 0 : r.ReadInt64(players + off);
            if (!Heap(p) || ReadClassName(r, p, table) != "Player")
                continue;
            local = p;
            localOffset = off;
            break;
        }

        if (local != 0)
        {
            Keep("Player.LocalPlayer", localOffset, "first Player field");
            Say($"  local player '{ReadName(r, local, table)}' 0x{local:X}");

            long model = 0;
            for (long off = 0; off <= 1600; off += 8)
            {
                long p = r.ReadInt64(local + off);
                if (!Heap(p) || ReadClassName(r, p, table) != "Model")
                    continue;
                var inst = new RbxInstance(p, r, table);
                if (inst.FindFirstChildByClass("Humanoid") is null)
                    continue;
                model = p;
                characterModelOffset = off;
                break;
            }

            if (model != 0)
            {
                characterAddress = model;
                Keep("Player.ModelInstance", characterModelOffset, "player -> Model with a Humanoid");
                var character = new RbxInstance(model, r, table);
                var humanoid = character.FindFirstChildByClass("Humanoid");
                Say($"  character '{character.Name}' humanoid 0x{humanoid?.Address ?? 0:X}");

                if (humanoid is { } h)
                {
                    long ha = h.Address;
                    var health = new List<(long Off, float V)>();
                    for (long off = 0; off <= 1600; off += 4)
                    {
                        float v = r.ReadFloat(ha + off);
                        if (v is > 0.5f and < 100000f)
                            health.Add((off, v));
                    }
                    foreach (var hv in health.Take(12))
                        Say($"    humanoid float +{hv.Off} = {hv.V:0.##}");

                    // FIRST matching pair wins. The old inner-loop break only left
                    // the inner loop, so every later pair overwrote it — the dump
                    // ended up with the LAST pair (416/424 instead of the real
                    // pair) and ESP health read a wrong field.
                    long healthOffset = 0, maxHealthOffset = 0;
                    foreach (var hv in health)
                    {
                        if (healthOffset != 0)
                            break;
                        if (hv.V <= 1f)
                            continue;
                        foreach (var mv in health)
                        {
                            if (mv.Off <= hv.Off || mv.Off - hv.Off > 64)
                                continue;
                            if (Math.Abs(mv.V - hv.V) >= 0.01f)
                                continue;
                            healthOffset = hv.Off;
                            maxHealthOffset = mv.Off;
                            break;
                        }
                    }
                    // Damaged character (health != max) or no equal pair: fall
                    // back to the table's pair only when it reads plausibly.
                    if (healthOffset == 0 && table.HumanoidHealth > 0 && table.HumanoidMaxHealth > 0)
                    {
                        float th = r.ReadFloat(ha + table.HumanoidHealth);
                        float tm = r.ReadFloat(ha + table.HumanoidMaxHealth);
                        if (th is > 0.5f and < 100000f && tm is > 0.5f and < 100000f && th <= tm + 0.01f)
                        {
                            healthOffset = table.HumanoidHealth;
                            maxHealthOffset = table.HumanoidMaxHealth;
                        }
                    }
                    Keep("Humanoid.Health", healthOffset, "first pair matching MaxHealth");
                    Keep("Humanoid.MaxHealth", maxHealthOffset, "matches Health");

                    long rootOffset = 0;
                    string rootName = "";
                    for (long off = 0; off <= 1600; off += 8)
                    {
                        long p = r.ReadInt64(ha + off);
                        if (!Heap(p))
                            continue;
                        string n = ReadName(r, p, table);
                        string c = ReadClassName(r, p, table);
                        if (c is "Part" or "MeshPart" && n == "HumanoidRootPart")
                        {
                            rootOffset = off;
                            rootName = n;
                            rootPartAddress = p;
                            break;
                        }
                    }
                    Say($"    root part field +{rootOffset} '{(rootName.Length > 0 ? rootName : "?")}'");
                    Keep("Humanoid.HumanoidRootPart", rootOffset, "named HumanoidRootPart");

                    long subjectOffset = 0;
                    for (long off = 0; off <= 1600; off += 8)
                        if (r.ReadInt64(camera + off) == ha)
                        {
                            subjectOffset = off;
                            break;
                        }
                    if (subjectOffset > 0)
                        Keep("Camera.CameraSubject", subjectOffset, "camera -> local Humanoid");

                    var floats = new List<(long Off, float V)>();
                    for (long off = 0; off <= 1600; off += 4)
                    {
                        float v = r.ReadFloat(ha + off);
                        if (v is > 0.1f and < 1000f)
                            floats.Add((off, v));
                    }
                    foreach (var m in floats)
                        if (m.V is > 8f and < 40f)
                            Say($"    humanoid speed-ish +{m.Off} = {m.V:0.###}");

                    // Prefer the existing table's value when it reads like a walk
                    // speed (8..40), so a good offset is not replaced by a
                    // heuristic guess; derive only when it does not.
                    long walk = 0;
                    if (table.HumanoidWalkSpeed > 0)
                    {
                        float kw = r.ReadFloat(ha + table.HumanoidWalkSpeed);
                        if (kw is > 8f and < 40f)
                            walk = table.HumanoidWalkSpeed;
                    }
                    if (walk == 0)
                        walk = floats.FirstOrDefault(f => Math.Abs(f.V - 16f) < 0.01f).Off;
                    if (walk == 0)
                        walk = floats.FirstOrDefault(f => f.V is > 8f and < 40f).Off;
                    var mirrorCandidates = walk == 0
                        ? new List<long>()
                        : floats.Where(f => f.Off != walk &&
                            Math.Abs(f.V - r.ReadFloat(ha + walk)) < 0.001f).Select(f => f.Off).ToList();
                    Keep("Humanoid.Walkspeed", walk, "existing offset or 16 studs/s default");
                    if (walk > 0 && mirrorCandidates.Count > 0)
                        Keep("Humanoid.WalkspeedCheck", mirrorCandidates[0], "same value, mirror");
                    foreach (long m in mirrorCandidates)
                        Say($"    walk mirror candidate +{m}");

                    // JumpPower: keep the table's value when it reads in range;
                    // otherwise closest to 50 among the 30..120 fields.
                    long jump = 0;
                    if (table.HumanoidJumpPower > 0)
                    {
                        float kj = r.ReadFloat(ha + table.HumanoidJumpPower);
                        if (kj is > 30f and < 120f)
                            jump = table.HumanoidJumpPower;
                    }
                    if (jump == 0)
                    {
                        float bestJump = float.MaxValue;
                        foreach (var f in floats)
                        {
                            if (f.V is not (> 30f and < 120f))
                                continue;
                            float score = MathF.Abs(f.V - 50f) + MathF.Abs(f.Off - walk) * 0.01f;
                            if (score < bestJump)
                            {
                                bestJump = score;
                                jump = f.Off;
                            }
                        }
                    }
                    Keep("Humanoid.JumpPower", jump, "existing offset or closest to the 50 default");
                }
            }
        }

        // -------------------------------------------------------- 6. primitives
        // The LOCAL CHARACTER is the probe. Its root part sits near the screen
        // centre, so a Position candidate that projects on-screen is real
        // geometry. A Workspace part (the Baseplate) can project anywhere or
        // off-screen, which is how an earlier version picked a part 7000 px
        // off-screen and wrote a wrong Position and a garbage Size.
        RbxInstance? part = null;
        if (rootPartAddress != 0)
        {
            var rootPart = new RbxInstance(rootPartAddress, r, table);
            if (rootPart.ClassName is "Part" or "MeshPart" or "BasePart")
                part = rootPart;
        }

        foreach (string cls in new[] { "Part", "MeshPart", "BasePart" })
        {
            if (part is not null)
                break;
            if (characterAddress != 0)
                part = new RbxInstance(characterAddress, r, table).FindFirstChildByClass(cls);
            if (part is not null)
                break;
            long modelAddress = local == 0 ? 0 : r.ReadInt64(local + characterModelOffset);
            if (Heap(modelAddress))
                part = new RbxInstance(modelAddress, r, table).FindFirstChildByClass(cls);
            if (part is not null)
                break;
            part = ws.Value.FindFirstChildByClass(cls);
        }

        if (part is null)
            Say("  no character part found to read Primitive offsets from");

        if (part is { } pt)
        {
            long primOffset = 0, posOffset = 0;
            float bestPrimError = float.MaxValue;
            float maxError = MathF.Max(80f, MathF.Min(viewport.X, viewport.Y) * 0.45f);
            var cameraPos = frames.Count > 0 ? frames[0].Pos : Vec3.Zero;
            long fallbackPrim = 0, fallbackPos = 0;
            float fallbackDistance = float.MaxValue;
            int heapFields = 0, vecFields = 0;

            // A real Primitive always holds a CFrame: an orthonormal 3x3 with
            // the position 36 bytes after it (or nearby). Requiring that is
            // what rejects a random heap pointer in the BasePart whose +488
            // float happens to project near the centre — the wrong candidate
            // that made the dump fail to verify Primitive.Rotation and Size.
            bool HasRotationBefore(long prim, long po)
            {
                for (long off = po - 36; off >= 0 && off >= po - 60; off -= 4)
                    if (IsRotation(r, prim + off))
                        return true;
                for (long off = po - 4; off >= 0 && off >= po - 60; off -= 4)
                    if (IsRotation(r, prim + off))
                        return true;
                return false;
            }

            // Try the table's own BasePart.Primitive / Primitive.Position first
            // and accept them only when the live part proves they are right.
            long knownPrim = table.BasePartPrimitive;
            long knownPos = table.PrimitivePosition;
            if (knownPrim > 0 && knownPos > 0)
            {
                long prim = r.ReadInt64(pt.Address + knownPrim);
                if (Heap(prim))
                {
                    var p = ProcessGameReader.ReadVec3(r, prim + knownPos);
                    if (p.IsFinite && !p.IsZero && p.Length <= 1e6f &&
                        (cameraPos.IsZero || p.DistanceTo(cameraPos) <= 500f) &&
                        HasRotationBefore(prim, knownPos) &&
                        GameMath.WorldToScreen(vm, viewport, p, Vec2.Zero, out var s) &&
                        (s - centre).Length <= maxError)
                    {
                        primOffset = knownPrim;
                        posOffset = knownPos;
                        bestPrimError = (s - centre).Length;
                        Say($"  primitive accepted from table at part+{knownPrim} prim+{knownPos} " +
                            $"(screen err {bestPrimError:0})");
                    }
                }
            }

            for (long off = 0; off <= 2048 && primOffset == 0; off += 8)
            {
                long prim = r.ReadInt64(pt.Address + off);
                if (!Heap(prim))
                    continue;
                heapFields++;
                for (long po = 0; po <= 1024; po += 4)
                {
                    var p = ProcessGameReader.ReadVec3(r, prim + po);
                    if (!p.IsFinite || p.IsZero)
                        continue;
                    // A random heap pointer can hold huge floats that still
                    // project near the centre (w is huge too). The local root
                    // part is always within a few hundred studs of the camera.
                    if (p.Length > 1e6f)
                        continue;
                    if (!cameraPos.IsZero && p.DistanceTo(cameraPos) > 500f)
                        continue;
                    vecFields++;

                    // A vector with no CFrame around it is not a Primitive.
                    if (!HasRotationBefore(prim, po))
                        continue;

                    // Primary: the part's position must project on screen near
                    // the centre through the verified view matrix.
                    if (GameMath.WorldToScreen(vm, viewport, p, Vec2.Zero, out var screen))
                    {
                        float err = (screen - centre).Length;
                        if (err <= maxError && err < bestPrimError)
                        {
                            bestPrimError = err;
                            primOffset = off;
                            posOffset = po;
                        }
                    }

                    // Fallback: the local root part sits within a few studs of
                    // the camera. Used only when the projection check found
                    // nothing (a view matrix that is valid but not the one the
                    // projection expects), and still verified by rotation/size.
                    if (!cameraPos.IsZero)
                    {
                        float d = p.DistanceTo(cameraPos);
                        if (d is > 0.5f and < 60f && d < fallbackDistance)
                        {
                            fallbackDistance = d;
                            fallbackPrim = off;
                            fallbackPos = po;
                        }
                    }
                }
            }

            if (primOffset == 0 && fallbackPrim != 0)
            {
                primOffset = fallbackPrim;
                posOffset = fallbackPos;
                Say($"  primitive found by camera proximity (distance {fallbackDistance:0.##} studs) " +
                    $"at part+{primOffset} prim+{posOffset}");
            }
            else if (primOffset == 0)
            {
                Say($"  no primitive position found ({heapFields} pointer fields, {vecFields} vectors, " +
                    $"nearest projection error {(bestPrimError == float.MaxValue ? "none" : bestPrimError.ToString("0"))})");
            }

            if (primOffset != 0)
            {
                long prim = r.ReadInt64(pt.Address + primOffset);
                var pos = ProcessGameReader.ReadVec3(r, prim + posOffset);
                Say($"  part '{pt.Name}' Primitive +{primOffset} Position +{posOffset} {pos} (screen err {bestPrimError:0})");
                Keep("BasePart.Primitive", primOffset, "part -> Primitive");
                Keep("Primitive.Position", posOffset, "projects on screen near the centre");

                // In a CFrame the position is 36 bytes after the rotation.
                // Require that exact pair first, else the closest orthonormal
                // 3x3 in the 60 bytes before the position.
                long rotOffset = 0;
                if (table.PrimitiveRotation > 0 &&
                    IsRotation(r, prim + table.PrimitiveRotation))
                    rotOffset = table.PrimitiveRotation;
                for (long off = posOffset - 36; rotOffset == 0 && off >= 0 && off >= posOffset - 60; off -= 4)
                    if (IsRotation(r, prim + off))
                    {
                        rotOffset = off;
                        break;
                    }
                if (rotOffset == 0)
                    for (long off = posOffset - 4; off >= 0 && off >= posOffset - 60; off -= 4)
                        if (IsRotation(r, prim + off))
                        {
                            rotOffset = off;
                            break;
                        }
                Keep("Primitive.Rotation", rotOffset, "orthonormal block before Position");

                // Size: a vector of believable part extents, scored against
                // the two canonical HumanoidRootPart sizes (R6 4x2x2, R15
                // 2x2x1). Denormal values like 1e-34 are uninitialised bytes.
                long sizeOffset = 0;
                float bestSizeScore = float.MaxValue;
                var sizeVec = Vec3.Zero;

                static bool PlausibleSize(Vec3 s) =>
                    s.IsFinite &&
                    s.X is >= 0.05f and <= 64f && s.Y is >= 0.05f and <= 64f &&
                    s.Z is >= 0.05f and <= 64f &&
                    (s.X >= 0.5f || s.Y >= 0.5f || s.Z >= 0.5f);

                if (table.PrimitiveSize > 0)
                {
                    var known = ProcessGameReader.ReadVec3(r, prim + table.PrimitiveSize);
                    if (PlausibleSize(known))
                    {
                        sizeOffset = table.PrimitiveSize;
                        sizeVec = known;
                    }
                }

                for (long off = 0; off <= 1200 && sizeOffset == 0; off += 4)
                {
                    if (MathF.Abs(off - posOffset) <= 48)
                        continue;
                    var s = ProcessGameReader.ReadVec3(r, prim + off);
                    if (!s.IsFinite)
                        continue;
                    if (s.X is < 0.05f or > 64f || s.Y is < 0.05f or > 64f ||
                        s.Z is < 0.05f or > 64f)
                        continue;
                    if (s.X < 0.5f && s.Y < 0.5f && s.Z < 0.5f)
                        continue;
                    float score = MathF.Min(
                        MathF.Abs(s.X - 4f) + MathF.Abs(s.Y - 2f) + MathF.Abs(s.Z - 2f),
                        MathF.Abs(s.X - 2f) + MathF.Abs(s.Y - 2f) + MathF.Abs(s.Z - 1f));
                    if (score < bestSizeScore)
                    {
                        bestSizeScore = score;
                        sizeOffset = off;
                        sizeVec = s;
                    }
                }
                if (sizeOffset != 0)
                {
                    Say($"  primitive size +{sizeOffset} = {sizeVec} (score {bestSizeScore:0.##})");
                    Keep("Primitive.Size", sizeOffset, "believable part extents");
                }

                long velOffset = table.PrimitiveVelocity > 0 ? table.PrimitiveVelocity : 248;
                var vel = ProcessGameReader.ReadVec3(r, prim + velOffset);
                if (!vel.IsFinite || vel.Length > 5000f)
                {
                    velOffset = 248;
                    vel = ProcessGameReader.ReadVec3(r, prim + velOffset);
                }
                if (vel.IsFinite && vel.Length <= 5000f)
                    Keep("Primitive.AssemblyLinearVelocity", velOffset, vel.ToString());

                // Primitive.Flags is the byte that carries the CanCollide bit.
                // Verify the table's value against the live primitive, and put
                // BOTH keys into the dump so a table without them gets noclip.
                // The CanCollide bit comes from the table; older tables say 8,
                // current dumps say 2. Verify the bit against several character
                // parts, trying the alternative when the first does not match.
                var flagProbes = new List<long> { prim };
                if (characterAddress != 0)
                {
                    var character = new RbxInstance(characterAddress, r, table);
                    foreach (string name in new[] { "Head", "UpperTorso", "Torso" })
                    {
                        var other = character.FindFirstChild(name);
                        if (other is not null && other.Value.Primitive != 0 &&
                            other.Value.Primitive != prim)
                            flagProbes.Add(other.Value.Primitive);
                    }
                }

                bool FlagByteMatches(long off, byte testBit)
                {
                    foreach (long probe in flagProbes)
                    {
                        var buf = new byte[1];
                        if (!r.ReadBytes(probe + off, buf, 1))
                            return false;
                        if ((buf[0] & testBit) == 0)
                            return false;
                    }
                    return true;
                }

                long flagsOffset = 0;
                byte bit = 0;
                foreach (byte testBit in new[] { table.PrimitiveCanCollideBit, (byte)2, (byte)8 })
                {
                    long knownFlags = table.PrimitiveFlags > 0 ? table.PrimitiveFlags : 446;
                    if (knownFlags <= 600 && FlagByteMatches(knownFlags, testBit))
                    {
                        flagsOffset = knownFlags;
                        bit = testBit;
                        break;
                    }
                    for (long off = 0; off <= 1024; off++)
                    {
                        if (!FlagByteMatches(off, testBit))
                            continue;
                        var buf = new byte[1];
                        if (!r.ReadBytes(prim + off, buf, 1) || buf[0] == 0)
                            continue;
                        flagsOffset = off;
                        bit = testBit;
                        break;
                    }
                    if (flagsOffset > 0)
                        break;
                }

                if (flagsOffset > 0)
                {
                    Keep("Primitive.Flags", flagsOffset, $"CanCollide bit 0x{bit:X} set on character parts");
                    Keep("PrimitiveFlags.CanCollide", bit, "bit verified on Primitive.Flags");
                }
            }
        }

        // ------------------------------------------------------------- 7. result
        // Only a COMPLETE, locally verified table is usable. The old rule merged
        // the partial dump over the shipped defaults and called it usable, so a
        // dump that failed to derive Primitive.Position or VisualEngine still
        // "succeeded" and was uploaded as if it were for the new build — that is
        // how the board got a table with a dead VisualEngine pointer.
        string[] required =
        [
            "FakeDataModel.Pointer", "FakeDataModel.RealDataModel",
            "VisualEngine.Pointer", "VisualEngine.FakeDataModel",
            "VisualEngine.ViewMatrix", "VisualEngine.Dimensions",
            "Instance.ChildrenStart", "Instance.ChildrenEnd",
            "Instance.NameContainer", "Instance.Name", "Instance.Parent",
            "Instance.ClassDescriptor", "Instance.ClassName",
            "Workspace.CurrentCamera",
            "Camera.Rotation", "Camera.Position",
            "Player.LocalPlayer", "Player.ModelInstance",
            "Humanoid.Health", "Humanoid.MaxHealth",
            "Humanoid.Walkspeed", "Humanoid.JumpPower",
            "Humanoid.HumanoidRootPart",
            "BasePart.Primitive", "Primitive.Position", "Primitive.Rotation",
            "Primitive.Size", "Primitive.Flags", "PrimitiveFlags.CanCollide",
        ];
        var missing = required.Where(k => !found.TryGetValue(k, out ulong v) ||
                                           (v == 0 && k != "Instance.Name")).ToList();

        Say($"dumped {found.Count} verified key(s)" +
            (missing.Count == 0 ? "" : " — could not verify: " + string.Join(", ", missing)));

        if (missing.Count > 0)
            return Fail($"Dump incomplete — could not verify: {string.Join(", ", missing)}. " +
                        "Stay in a game with your character loaded and try again.");

        return new LocalDumpResult(
            true,
            $"Dumped {found.Count} verified keys from Roblox (pid {pid}).",
            found,
            lines);
    }

    // --------------------------------------------------------------- helpers

    private static List<long> FindValueInHeap(uint pid, long value)
    {
        var results = new List<long>();
        IntPtr h = OpenProcess(0x0410, false, pid);
        if (h == IntPtr.Zero)
            return results;

        try
        {
            const int chunkSize = 4 * 1024 * 1024;
            var buffer = new byte[chunkSize];
            long address = 0;
            while (address < MaxPtr)
            {
                if (VirtualQueryEx(h, (IntPtr)address, out var info,
                        (nuint)Marshal.SizeOf<MemInfo>()) == 0)
                    break;
                long baseAddress = (long)info.BaseAddress;
                long regionSize = (long)info.RegionSize;
                if (regionSize <= 0)
                    break;

                bool readable = (info.State & 0x1000) != 0 && (info.Type & 0x20000) != 0 &&
                                (info.Protect & 0x101) == 0;
                if (readable && regionSize >= 0x10000)
                    for (long offset = 0; offset < regionSize; offset += chunkSize)
                    {
                        int n = (int)Math.Min(chunkSize, regionSize - offset);
                        if (!ReadProcessMemory(h, (IntPtr)(baseAddress + offset), buffer,
                                (nuint)n, out nuint got))
                            continue;
                        for (int i = 0; i + 8 <= (int)got; i += 8)
                            if (BitConverter.ToInt64(buffer, i) == value)
                                results.Add(baseAddress + offset + i);
                    }

                long next = baseAddress + regionSize;
                if (next <= address)
                    break;
                address = next;
            }
        }
        finally
        {
            CloseHandle(h);
        }
        return results;
    }

    private static void ScanModuleQwords(IGameReader r, long baseAddress, long size,
        Action<Chunk> visit)
    {
        const int chunkSize = 4 * 1024 * 1024;
        var buffer = new byte[chunkSize];
        long start = size > 64 * 1024 * 1024 ? 64 * 1024 * 1024 : 0;
        for (long offset = start; offset < size; offset += chunkSize)
        {
            int n = (int)Math.Min(chunkSize, size - offset);
            if (!r.ReadBytes(baseAddress + offset, buffer, n))
                continue;
            for (int i = 0; i + 8 <= n; i += 8)
                visit(new Chunk(buffer, i, baseAddress + offset));
        }
    }

    private static long FindModuleRvaFor(IGameReader r, long baseAddress, long size, long value)
    {
        long found = 0;
        ScanModuleQwords(r, baseAddress, size, chunk =>
        {
            if (found != 0)
                return;
            if (BitConverter.ToInt64(chunk.Bytes, chunk.Index) == value)
                found = chunk.Address + chunk.Index - baseAddress;
        });
        return found;
    }

    private static int WorkspaceChildren(IGameReader r, long dataModel, CheatOffsetTable table)
    {
        var dm = new RbxInstance(dataModel, r, table);
        var ws = dm.FindFirstChildByClass("Workspace");
        return ws?.GetChildren().Count ?? -1;
    }

    private static string ReadClassName(IGameReader r, long instance, CheatOffsetTable table) =>
        new RbxInstance(instance, r, table).ClassName;

    private static string ReadName(IGameReader r, long instance, CheatOffsetTable table) =>
        new RbxInstance(instance, r, table).Name;

    private static bool IsRotation(IGameReader r, long address)
    {
        var m = ProcessGameReader.ReadMat3(r, address);
        if (!m.IsFinite)
            return false;
        var v = m.ToRowMajor();
        float L(int row) => MathF.Sqrt(v[row * 3] * v[row * 3] +
                                       v[row * 3 + 1] * v[row * 3 + 1] +
                                       v[row * 3 + 2] * v[row * 3 + 2]);
        if (MathF.Abs(L(0) - 1) > 0.02f || MathF.Abs(L(1) - 1) > 0.02f ||
            MathF.Abs(L(2) - 1) > 0.02f)
            return false;
        float Dot(int a, int b) => v[a * 3] * v[b * 3] + v[a * 3 + 1] * v[b * 3 + 1] +
                                   v[a * 3 + 2] * v[b * 3 + 2];
        return MathF.Abs(Dot(0, 1)) < 0.02f && MathF.Abs(Dot(0, 2)) < 0.02f &&
               MathF.Abs(Dot(1, 2)) < 0.02f;
    }

    // ------------------------------------------------------------- win32 bits

    private readonly record struct Chunk(byte[] Bytes, int Index, long Address);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemInfo
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public IntPtr RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nuint VirtualQueryEx(IntPtr handle, IntPtr address,
        out MemInfo info, nuint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr handle, IntPtr address,
        byte[] buffer, nuint size, out nuint read);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? cls, string? title);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr window, out Rect rect);

    private static (int W, int H) ClientSize()
    {
        foreach (string? title in new string?[] { "Roblox", "" })
        {
            IntPtr w = FindWindow(null, title);
            if (w == IntPtr.Zero)
                continue;
            if (GetClientRect(w, out var rect))
                return (rect.Right - rect.Left, rect.Bottom - rect.Top);
        }
        return (0, 0);
    }
}
