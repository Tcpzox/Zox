using Zox.Core.Flags;
using Zox.Core.Memory;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>In-memory fake so buffer-building is testable without a process.</summary>
internal sealed class FakeMemory(byte[]? initial) : ProcessMemory
{
    private readonly byte[] _mem = initial ?? new byte[8];

    public FakeMemory() : this(new byte[8]) { }

    public override bool IsAlive() => true;

    public FakeMemory WithLow32(int value)
    {
        BitConverter.GetBytes(value).CopyTo(_mem, 0);
        return this;
    }

    public override byte[]? Read(nuint address, int size)
    {
        var outBuf = new byte[size];
        Array.Copy(_mem, outBuf, Math.Min(size, _mem.Length));
        return outBuf;
    }

    public override bool Write(nuint address, ReadOnlySpan<byte> data)
    {
        data.ToArray().CopyTo(_mem, 0);
        return true;
    }
}

public class ValueBufferTests
{
    private const nuint Addr = 0x1000;

    // ---------------- pointer / garbage guards ----------------

    [Fact]
    public void Ignores_neighbouring_bytes_in_the_8byte_probe()
    {
        // High bytes belong to the next flag in memory; a 1-byte bool only
        // looks at byte 0.
        byte[] probe =
        [
            0x01, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x07,
        ];
        var result = ValueBuffer.Build(new FakeMemory(probe), Addr, "True", "bool", 1);
        Assert.NotNull(result);
        Assert.Equal(new byte[] { 1 }, result.Value.Data);
    }

    [Fact]
    public void Builds_1byte_bool_when_neighbour_bytes_are_nonzero()
    {
        byte[] probe = [0x00, 0x7F, 0x7F, 0x7F, 0x7F, 0x7F, 0x7F, 0x7F];
        var result = ValueBuffer.Build(new FakeMemory(probe), Addr, "True", "bool", 1);
        Assert.NotNull(result);
        Assert.Equal("char", result.Value.Kind);
        Assert.Equal(new byte[] { 1 }, result.Value.Data);
    }

    [Fact]
    public void Rejects_when_read_fails()
    {
        var result = ValueBuffer.Build(new NullMemory(), Addr, "True", "bool", 1);
        Assert.Null(result);
    }

    // ---------------- bool ----------------

    [Theory]
    [InlineData("True", 0, 1, new byte[] { 1 })]
    [InlineData("False", 1, 1, new byte[] { 0 })]
    [InlineData("1", 0, 1, new byte[] { 1 })]
    public void Builds_1byte_bool_when_current_is_char_sized(
        string value, int current, int boolSize, byte[] expected)
    {
        var result = ValueBuffer.Build(
            new FakeMemory().WithLow32(current), Addr, value, "bool", boolSize);
        Assert.NotNull(result);
        Assert.Equal("char", result.Value.Kind);
        Assert.Equal(expected, result.Value.Data);
    }

    [Fact]
    public void Builds_4byte_bool_when_bool_size_is_4()
    {
        var result = ValueBuffer.Build(
            new FakeMemory().WithLow32(0), Addr, "True", "bool", 4);
        Assert.NotNull(result);
        Assert.Equal("int", result.Value.Kind);
        Assert.Equal(BitConverter.GetBytes(1), result.Value.Data);
    }

    [Fact]
    public void Rejects_bool_when_current_is_not_bool_like()
    {
        // current = 12345678 is not a bool -> refuse
        var result = ValueBuffer.Build(
            new FakeMemory().WithLow32(12345678), Addr, "True", "bool", 1);
        Assert.Null(result);
    }

    // ---------------- int ----------------

    [Fact]
    public void Builds_int_write()
    {
        var result = ValueBuffer.Build(
            new FakeMemory().WithLow32(60), Addr, "9999", "int", 1);
        Assert.NotNull(result);
        Assert.Equal(BitConverter.GetBytes(9999), result.Value.Data);
    }

    [Fact]
    public void Builds_int_from_hex_value()
    {
        var result = ValueBuffer.Build(
            new FakeMemory().WithLow32(0), Addr, "0x10", "int", 1);
        Assert.NotNull(result);
        Assert.Equal(BitConverter.GetBytes(0x10), result.Value.Data);
    }

