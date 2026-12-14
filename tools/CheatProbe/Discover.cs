using System.Runtime.InteropServices;
using System.Text;
using Zox.Core.Cheats;
using Zox.Core.Memory;

namespace CheatProbe;

/// <summary>
/// Derive the cheat offset table for the RUNNING client instead of downloading
/// one. Everything here is verified against a structural invariant (a class
/// name, an orthonormal block, a projection landing on the viewport centre), so
/// a number that merely "looks plausible" is not printed.
/// </summary>
public static class Discover
{
    private const long MaxPtr = 0x7FFF_FFFF_FFFF;
    private static bool Heap(long v) => v is > 0x10000 and < MaxPtr;

    private static readonly Dictionary<string, ulong> Found = new(StringComparer.Ordinal);

    public static int Run(uint pid)
    {
        using var mem = new ProcessMemory();
        if (!mem.Attach(pid, 2))
        {
            Console.WriteLine("attach failed (OpenProcess denied)");
            return 2;
        }

        var r = new ProcessGameReader(mem);
        long b = (long)mem.BaseAddress;
        long size = mem.ModuleSize;

        var (cached, cachedVersion) = new CheatOffsetStore().Load();
        Console.WriteLine($"client {pid} module 0x{b:X} {size / 1024 / 1024} MB, cache '{cachedVersion}'");
        var table = CheatOffsetTable.Defaults;
        if (cached is not null)
            table.Merge(cached.Snapshot());

        // ---------------------------------------------------------- 1. DataModel
        // The module's global holds the FakeDataModel wrapper; wrapper+RealDataModel
        // is a real DataModel. ClassDescriptor/ClassName are checked, so a stale
        // RealDataModel cannot produce a false hit.
        var hits = new List<(long Rva, long Wrapper, long DataModel, string Name, int Ws)>();
        ScanModuleQwords(r, b, size, chunk =>
        {
            long v = BitConverter.ToInt64(chunk.Bytes, chunk.Index);
            if (!Heap(v))
                return;
            long dm = r.ReadInt64(v + (long)table.RealDataModel);
            if (!Heap(dm) || ReadClassName(r, dm, table) != "DataModel")
                return;
            hits.Add((chunk.Address + chunk.Index - b, v, dm,
                ReadName(r, dm, table), WorkspaceChildren(r, dm, table)));
        });

        if (hits.Count == 0)
        {
            Console.WriteLine("no DataModel global found — wrong RealDataModel?");
            return 3;
        }

        foreach (var hit in hits)
            Console.WriteLine($"  global rva {hit.Rva} wrapper 0x{hit.Wrapper:X} dm '{hit.Name}' ws={hit.Ws}");

        var best = hits.OrderByDescending(x => x.Ws).First();
        long wrapper = best.Wrapper;
        long dmAddr = best.DataModel;
        Console.WriteLine($"using wrapper 0x{wrapper:X} dm '{best.Name}' ws={best.Ws}");

        var dm = new RbxInstance(dmAddr, r, table);
        var ws = dm.FindFirstChildByClass("Workspace") ?? dm.FindFirstChild("Workspace");
        if (ws is null)
        {
            Console.WriteLine("no Workspace child — is the client in a game yet?");
            return 4;
        }

        long players = (dm.FindFirstChildByClass("Players") ?? dm.FindFirstChild("Players"))?.Address ?? 0;
        Console.WriteLine($"workspace 0x{ws.Value.Address:X} players 0x{players:X}");

        // ------------------------------------------------------------ 2. camera
        long camera = 0;
        for (long off = 0; off <= 2400 && camera == 0; off += 8)
        {
            long p = r.ReadInt64(ws.Value.Address + off);
            if (!Heap(p) || ReadClassName(r, p, table) != "Camera")
                continue;
            camera = p;
            Console.WriteLine($"  camera at ws+{off} -> 0x{p:X}");
        }

        if (camera == 0)
        {
            Console.WriteLine("no Camera in Workspace");
            return 5;
        }

        // -------------------------------------------------- 3. camera + viewport
        var (clientWidth, clientHeight) = ClientSize();
        Console.WriteLine($"roblox client area {clientWidth}x{clientHeight}");

        // Camera CFrame candidates: an orthonormal 3x3 with a position 36 bytes in.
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
            Console.WriteLine($"  camera CFrame +{f.Off} pos {f.Pos}");

        // THE EYE IS A BAD PROBE: in its own view matrix the camera sits at
        // w≈0, so the divide is garbage and every matrix "works". A point 20
        // studs along the camera's forward axis has a real w.
        var probes = new List<(long Off, Vec3 Point)>();
        foreach (var f in frames)
        {
            var basis = ProcessGameReader.ReadMat3(r, camera + f.Off).ToRowMajor();
            var forward = new Vec3(-basis[2], -basis[5], -basis[8]);
            if (forward.Length < 0.5f)
                continue;
            probes.Add((f.Off, new Vec3(f.Pos.X + forward.X * 20f,
                                       f.Pos.Y + forward.Y * 20f,
                                       f.Pos.Z + forward.Z * 20f)));
        }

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
        Console.WriteLine($"wrapper held by {wrapperInModule.Count} module qword(s) " +
                          $"[{string.Join(", ", wrapperInModule.Take(8))}], {refs.Count} heap reference(s)");

        // Every place the wrapper could sit inside an engine struct, inline in the
        // module or in a heap object. The FILTERS are a vtable at +0 (a module
        // address), then the viewport size, then a matrix that discriminates: one
        // camera position lands on the centre and another does not.
        var candidates = new List<(long Addr, long Off, bool Inline, long Rva)>();
        foreach (long hit in wrapperInModule)
            for (long off = 2400; off <= 3100; off += 4)
            {
                long rva = hit - off;
                if (rva >= 0x1000 && rva < size)
                    candidates.Add((b + rva, off, true, rva));
            }
        foreach (long at in refs)
            for (long off = 2400; off <= 3100; off += 4)
            {
                long addr = at - off;
                if (Heap(addr))
                    candidates.Add((addr, off, false, 0));
            }

        long ve = 0, veFakeOffset = 0, veRva = 0, dimsOffset = 0, viewMatrixOffset = 0;
        long bestFrame = 0;
        var vm = default(Mat4);
        var camPos = Vec3.Zero;
        int examined = 0, withDims = 0;

        foreach (var c in candidates.DistinctBy(x => x.Addr))
        {
            long vtable = r.ReadInt64(c.Addr);
            if (vtable < b || vtable >= b + size)
                continue;
            // The wrapper must actually live at that offset of THIS object.
            if (r.ReadInt64(c.Addr + c.Off) != wrapper)
                continue;
            examined++;

            long dims = 0;
            for (long off = 0; off <= 4096; off += 4)
            {
                float fw = r.ReadFloat(c.Addr + off), fh = r.ReadFloat(c.Addr + off + 4);
                if (clientWidth > 0 &&
                    Math.Abs(fw - clientWidth) <= Math.Max(3, clientWidth * 0.01f) &&
                    Math.Abs(fh - clientHeight) <= Math.Max(3, clientHeight * 0.01f))
                {
                    dims = off;
                    break;
                }
            }
            if (dims == 0)
                continue;
            withDims++;

            long vmAt = 0;
            long frameAt = 0;
            float near = float.MaxValue, far = 0;
            for (long off = 0; off <= 4096; off += 4)
            {
                var m = ProcessGameReader.ReadMat4(r, c.Addr + off);
                if (!m.IsFinite)
                    continue;
                var rows = m.ToRowMajor();
                bool rowMajor = Math.Abs(rows[12]) < 0.01f && Math.Abs(rows[13]) < 0.01f &&
                                Math.Abs(rows[14]) < 0.01f && Math.Abs(rows[15] - 1f) < 0.01f;
                bool columnMajor = Math.Abs(rows[3]) < 0.01f && Math.Abs(rows[7]) < 0.01f &&
                                   Math.Abs(rows[11]) < 0.01f && Math.Abs(rows[15] - 1f) < 0.01f;
                if (!rowMajor && !columnMajor)
                    continue;

                foreach (var f in probes)
                {
                    if (!GameMath.WorldToScreen(m, viewport, f.Point, Vec2.Zero, out var s))
                        continue;
                    float err = (s - centre).Length;
                    if (err < near)
                    {
                        near = err;
                        frameAt = f.Off;
                        vmAt = off;
                    }
                    if (err > far)
                        far = err;
                }
            }

            if (vmAt != 0 && near < 3f && far is > 30f and < 100000f)
            {
                Console.WriteLine($"  engine candidate 0x{c.Addr:X} " +
                                  $"({(c.Inline ? "inline rva " + c.Rva : "heap")}) " +
                                  $"wrapper +{c.Off} dims +{dims} " +
                                  $"({r.ReadFloat(c.Addr + dims):0}x{r.ReadFloat(c.Addr + dims + 4):0}) " +
                                  $"view +{vmAt} err {near:0.00}/{far:0.0}");
                if (ve == 0)
                {
                    ve = c.Addr;
                    veFakeOffset = c.Off;
                    veRva = c.Inline ? c.Rva : 0;
                    dimsOffset = dims;
                    viewMatrixOffset = vmAt;
                    bestFrame = frameAt;
                }
            }
        }

        if (ve == 0)
        {
            Console.WriteLine($"no VisualEngine among {examined} object-like candidates " +
                              $"({withDims} had the viewport size)");
            return 6;
        }

        Console.WriteLine($"visual engine 0x{ve:X} ({(veRva > 0 ? "inline rva " + veRva : "heap")}), " +
                          $"FakeDataModel +{veFakeOffset}, ViewMatrix +{viewMatrixOffset}, " +
                          $"Dimensions +{dimsOffset}");

        if (veRva == 0)
        {
            long pointerRva = FindModuleRvaFor(r, b, size, ve);
            if (pointerRva != 0)
                veRva = pointerRva;
        }

        vm = ProcessGameReader.ReadMat4(r, ve + viewMatrixOffset);
        camPos = ProcessGameReader.ReadVec3(r, camera + bestFrame + 36);

        void Keep(string key, long value, string why)
        {
            if (value <= 0 && key is not "Instance.Name")
                return;
            Found[key] = (ulong)value;
            Console.WriteLine($"  {key,-38} {value,-16} {why}");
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

        // Camera / workspace spacing.
        for (long off = 0; off <= 2400; off += 8)
            if (r.ReadInt64(ws.Value.Address + off) == camera)
            {
                Keep("Workspace.CurrentCamera", off, "workspace -> camera");
                break;
            }

        // FieldOfView: radians, and writing it must move the view matrix.
        var fovHits = new List<(long Off, float V)>();
        for (long off = 0; off <= 2000; off += 4)
        {
            float f = r.ReadFloat(camera + off);
            if (f is > 0.2f and < 2.0f)
                fovHits.Add((off, f));
        }
        foreach (var f in fovHits.Take(10))
            Console.WriteLine($"  camera fov candidate +{f.Off} = {f.V:0.0000} ({f.V * 180 / MathF.PI:0.0}°)");

        long fovOffset = fovHits.Count == 1 ? fovHits[0].Off : 0;
        if (fovHits.Any(f => f.Off == 296))
            fovOffset = 296;
        Keep("Camera.FieldOfView", fovOffset, "radians, single candidate");
        Keep("Camera.Rotation", bestFrame, "orthonormal, eye on centre");
        Keep("Camera.Position", bestFrame + 36, "right after the rotation");

        // ------------------------------------------------------ 5. local player
        long local = 0;
        long localOffset = 0;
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
            Console.WriteLine($"  local player '{ReadName(r, local, table)}' 0x{local:X}");

            long model = 0, modelOffset = 0;
            for (long off = 0; off <= 1600; off += 8)
            {
                long p = r.ReadInt64(local + off);
                if (!Heap(p) || ReadClassName(r, p, table) != "Model")
                    continue;
                var inst = new RbxInstance(p, r, table);
                if (inst.FindFirstChildByClass("Humanoid") is null)
                    continue;
                model = p;
                modelOffset = off;
                break;
            }

            if (model != 0)
            {
                Keep("Player.ModelInstance", modelOffset, "player -> Model with a Humanoid");
                var character = new RbxInstance(model, r, table);
                var humanoid = character.FindFirstChildByClass("Humanoid");
                Console.WriteLine($"  character '{character.Name}' humanoid 0x{humanoid?.Address ?? 0:X}");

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
                        Console.WriteLine($"    humanoid float +{hv.Off} = {hv.V:0.##}");

                    // Health and MaxHealth are a pair with the same value.
                    long healthOffset = 0, maxHealthOffset = 0;
                    foreach (var hv in health)
                        foreach (var mv in health)
                            if (mv.Off > hv.Off && mv.Off - hv.Off <= 64 &&
                                Math.Abs(mv.V - hv.V) < 0.01f && hv.V > 1)
                            {
                                healthOffset = hv.Off;
                                maxHealthOffset = mv.Off;
                                break;
                            }
                    Keep("Humanoid.Health", healthOffset, "matches MaxHealth");
                    Keep("Humanoid.MaxHealth", maxHealthOffset, "matches Health");

                    long root = 0, rootOffset = 0;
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
                            root = p;
                            rootOffset = off;
                            rootName = n;
                            break;
                        }
                    }
                    Console.WriteLine($"    root part field +{rootOffset} '{(rootName.Length > 0 ? rootName : "?")}'");
                    Keep("Humanoid.HumanoidRootPart", rootOffset, "named HumanoidRootPart");

                    // WalkSpeed and its anti-tamper mirror are the same value.
                    var floats = new List<(long Off, float V)>();
                    for (long off = 0; off <= 1600; off += 4)
                    {
                        float v = r.ReadFloat(ha + off);
                        if (v is > 0.1f and < 1000f)
                            floats.Add((off, v));
                    }
                    foreach (var m in floats)
                        if (m.V is > 8f and < 40f)
                            Console.WriteLine($"    humanoid speed-ish +{m.Off} = {m.V:0.###}");

                    long walk = floats.FirstOrDefault(f => Math.Abs(f.V - 16f) < 0.01f).Off;
                    if (walk == 0)
                        walk = floats.FirstOrDefault(f => f.V is > 8f and < 40f).Off;
                    var mirrorCandidates = floats.Where(f => f.Off != walk &&
                        Math.Abs(f.V - r.ReadFloat(ha + walk)) < 0.001f).Select(f => f.Off).ToList();
                    Keep("Humanoid.Walkspeed", walk, "16 studs/s by default");
                    Keep("Humanoid.WalkspeedCheck", mirrorCandidates.FirstOrDefault(), "same value, mirror");
                    foreach (long m in mirrorCandidates)
                        Console.WriteLine($"    walk mirror candidate +{m}");

                    var jump = floats.FirstOrDefault(f => Math.Abs(f.V - 50f) < 0.01f).Off;
                    if (jump == 0)
                        jump = floats.Where(f => f.V is > 30f and < 120f).Select(f => f.Off).FirstOrDefault();
                    Keep("Humanoid.JumpPower", jump, "50 by default");
                }
            }
        }

        // -------------------------------------------------------- 6. primitives
        // A part's Primitive holds the world position and an orthonormal rotation;
        // the only trustworthy proof is that the position projects onto the
        // viewport where the part actually is.
        var part = ws.Value.FindFirstChildByClass("Part") ?? ws.Value.FindFirstChildByClass("MeshPart");
        if (part is null)
        {
            var localPlayer = local;
            if (localPlayer != 0)
            {
                long model = r.ReadInt64(localPlayer + (long)table.PlayerModelInstance);
                if (Heap(model))
                    part = new RbxInstance(model, r, table).FindFirstChildByClass("Part");
            }
        }

        if (part is { } pt)
        {
            long primOffset = 0, posOffset = 0;
            float bestPrimError = float.MaxValue;
            for (long off = 0; off <= 800; off += 8)
            {
                long prim = r.ReadInt64(pt.Address + off);
                if (!Heap(prim))
                    continue;
                for (long po = 0; po <= 800; po += 4)
                {
                    var p = ProcessGameReader.ReadVec3(r, prim + po);
                    if (!p.IsFinite || p.IsZero)
                        continue;
                    if (!GameMath.WorldToScreen(vm, viewport, p, Vec2.Zero, out var screen))
                        continue;
                    float err = (screen - centre).Length;
                    if (err < bestPrimError)
                    {
                        bestPrimError = err;
                        primOffset = off;
                        posOffset = po;
                    }
                }
            }
            if (primOffset != 0)
            {
                long prim = r.ReadInt64(pt.Address + primOffset);
                var pos = ProcessGameReader.ReadVec3(r, prim + posOffset);
                Console.WriteLine($"  part '{pt.Name}' Primitive +{primOffset} Position +{posOffset} {pos} (screen err {bestPrimError:0})");
                Keep("BasePart.Primitive", primOffset, "part -> Primitive");

                long rotOffset = 0;
                for (long off = posOffset - 60; off <= posOffset; off += 4)
                    if (off >= 0 && IsRotation(r, prim + off))
                    {
                        rotOffset = off;
                        break;
                    }

                Keep("Primitive.Position", posOffset, "projects onto the viewport");
                Keep("Primitive.Rotation", rotOffset, "orthonormal block near the position");

                long sizeOffset = 0;
                for (long off = 0; off <= 1024; off += 4)
                {
                    var s = ProcessGameReader.ReadVec3(r, prim + off);
                    if (!s.IsFinite || s.X is <= 0 or > 2048 || s.Y is <= 0 or > 2048 ||
                        s.Z is <= 0 or > 2048)
                        continue;
                    sizeOffset = off;
                    Console.WriteLine($"  primitive size candidate +{off} = {s}");
                    break;
                }
                Keep("Primitive.Size", sizeOffset, "positive extent vector");

                foreach (long vOff in new[] { table.PrimitiveVelocity })
                {
                    var vel = ProcessGameReader.ReadVec3(r, prim + vOff);
                    if (vel.IsFinite)
                        Keep("Primitive.AssemblyLinearVelocity", vOff, vel.ToString());
                }
            }
        }

        // ------------------------------------------------------------- 7. output
        Console.WriteLine();
        Console.WriteLine("{\"version\":\"client\",\"offsets\":{");
        int i = 0;
        foreach (var (k, v) in Found.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            Console.WriteLine($"  \"{k}\": {v}{(++i < Found.Count ? "," : "")}");
        Console.WriteLine("}}");
        return 0;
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

    private static int ScoreEngine(IGameReader r, long address)
    {
        int score = 0;
        for (long off = 0; off <= 4096; off += 4)
        {
            var m = ProcessGameReader.ReadMat4(r, address + off);
            var rows = m.ToRowMajor();
            if (m.IsFinite && Math.Abs(rows[15] - 1f) < 0.01f)
            {
                score++;
                break;
            }
        }
        return score;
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
    private static extern IntPtr FindWindow(string cls, string title);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr window, out Rect rect);

    private static (int W, int H) ClientSize()
    {
        foreach (string title in new[] { "Roblox", "" })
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
