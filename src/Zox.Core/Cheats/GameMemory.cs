using System.Buffers;
using System.Text;
using Zox.Core.Memory;

namespace Zox.Core.Cheats;

/// <summary>
/// The reads and writes the memory features need, behind an interface.
///
/// The point is testability: <see cref="RbxInstance"/> and the player/ESP
/// builders can be driven by a dictionary-backed fake that replays a recorded
/// object tree, so the tree walking and the projection math are exercised
/// without a running Roblox. <see cref="ProcessGameReader"/> is the only
/// implementation that touches a real process.
/// </summary>
public interface IGameReader
{
    long ReadInt64(long address);
    int ReadInt32(long address);
    float ReadFloat(long address);
    bool ReadBytes(long address, byte[] buffer, int count);
    bool WriteBytes(long address, ReadOnlySpan<byte> data);
}

/// <summary>
/// <see cref="IGameReader"/> over a <see cref="ProcessMemory"/> handle.
///
/// Reads go through a thread-static scratch buffer: the ESP and the aimbot
/// together issue thousands of small reads per second, and a fresh byte[8] per
/// read is garbage-collector pressure inside a 1–16 ms loop.
/// </summary>
public sealed class ProcessGameReader : IGameReader
{
    [ThreadStatic] private static byte[]? _scratch;

    private readonly ProcessMemory _memory;

    public ProcessGameReader(ProcessMemory memory) =>
        _memory = memory ?? throw new ArgumentNullException(nameof(memory));

    private static byte[] Scratch() => _scratch ??= new byte[64];

    public long ReadInt64(long address)
    {
        var buf = Scratch();
        return _memory.ReadInto((nuint)address, buf, 8)
            ? BitConverter.ToInt64(buf, 0)
            : 0;
    }

    public int ReadInt32(long address)
    {
        var buf = Scratch();
        return _memory.ReadInto((nuint)address, buf, 4)
            ? BitConverter.ToInt32(buf, 0)
            : 0;
    }

    public float ReadFloat(long address)
    {
        var buf = Scratch();
        return _memory.ReadInto((nuint)address, buf, 4)
            ? BitConverter.ToSingle(buf, 0)
            : 0f;
    }

    public bool ReadBytes(long address, byte[] buffer, int count) =>
        _memory.ReadInto((nuint)address, buffer, count);

    public bool WriteBytes(long address, ReadOnlySpan<byte> data) =>
        _memory.Write((nuint)address, data);

    // ------------------------------------------------------------ structs

    /// <summary>Read a <see cref="Vec3"/> (12 bytes).</summary>
    public static Vec3 ReadVec3(IGameReader reader, long address)
    {
        var buf = ArrayPool<byte>.Shared.Rent(12);
        try
        {
            if (!reader.ReadBytes(address, buf, 12))
                return Vec3.Zero;
            return new Vec3(
                BitConverter.ToSingle(buf, 0),
                BitConverter.ToSingle(buf, 4),
                BitConverter.ToSingle(buf, 8));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf);
        }
    }

    /// <summary>Read a <see cref="Mat3"/> (36 bytes, row-major).</summary>
    public static Mat3 ReadMat3(IGameReader reader, long address)
    {
        var buf = ArrayPool<byte>.Shared.Rent(36);
        try
        {
            if (!reader.ReadBytes(address, buf, 36))
                return Mat3.Identity;

            var values = new float[9];
            for (int i = 0; i < 9; i++)
                values[i] = BitConverter.ToSingle(buf, i * 4);
            return Mat3.FromRowMajor(values);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf);
        }
    }

    /// <summary>Read a <see cref="Mat4"/> (64 bytes, row-major).</summary>
    public static Mat4 ReadMat4(IGameReader reader, long address)
    {
        var buf = ArrayPool<byte>.Shared.Rent(64);
        try
        {
            if (!reader.ReadBytes(address, buf, 64))
                return default;

            var values = new float[16];
            for (int i = 0; i < 16; i++)
                values[i] = BitConverter.ToSingle(buf, i * 4);
            return Mat4.FromRowMajor(values);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf);
        }
    }

    /// <summary>Write a <see cref="Vec3"/>.</summary>
    public static bool WriteVec3(IGameReader reader, long address, Vec3 value)
    {
        var buf = new byte[12];
        BitConverter.TryWriteBytes(buf.AsSpan(0), value.X);
        BitConverter.TryWriteBytes(buf.AsSpan(4), value.Y);
        BitConverter.TryWriteBytes(buf.AsSpan(8), value.Z);
        return reader.WriteBytes(address, buf);
    }

    /// <summary>Write a <see cref="Mat3"/> (36 bytes, row-major) — the one
    /// write the aimbot makes.</summary>
    public static bool WriteMat3(IGameReader reader, long address, in Mat3 value)
    {
        var buf = new byte[36];
        var values = value.ToRowMajor();
        for (int i = 0; i < 9; i++)
            BitConverter.TryWriteBytes(buf.AsSpan(i * 4), values[i]);
        return reader.WriteBytes(address, buf);
    }

    /// <summary>Write a float.</summary>
    public static bool WriteFloat(IGameReader reader, long address, float value)
    {
        var buf = new byte[4];
        BitConverter.TryWriteBytes(buf, value);
        return reader.WriteBytes(address, buf);
    }
}

