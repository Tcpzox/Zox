using Zox.Core.Memory;

namespace Zox.Core.Flags;

/// <summary>Result of building a write buffer for a flag.</summary>
public readonly record struct ValueBufferResult(byte[] Data, string Kind)
{
    public static ValueBufferResult? Null => null;
}

/// <summary>
/// Value buffer builder — port of build_value_buffer() from v3.1, relaxed.
///
/// Guards, in order of importance:
///   1. only the bytes the write actually touches are inspected — the old
///      upper-32-bit zero check read the NEXT flag in memory when flags are
///      packed together, and rejected valid flags
///   2. bools must still look like 0 / 1 / -1; ints accept any int32 current
///      value (large values like 1e9 are real flags, not garbage); floats
///      reject only NaN/infinity
///   3. strings capped at 255 bytes + NUL
/// Refusing an unsafe write beats crashing Roblox.
/// </summary>
public static class ValueBuffer
{
    private const int Int32Min = int.MinValue;
    private const int Int32Max = int.MaxValue;

    /// <summary>
    /// Build the bytes to write for a flag value, or null when the target
    /// address "doesn't look like" a plausible scalar of this type.
    /// </summary>
    public static ValueBufferResult? Build(
        ProcessMemory mem, nuint address, string value, string ftype, int boolSize) =>
        Build(mem.Read(address, 8), value, ftype, boolSize);

    /// <summary>
    /// Same guards, from a probe the caller already read. The inject loop
    /// reads the 8-byte window once and reuses it for both this guard and the
    /// undo baseline — the old path read the same address twice per flag,
    /// which on a 500-flag batch was a thousand redundant ReadProcessMemory
    /// calls into a live game process.
    /// </summary>
    public static ValueBufferResult? Build(
        byte[]? probe, string value, string ftype, int boolSize)
    {
        switch (ftype)
        {
            case "bool":
            {
                int need = boolSize == 4 ? 4 : 1;
                if (probe is null || probe.Length < need)
                    return null;
                if (need == 1)
                    return BuildBoolByte(value, probe[0]);
                return BuildBoolWord(value, BitConverter.ToInt32(probe, 0));
            }
            case "int":
                if (probe is null || probe.Length < 4)
                    return null;
                return BuildInt(value);
            case "float":
                if (probe is null || probe.Length < 4)
                    return null;
                return BuildFloat(value, BitConverter.ToInt32(probe, 0));
            default:
                return BuildString(value);
        }
    }

    private static ValueBufferResult? BuildBoolByte(string value, byte current)
    {
        // A one-byte bool must be 0, 1 or 0xFF (-1 as a char). Neighbouring
        // bytes do not matter and are not read.
        if (current is not (0 or 1 or 0xFF))
            return null;

        bool isTrue = value.Trim().ToLowerInvariant() is "true" or "1";
        return new ValueBufferResult([isTrue ? (byte)1 : (byte)0], "char");
    }

    private static ValueBufferResult? BuildBoolWord(string value, int current)
    {
        bool isTrue = value.Trim().ToLowerInvariant() is "true" or "1";
        int v = isTrue ? 1 : 0;

        // current value must look like a bool (0/1/-1), not a counter
        if (current is not (0 or 1 or -1))
            return null;

        return new ValueBufferResult(BitConverter.GetBytes(v), "int");
    }

    private static ValueBufferResult? BuildInt(string value)
    {
        // No current-value range guard: real FInt flags can hold large
        // numbers (ids, budgets, bitmasks), and an int32 at the address is
        // valid whatever its value. Only the requested value must parse.
        string s = value.Trim();
        if (!TryParseInt(s, out int iv))
            return null;

        return new ValueBufferResult(BitConverter.GetBytes(iv), "int");
    }

    private static ValueBufferResult? BuildFloat(string value, int currentBits)
    {
        float current = BitConverter.Int32BitsToSingle(currentBits);
        if (float.IsNaN(current) || float.IsInfinity(current))
            return null;                        // garbage

        string s = value.Trim();
        if (!float.TryParse(s, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out float fv)
            || float.IsNaN(fv) || float.IsInfinity(fv))
            return null;

        return new ValueBufferResult(BitConverter.GetBytes(fv), "float");
    }

