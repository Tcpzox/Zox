using System.Text;
using Zox.Core.Cheats;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// The instance walker, driven by a fake address space.
///
/// This is the only way to test the tree read without a live client: the fake
/// lays out memory exactly as the offsets describe it (name container, class
/// descriptor, 16-byte children records), so a mistake in WHICH pointer is
/// chased shows up here instead of as a wrong name in a live game.
/// </summary>
public class InstanceWalkerTests
{
    private sealed class FakeMemory : IGameReader
    {
        private readonly Dictionary<long, byte[]> _blocks = new();
        private long _next = 0x1000_0000;

        public long Allocate(int size)
        {
            long address = _next;
            _blocks[address] = new byte[Math.Max(size, 8)];
            _next += 0x1000;
            return address;
        }

        public void Put(long address, byte[] data)
        {
            var located = Locate(address);
            Assert.True(located is not null, $"no block at 0x{address:X}");
            var (block, offset) = located!.Value;
            Assert.True(offset + data.Length <= block.Length);
            Buffer.BlockCopy(data, 0, block, offset, data.Length);
        }

        public void Int64(long address, long value) =>
            Put(address, BitConverter.GetBytes(value));

        public void Int32(long address, int value) =>
            Put(address, BitConverter.GetBytes(value));

        public void Vec3(long address, float x, float y, float z)
        {
            Put(address, BitConverter.GetBytes(x));
            Put(address + 4, BitConverter.GetBytes(y));
            Put(address + 8, BitConverter.GetBytes(z));
        }

        /// <summary>Roblox string: chars inline, length at +16.</summary>
        public long String(string text)
        {
            long address = Allocate(64);
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            Put(address, bytes);
            Int32(address + 16, bytes.Length);
            return address;
        }

        public bool ReadBytes(long address, byte[] buffer, int count)
        {
            var located = Locate(address);
            if (located is null)
                return false;

            var (block, offset) = located.Value;
            if (offset + count > block.Length)
                return false;

            Buffer.BlockCopy(block, offset, buffer, 0, count);
            return true;
        }

        public long ReadInt64(long address)
        {
            var buffer = new byte[8];
            return ReadBytes(address, buffer, 8) ? BitConverter.ToInt64(buffer) : 0;
        }

        public int ReadInt32(long address)
        {
            var buffer = new byte[4];
            return ReadBytes(address, buffer, 4) ? BitConverter.ToInt32(buffer) : 0;
        }

        public float ReadFloat(long address)
        {
            var buffer = new byte[4];
            return ReadBytes(address, buffer, 4) ? BitConverter.ToSingle(buffer) : 0f;
        }

        public bool WriteBytes(long address, ReadOnlySpan<byte> data)
        {
            Put(address, data.ToArray());
            return true;
        }

        private (byte[] Block, int Offset)? Locate(long address)
        {
            foreach (var (start, block) in _blocks)
            {
                if (address >= start && address < start + block.Length)
                    return (block, (int)(address - start));
            }
            return null;
        }
    }

    private static long BuildInstance(FakeMemory memory, string name, string className,
        params long[] children)
    {
        // Big enough that the deepest offset (BasePart.Primitive at +392)
        // falls inside the fake block.
        long address = memory.Allocate(512);

        // The name lives INLINE at container + 8 — the container is not a
        // pointer to the string, it holds it.
        long container = memory.Allocate(64);
        byte[] nameBytes = Encoding.UTF8.GetBytes(name);
        memory.Put(container + 8, nameBytes);
        memory.Int32(container + 8 + 16, nameBytes.Length);
        memory.Int64(address + 112, container);

        long descriptor = memory.Allocate(32);
        long classObject = memory.String(className);
        memory.Int64(descriptor + 8, classObject);
        memory.Int64(address + 24, descriptor);

        long vector = memory.Allocate(64);
        long begin = memory.Allocate(Math.Max(16, children.Length * 16));
        memory.Int64(vector, begin);
        memory.Int64(vector + 8, begin + children.Length * 16);
        for (int i = 0; i < children.Length; i++)
            memory.Int64(begin + i * 16, children[i]);
        memory.Int64(address + 120, vector);

        return address;
    }

