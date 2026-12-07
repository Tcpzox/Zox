namespace Zox.Core.Cheats;

/// <summary>
/// Finds the VisualEngine — the struct that carries the view matrix and the
/// viewport size the ESP projects through.
///
/// THE DUMP'S NAME LIES A LITTLE. <c>VisualEngine.Pointer</c> is the
/// module-relative ADDRESS of the struct in the module's data section, not a
/// pointer to read: reading it yields the object's first field (a vtable
/// pointer), and every offset after that lands in unrelated heap memory. That
/// failure is silent, because the floats are still finite and you only see it as
/// "attached, draws nothing".
///
/// So both forms are scored and the one that actually looks like a viewport and
/// a projection matrix wins. If neither does, the caller gets 0 and skips the
/// tick rather than projecting through noise.
/// </summary>
public static class VisualEngineProbe
{
    /// <summary>Dims and matrix both plausible is 20; one of them is 5–10.</summary>
    public const int MinScore = 15;

    public static long Resolve(
        IGameReader reader,
        long moduleBase,
        CheatOffsetTable offsets,
        out string note)
    {
        long inlineAddress = moduleBase + offsets.VisualEnginePointer;
        long pointerAddress = reader.ReadInt64(inlineAddress);

        int inlineScore = Score(reader, inlineAddress, offsets);
        int pointerScore = Score(reader, pointerAddress, offsets);

        long chosen = inlineScore >= pointerScore ? inlineAddress : pointerAddress;
        int best = Math.Max(inlineScore, pointerScore);

        note = $"ve inline 0x{inlineAddress:X} score {inlineScore}, " +
               $"deref 0x{pointerAddress:X} score {pointerScore} -> 0x{chosen:X}";

        return best >= MinScore ? chosen : 0;
    }

    /// <summary>What a believable VisualEngine looks like: a real screen size, a
    /// finite matrix, mostly non-zero, with a sane projection term.</summary>
    public static int Score(IGameReader reader, long address, CheatOffsetTable offsets)
    {
        if (address <= 0x10000 || address > 0x7FFF_FFFF_FFFF)
            return -1;

        var dims = ProcessGameReader.ReadVec3(reader, address + offsets.VisualEngineDimensions);
        var view = ProcessGameReader.ReadMat4(reader, address + offsets.VisualEngineViewMatrix);

        int score = 0;

        if (dims.X is > 200 and < 10000 && dims.Y is > 200 and < 10000)
            score += 10;

        if (view.IsFinite)
            score += 5;

        if (view.ToRowMajor().Count(v => v != 0f) >= 8)
            score += 3;

        if (MathF.Abs(view.M33) <= 1.01f)
            score += 2;

        return score;
    }
}
