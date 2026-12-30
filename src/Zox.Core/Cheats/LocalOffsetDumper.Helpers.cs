using System.Runtime.InteropServices;
using Zox.Core.Memory;

namespace Zox.Core.Cheats;

public static partial class LocalOffsetDumper
{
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

    private static bool IsRotation(IGameReader r, long address) =>
        IsRotationMatrix(ProcessGameReader.ReadMat3(r, address));

    /// <summary>Orthonormal 3x3 check: unit-length rows, pairwise orthogonal
    /// within 0.02. Pure over the matrix so the dumper's verification rule is
    /// unit-tested without a live process.</summary>
    internal static bool IsRotationMatrix(Mat3 m)
    {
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
}