/// <summary>
/// One node of Roblox's live object graph, as an address plus the offsets
/// needed to read it. Nothing here calls into Roblox — it is the same tree the
/// engine itself has, read by hand.
/// </summary>
public readonly struct RbxInstance
{
    /// <summary>Ten thousand children is already absurd; a vector claiming more
    /// is a torn read, and walking it would read the address space.</summary>
    private const long MaxChildrenBytes = 160_000;

    /// <summary>Children are 16-byte records; the first 8 bytes are the pointer.</summary>
    private const int ChildStride = 16;

    private readonly IGameReader _mem;
    private readonly CheatOffsetTable _off;

    public RbxInstance(long address, IGameReader mem, CheatOffsetTable offsets)
    {
        Address = address;
        _mem = mem;
        _off = offsets;
    }

    public long Address { get; }

    public bool IsValid => Address != 0 && _mem is not null;

    /// <summary>Pointer stored at <paramref name="offset"/> inside this object.</summary>
    public long ReadPointer(long offset) =>
        IsValid ? _mem.ReadInt64(Address + offset) : 0;

    public long Primitive
    {
        get
        {
            long prim = ReadPointer(_off.BasePartPrimitive);
            // The primitive pointer is a heap address, not an offset: reject the
            // two sentinels that mean "not a BasePart" before dereferencing it.
            return prim is > 0 and < 0x7FFF_FFFF_FFFF ? prim : 0;
        }
    }

    public Vec3 Position
    {
        get
        {
            long prim = Primitive;
            return prim == 0 ? Vec3.Zero
                : ProcessGameReader.ReadVec3(_mem, prim + _off.PrimitivePosition);
        }
    }

    public Vec3 Size
    {
        get
        {
            long prim = Primitive;
            return prim == 0 ? Vec3.Zero
                : ProcessGameReader.ReadVec3(_mem, prim + _off.PrimitiveSize);
        }
    }

    public Vec3 Velocity
    {
        get
        {
            long prim = Primitive;
            return prim == 0 ? Vec3.Zero
                : ProcessGameReader.ReadVec3(_mem, prim + _off.PrimitiveVelocity);
        }
    }

    /// <summary>
    /// The instance's Name. Roblox keeps it behind a container pointer, with a
    /// direct pointer as a fallback; a read that fails on both is "unknown"
    /// rather than an exception, because a character is a live object that can
    /// be destroyed between two reads.
    /// </summary>
    public string Name
    {
        get
        {
            if (!IsValid)
                return "unknown";

            // THE NAME IS ONE POINTER DEEPER IN SOME BUILDS, NOT OTHERS.
            // Measured on version-a6be0dc9d0dd480e: [Instance + 104] points
            // STRAIGHT AT the name string, and adding the dump's Name offset
            // (8) reads the string eight bytes late — which produced the tail
            // of a name ("e" for Workspace, "rovider" for ContentProvider).
            // Both shapes are tried, and the one whose length and characters
            // are actually text wins; a wrong address fails validation instead
            // of returning a confident-looking fragment.
            long container = ReadPointer(_off.InstanceNameContainer);
            if (container != 0)
            {
                foreach (long at in new[] { container + _off.InstanceName, container })
                {
                    string s = ReadRbxString(_mem, at);
                    if (IsUsableName(s))
                        return s;
                }
            }

            long direct = ReadPointer(_off.InstanceName);
            if (direct != 0)
            {
                string s = ReadRbxString(_mem, direct);
                if (IsUsableName(s))
                    return s;
            }

            return "unknown";
        }
    }

    /// <summary>
    /// The class name, read out of the class descriptor pointer. This is how
    /// "Workspace", "Players" and "Humanoid" are found — by class, never by a
    /// hard-coded child index.
    /// </summary>
    public string ClassName
    {
        get
        {
            if (!IsValid)
                return "Unknown";

            long descriptor = ReadPointer(_off.InstanceClassDescriptor);
            if (descriptor == 0)
                return "Unknown";

            long str = _mem.ReadInt64(descriptor + _off.InstanceClassName);
            if (str == 0)
                return "Unknown";

            return ReadRbxString(_mem, str);
        }
    }

    public List<RbxInstance> GetChildren()
    {
        var list = new List<RbxInstance>();
        if (!IsValid)
            return list;

        // Two attempts: a vector can be torn mid-resize, and the second read a
        // fraction of a millisecond later almost always lands whole.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            long vector = ReadPointer(_off.InstanceChildrenStart);
            if (vector == 0)
                continue;

            long begin = _mem.ReadInt64(vector);
            long end = _mem.ReadInt64(vector + _off.InstanceChildrenEnd);
            if (begin == 0 || end <= begin)
                continue;

            long byteLength = end - begin;
            if (byteLength > MaxChildrenBytes || byteLength % ChildStride != 0)
                continue;

            var buffer = new byte[byteLength];
            if (!_mem.ReadBytes(begin, buffer, (int)byteLength))
                continue;

            int count = (int)(byteLength / ChildStride);
            list.Capacity = Math.Max(list.Capacity, count);
            for (int i = 0; i < count; i++)
            {
                long child = BitConverter.ToInt64(buffer, i * ChildStride);
                if (child is > 0 and < 0x7FFF_FFFF_FFFF)
                    list.Add(new RbxInstance(child, _mem, _off));
            }
            return list;
        }

        return list;
    }

    public RbxInstance? FindFirstChild(string name)
    {
        foreach (var child in GetChildren())
        {
            if (string.Equals(child.Name, name, StringComparison.Ordinal))
                return child;
        }
        return null;
    }

    public RbxInstance? FindFirstChildByClass(string className)
    {
        foreach (var child in GetChildren())
        {
            if (string.Equals(child.ClassName, className, StringComparison.Ordinal))
                return child;
        }
        return null;
    }

    /// <summary>
    /// A name is text. Control characters mean the address was wrong (a string
    /// read eight bytes late is full of NULs), so they are rejected rather than
    /// shown as a name.
    /// </summary>
    private static bool IsUsableName(string? s)
    {
        if (string.IsNullOrEmpty(s) || s == "unknown")
            return false;

        foreach (char c in s)
        {
            if (char.IsControl(c))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Roblox's string type: <c>[i32 length @ +16][data]</c>. Strings shorter
    /// than 16 characters live inline at the object's start; longer ones keep
    /// their characters behind a pointer at +0. Reading a long string as if it
    /// were inline yields pointer bytes, not text.
    /// </summary>
    public static string ReadRbxString(IGameReader mem, long address)
    {
        if (address == 0)
            return "unknown";

        int length = mem.ReadInt32(address + 16);
        if (length is > 0 and <= 255)
        {
            long dataAddress = length >= 16 ? mem.ReadInt64(address) : address;
            if (dataAddress is > 0 and < 0x7FFF_FFFF_FFFF)
            {
                var buffer = new byte[length];
                if (mem.ReadBytes(dataAddress, buffer, length))
                {
                    string s = Encoding.UTF8.GetString(buffer, 0, length);
                    if (IsUsableName(s))
                        return s;
                }
            }

            // A believable length over text that is not text means this is not
            // a string object. Do NOT fall through to the C-string guess: it
            // would happily return a one-letter fragment of whatever bytes are
            // here, which is exactly the bug this guard exists for.
            return "unknown";
        }

        // Fallback: a plain NUL-terminated char buffer (only when there is no
        // length field at +16 at all).
        var raw = new byte[256];
        if (mem.ReadBytes(address, raw, raw.Length) && raw[0] != 0)
        {
            int n = 0;
            while (n < raw.Length && raw[n] != 0)
                n++;
            if (n > 0)
            {
                string s = Encoding.UTF8.GetString(raw, 0, n);
                if (IsUsableName(s))
                    return s;
            }
        }

        return "unknown";
    }
}