    private static ValueBufferResult? BuildString(string value)
    {
        // UTF-8 + NUL, capped at 255 payload bytes
        byte[] payload = System.Text.Encoding.UTF8.GetBytes(value);
        if (payload.Length > 255)
            return null;
        byte[] data = new byte[payload.Length + 1];
        payload.CopyTo(data, 0);
        return new ValueBufferResult(data, "string");
    }

    /// <summary>
    /// Bytes we EXPECT at a flag address if our write is still in effect.
    /// No current-value guards — verify must work even when the game
    /// reverted the value to something else. Port of _expected_bytes().
    /// </summary>
    public static byte[]? ExpectedBytes(string value, string ftype, int boolSize)
    {
        string s = (value ?? "").Trim();
        switch (ftype)
        {
            case "bool":
            {
                int v = s.ToLowerInvariant() is "true" or "1" ? 1 : 0;
                return boolSize == 4
                    ? BitConverter.GetBytes(v)
                    : [(byte)v];
            }
            case "int":
                return TryParseInt(s, out int iv)
                    ? BitConverter.GetBytes(iv)
                    : null;
            case "float":
            {
                if (!float.TryParse(s, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float fv)
                    || float.IsNaN(fv) || MathF.Abs(fv) > 3.4e38f)
                    return null;
                return BitConverter.GetBytes(fv);
            }
            default:
            {
                byte[] payload = System.Text.Encoding.UTF8.GetBytes(s);
                if (payload.Length > 255)
                    return null;
                byte[] data = new byte[payload.Length + 1];
                payload.CopyTo(data, 0);
                return data;
            }
        }
    }

    /// <summary>
    /// Semantic verify: do the bytes read back from the process mean the same
    /// value as what we wrote? Strings are NUL-terminated payloads, so reading
    /// only the written length would call a longer live string that shares our
    /// prefix a match. Require the terminator at the written position and, when
    /// an extra byte was read, that the string actually ends there.
    /// Scalars compare byte-for-byte.
    /// </summary>
    public static bool Matches(ReadOnlySpan<byte> actual, ReadOnlySpan<byte> expected,
        string? kind)
    {
        if (kind == "string")
        {
            if (actual.Length < expected.Length)
                return false;
            if (!actual[..expected.Length].SequenceEqual(expected))
                return false;
            return actual.Length == expected.Length
                || expected.Length == 0
                || actual[expected.Length] == 0;
        }
        return actual.SequenceEqual(expected);
    }

    /// <summary>
    /// Human-readable form of the bytes currently at a flag address, for the
    /// "value differs" detail Verify shows. Read-only: this never builds a
    /// write buffer and never runs the write guards.
    /// </summary>
    public static string Describe(byte[] bytes, string ftype)
    {
        if (bytes.Length == 0)
            return "empty";

        switch (ftype)
        {
            case "bool":
                foreach (byte b in bytes)
                {
                    if (b != 0)
                        return "true";
                }
                return "false";
            case "int" when bytes.Length >= 4:
                return BitConverter.ToInt32(bytes, 0)
                    .ToString(System.Globalization.CultureInfo.InvariantCulture);
            case "float" when bytes.Length >= 4:
                return BitConverter.Int32BitsToSingle(BitConverter.ToInt32(bytes, 0))
                    .ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            default:
                int end = Array.IndexOf(bytes, (byte)0);
                if (end < 0)
                    end = bytes.Length;
                return System.Text.Encoding.UTF8.GetString(bytes, 0, end);
        }
    }

    private static bool TryParseInt(string s, out int value)
    {
        value = 0;
        if (int.TryParse(s, out value))
            return true;
        // hex form 0x10
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && long.TryParse(s[2..], System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out long lv)
            && lv is >= Int32Min and <= Int32Max)
        {
            value = (int)lv;
            return true;
        }
        return false;
    }
}
