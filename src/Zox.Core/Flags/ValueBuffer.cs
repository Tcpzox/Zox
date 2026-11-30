using Zox.Core.Memory;

namespace Zox.Core.Flags;

/// <summary>Result of building a write buffer for a flag.</summary>
public readonly record struct ValueBufferResult(byte[] Data, string Kind)
{
    public static ValueBufferResult? Null => null;
}

/// <summary>
/// Safe value buffer builder — port of build_value_buffer() from v3.1.
///
/// Guards, in order of importance:
///   1. upper 32 bits of the 8-byte probe must be zero (rejects pointers)
///   2. current value must be a plausible small scalar for the type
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
        if (probe is null || probe.Length < 8)
            return null;

        // pointer / big value guard: high 4 bytes must be zero
        if (probe[4] != 0 || probe[5] != 0 || probe[6] != 0 || probe[7] != 0)
            return null;

        int lo = BitConverter.ToInt32(probe, 0);

        switch (ftype)
        {
            case "bool":
                return BuildBool(value, lo, boolSize);
            case "int":
                return BuildInt(value, lo);
            case "float":
                return BuildFloat(value, lo);
            default:
                return BuildString(value);
        }
    }

    private static ValueBufferResult? BuildBool(string value, int current, int boolSize)
    {
        bool isTrue = value.Trim().ToLowerInvariant() is "true" or "1";
        int v = isTrue ? 1 : 0;

        // current value must look like a bool (0/1/-1), not a counter
        if (current is not (0 or 1 or -1))
            return null;

        if (boolSize == 4 || (current & unchecked((int)0xFFFFFF00)) != 0)
            return new ValueBufferResult(
                BitConverter.GetBytes(v), "int");

        return new ValueBufferResult([(byte)v], "char");
    }

    private static ValueBufferResult? BuildInt(string value, int current)
    {
        // guard: current value should be a "small" scalar, not random data
        if (current < -1_000_000 || current > 1_000_000)
            return null;

        string s = value.Trim();
        if (!TryParseInt(s, out int iv))
            return null;

        return new ValueBufferResult(BitConverter.GetBytes(iv), "int");
    }

    private static ValueBufferResult? BuildFloat(string value, int currentBits)
    {
        float current = BitConverter.Int32BitsToSingle(currentBits);
        if (float.IsNaN(current) || MathF.Abs(current) >= 1e12f)
            return null;                        // garbage

        string s = value.Trim();
        if (!float.TryParse(s, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out float fv)
            || float.IsNaN(fv) || MathF.Abs(fv) > 3.4e38f)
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