    [Fact]
    public void Builds_int_when_current_is_large()
    {
        var result = ValueBuffer.Build(
            new FakeMemory().WithLow32(int.MaxValue - 5), Addr, "60", "int", 1);
        Assert.NotNull(result);
        Assert.Equal(BitConverter.GetBytes(60), result.Value.Data);
    }

    [Fact]
    public void Rejects_int_overflow_target()
    {
        var result = ValueBuffer.Build(
            new FakeMemory().WithLow32(0), Addr, "99999999999", "int", 1);
        Assert.Null(result);
    }

    // ---------------- float ----------------

    [Fact]
    public void Builds_float_write()
    {
        var result = ValueBuffer.Build(
            new FakeMemory().WithLow32(BitConverter.SingleToInt32Bits(60f)), Addr, "240", "float", 1);
        Assert.NotNull(result);
        Assert.Equal(BitConverter.GetBytes(240f), result.Value.Data);
    }

    [Fact]
    public void Rejects_float_when_current_is_nan_garbage()
    {
        var result = ValueBuffer.Build(
            new FakeMemory().WithLow32(BitConverter.SingleToInt32Bits(float.NaN)), Addr, "240", "float", 1);
        Assert.Null(result);
    }

    // ---------------- string ----------------

    [Fact]
    public void Builds_string_write_with_nul_terminator()
    {
        var result = ValueBuffer.Build(new FakeMemory(), Addr, "en-us", "string", 1);
        Assert.NotNull(result);
        Assert.Equal("en-us\0"u8.ToArray(), result.Value.Data);
    }

    [Fact]
    public void Builds_string_write_even_when_probe_is_nonzero()
    {
        byte[] probe = [(byte)'e', (byte)'n', (byte)'-', (byte)'u', (byte)'s', 0, 0, 0x20];
        var result = ValueBuffer.Build(new FakeMemory(probe), Addr, "en-us", "string", 1);
        Assert.NotNull(result);
        Assert.Equal("en-us\0"u8.ToArray(), result.Value.Data);
    }

    [Fact]
    public void Rejects_string_longer_than_255()
    {
        var result = ValueBuffer.Build(new FakeMemory(), Addr, new string('x', 300), "string", 1);
        Assert.Null(result);
    }

    // ---------------- ExpectedBytes (verify path; no current-value guards) ----

    [Fact]
    public void Expected_bytes_works_even_when_game_reverted_to_garbage()
    {
        // unlike Build, ExpectedBytes has NO guards — verify must not break
        byte[]? e = ValueBuffer.ExpectedBytes("True", "bool", 4);
        Assert.Equal(BitConverter.GetBytes(1), e);
    }

    [Fact]
    public void Expected_bytes_respects_bool_size()
    {
        Assert.Equal(new byte[] { 1 }, ValueBuffer.ExpectedBytes("True", "bool", 1));
        Assert.Equal(BitConverter.GetBytes(1), ValueBuffer.ExpectedBytes("True", "bool", 4));
    }

    [Fact]
    public void Expected_bytes_int_hex_and_float()
    {
        Assert.Equal(BitConverter.GetBytes(0x20), ValueBuffer.ExpectedBytes("0x20", "int", 1));
        Assert.Equal(BitConverter.GetBytes(1.5f), ValueBuffer.ExpectedBytes("1.5", "float", 1));
        Assert.Null(ValueBuffer.ExpectedBytes("not an int", "int", 1));
    }

    [Fact]
    public void Describe_reports_the_current_value_for_verify()
    {
        Assert.Equal("true", ValueBuffer.Describe(BitConverter.GetBytes(1), "bool"));
        Assert.Equal("false", ValueBuffer.Describe(new byte[4], "bool"));
        Assert.Equal("250", ValueBuffer.Describe(BitConverter.GetBytes(250), "int"));
        Assert.Equal("1.5", ValueBuffer.Describe(
            BitConverter.GetBytes(1.5f), "float"));
        Assert.Equal("abc", ValueBuffer.Describe([(byte)'a', (byte)'b', (byte)'c', 0],
            "string"));
    }
}

/// <summary>Fake that always fails reads (simulates unreachable memory).</summary>
internal sealed class NullMemory : ProcessMemory
{
    public override bool IsAlive() => true;
    public override byte[]? Read(nuint address, int size) => null;
    public override bool Write(nuint address, ReadOnlySpan<byte> data) => false;
}