    [Fact]
    public void Name_and_class_name_are_read_through_their_containers()
    {
        var memory = new FakeMemory();
        long address = BuildInstance(memory, "Workspace", "Workspace");

        var instance = new RbxInstance(address, memory, CheatOffsetTable.Defaults);

        Assert.Equal("Workspace", instance.Name);
        Assert.Equal("Workspace", instance.ClassName);
    }

    [Fact]
    public void Children_are_read_as_sixteen_byte_records()
    {
        var memory = new FakeMemory();

        long first = BuildInstance(memory, "Players", "Players");
        long second = BuildInstance(memory, "Lighting", "Lighting");
        long parent = BuildInstance(memory, "DataModel", "DataModel", first, second);

        var children = new RbxInstance(parent, memory, CheatOffsetTable.Defaults).GetChildren();

        Assert.Equal(2, children.Count);
        Assert.Contains(children, c => c.Name == "Players");
        Assert.Contains(children, c => c.Name == "Lighting");
    }

    [Fact]
    public void A_child_can_be_found_by_class_without_knowing_its_index()
    {
        var memory = new FakeMemory();

        long humanoid = BuildInstance(memory, "Humanoid", "Humanoid");
        long model = BuildInstance(memory, "Character", "Model",
            BuildInstance(memory, "Head", "Part"), humanoid);

        var found = new RbxInstance(model, memory, CheatOffsetTable.Defaults)
            .FindFirstChildByClass("Humanoid");

        Assert.NotNull(found);
        Assert.Equal(humanoid, found!.Value.Address);
    }

    [Fact]
    public void A_part_position_comes_from_its_primitive()
    {
        var memory = new FakeMemory();
        long part = BuildInstance(memory, "Head", "Part");

        long primitive = memory.Allocate(512);
        memory.Int64(part + 392, primitive);
        memory.Vec3(primitive + 236, 10f, 20f, 30f);
        memory.Vec3(primitive + 444, 1f, 1f, 1f);

        var instance = new RbxInstance(part, memory, CheatOffsetTable.Defaults);

        Assert.Equal(new Vec3(10, 20, 30), instance.Position);
        Assert.Equal(new Vec3(1, 1, 1), instance.Size);
    }

    [Fact]
    public void A_missing_primitive_reads_as_no_position_instead_of_dereferencing_zero()
    {
        var memory = new FakeMemory();
        long part = BuildInstance(memory, "Part", "Part");

        var instance = new RbxInstance(part, memory, CheatOffsetTable.Defaults);

        Assert.Equal(0, instance.Primitive);
        Assert.Equal(Vec3.Zero, instance.Position);
    }

    [Fact]
    public void A_children_vector_that_is_not_a_record_array_is_ignored()
    {
        var memory = new FakeMemory();
        long parent = BuildInstance(memory, "Parent", "Model");

        // Lie about the vector: 13 bytes is neither 16-aligned nor plausible.
        long vector = memory.Allocate(32);
        long begin = memory.Allocate(64);
        memory.Int64(vector, begin);
        memory.Int64(vector + 8, begin + 13);
        memory.Int64(parent + 120, vector);

        Assert.Empty(new RbxInstance(parent, memory, CheatOffsetTable.Defaults).GetChildren());
    }

    [Fact]
    public void A_long_name_is_read_through_its_pointer()
    {
        var memory = new FakeMemory();
        const string longName = "thisNameIsLongerThanSixteen";

        long nameObject = memory.Allocate(128);
        long characters = memory.Allocate(128);
        byte[] bytes = Encoding.UTF8.GetBytes(longName);
        memory.Put(characters, bytes);
        memory.Int32(nameObject + 16, bytes.Length);
        memory.Int64(nameObject, characters);

        Assert.Equal(longName, RbxInstance.ReadRbxString(memory, nameObject));
    }

    [Fact]
    public void An_unreadable_object_is_unknown_rather_than_an_exception()
    {
        var memory = new FakeMemory();

        Assert.Equal("unknown", RbxInstance.ReadRbxString(memory, 0xDEAD_0000));
        Assert.Equal("unknown", new RbxInstance(0, memory, CheatOffsetTable.Defaults).Name);
    }
}
