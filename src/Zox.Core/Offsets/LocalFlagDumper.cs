using System.Text;
using Zox.Core.Flags;
using Zox.Core.Memory;

namespace Zox.Core.Offsets;

/// <summary>Outcome of one local FastFlag memory scan.</summary>
public sealed record FlagDumpResult(
    bool Ok,
    string Message,
    Dictionary<string, ulong> Offsets,
    int NamesFound,
    int Coverage);

/// <summary>
/// Finds FastFlag name -> offset pairs in the running Roblox client.
///
/// Flag names are NOT in the client binary in plaintext — the registry is
/// decoded in memory at run time — so the only way to derive a table for a new
/// build is to read the running process. The names themselves are stable across
/// builds, so the caller passes the names from the last-known table; this scans
/// memory for those strings, finds pointers to them (the registry entries), and
/// votes on the entry layout: at a fixed distance after the name pointer sits a
/// module RVA that lands in writable data and holds a plausible flag value.
///
/// Everything is a heuristic and the result is validated before it is applied:
/// enough names must agree on the same layout and almost every entry must land
/// on its own address. A bad scan fails instead of publishing a bad table.
/// </summary>
public static class LocalFlagDumper
{
    private const int ChunkSize = 4 * 1024 * 1024;
    private const int Overlap = 128;
    private const int MinDelta = 4;
    private const int MaxDelta = 128;
    private const int MinEntries = 100;

    public static FlagDumpResult DumpRunning(
        string clientVersion,
        IEnumerable<string> knownNames,
        Action<string>? log = null,
        ProcessMemory? process = null)
    {
        var needles = new HashSet<string>(StringComparer.Ordinal);
        foreach (string raw in knownNames)
        {
            string bare = FlagTypes.CleanPrefix(raw ?? "").Trim();
            if (bare.Length is >= 4 and <= 80 && IsIdentifier(bare))
                needles.Add(bare);
        }

        if (needles.Count == 0)
            return Fail("No known flag names to search for — update offsets once first.");

        bool owns = process is null;
        process ??= new ProcessMemory();
        try
        {
            if (!process.IsAttached)
            {
                uint pid = ProcessLocator.FindPids().FirstOrDefault();
                if (pid == 0)
                    return Fail("Roblox is not running — open Roblox and join a game first.");
                if (!process.Attach(pid))
                    return Fail("Could not open Roblox — Zox must run as administrator.");
            }

            nuint moduleBase = process.BaseAddress;
            uint moduleSize = process.ModuleSize;
            if (moduleBase == 0 || moduleSize == 0)
                return Fail("Could not read the Roblox module size.");

            var regions = process.ReadableRegions();
            if (regions.Count == 0)
                return Fail("Could not list Roblox memory regions.");
            var writable = regions.Where(r => r.Writable)
                .OrderBy(r => r.Base).ToList();

            int pointerWidth = moduleBase + moduleSize <= uint.MaxValue ? 4 : 8;
            log?.Invoke($"scanning {regions.Sum(r => (double)r.Size) / (1024 * 1024):F0} MB " +
                        $"for {needles.Count:N0} flag names…");

            // 1. find the flag-name strings in memory.
            var nameAt = new Dictionary<ulong, string>();
            var copies = new Dictionary<string, int>(StringComparer.Ordinal);
            var chunk = new byte[ChunkSize];
            Scan(process, regions, chunk, (buffer, length, baseAddress) =>
            {
                int i = 0;
                while (i < length)
                {
                    byte b = buffer[i];
                    if (!IsIdentStart(b)) { i++; continue; }
                    int start = i;
                    while (i < length && IsIdentifierByte(buffer[i])) i++;
                    int len = i - start;
                    if (len is >= 4 and <= 80 && i < length && buffer[i] == 0)
                    {
                        string name = Encoding.ASCII.GetString(buffer, start, len);
                        if (needles.Contains(name)
                            && copies.GetValueOrDefault(name) < 8
                            && nameAt.TryAdd(baseAddress + (ulong)start, name))
                        {
                            copies[name] = copies.GetValueOrDefault(name) + 1;
                        }
                    }
                    if (i == start) i++;
                }
            });

            int namesFound = copies.Count;
            log?.Invoke($"found {namesFound:N0} of {needles.Count:N0} names in memory");
            if (namesFound < MinEntries)
                return Fail($"Only {namesFound} flag names found in memory — is a game loaded?");

            // 2. find pointers to those names and vote on the entry layout.
            var votes = new Dictionary<int, Dictionary<string, ulong>>();
            var plausibleCache = new Dictionary<ulong, bool>();
            Scan(process, regions, chunk, (buffer, length, baseAddress) =>
            {
                for (int i = 0; i + pointerWidth <= length; i += 4)
                {
                    ulong pointedAt = pointerWidth == 4
                        ? BitConverter.ToUInt32(buffer, i)
                        : BitConverter.ToUInt64(buffer, i);
                    if (!nameAt.TryGetValue(pointedAt, out string? name))
                        continue;

                    for (int delta = MinDelta; delta <= MaxDelta; delta += 4)
                    {
                        int at = i + delta;
                        if (at + pointerWidth > length)
                            continue;

                        ulong raw = pointerWidth == 4
                            ? BitConverter.ToUInt32(buffer, at)
                            : BitConverter.ToUInt64(buffer, at);
                        ulong rva;
                        if (raw > 0 && raw < moduleSize)
                            rva = raw;
                        else if (raw >= moduleBase && raw < moduleBase + moduleSize)
                            rva = raw - moduleBase;
                        else
                            continue;
                        if (rva == 0)
                            continue;

                        ulong target = moduleBase + rva;
                        if (!InRegions(writable, target, 4))
                            continue;
                        if (!plausibleCache.TryGetValue(rva, out bool plausible))
                        {
                            byte[]? head = process.Read((nuint)target, 4);
                            plausible = head is not null && LooksLikeFlagValue(head);
                            plausibleCache[rva] = plausible;
                        }
                        if (!plausible)
                            continue;

                        if (!votes.TryGetValue(delta, out var map))
                        {
                            map = new Dictionary<string, ulong>(StringComparer.Ordinal);
                            votes[delta] = map;
                        }
                        map.TryAdd(name, rva);
                    }
                }
            });

            if (votes.Count == 0)
                return Fail("No flag registry layout matched — the client may not be in a game.");

            var best = votes.OrderByDescending(v => v.Value.Count).First();
            var map = best.Value;
            int unique = map.Values.Distinct().Count();
            log?.Invoke($"best layout +{best.Key}: {map.Count:N0} names, {unique:N0} unique addresses");

            if (map.Count < MinEntries)
                return Fail($"Only {map.Count} flags matched the layout — not enough to trust it.");
            if (unique * 10 < map.Count * 8)
                return Fail($"{map.Count - unique} flags share addresses — layout looks wrong.");

            log?.Invoke($"flag dump ok: {map.Count:N0} flags for {clientVersion}");
            return new FlagDumpResult(true,
                $"Dumped {map.Count:N0} flag offsets from the running client.", map,
                namesFound, map.Count);
        }
        catch (Exception ex)
        {
            return Fail($"Flag dump failed: {ex.Message}");
        }
        finally
        {
            if (owns)
                process.Dispose();
        }
    }

    private static FlagDumpResult Fail(string message) =>
        new(false, message, new Dictionary<string, ulong>(), 0, 0);

    private static bool LooksLikeFlagValue(byte[] head)
    {
        uint u = BitConverter.ToUInt32(head, 0);
        if (u <= 100_000_000) return true;                 // bool / int / small enum
        if (head[0] >= 0x20 && head[0] < 0x7F) return true; // start of a string
        float f = BitConverter.Int32BitsToSingle(unchecked((int)u));
        return !float.IsNaN(f) && !float.IsInfinity(f) && MathF.Abs(f) < 1e9f;
    }

    private static bool InRegions(List<ProcessMemory.MemoryRegion> sorted,
        ulong address, int size)
    {
        int lo = 0, hi = sorted.Count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            var r = sorted[mid];
            ulong rb = r.Base, re = rb + r.Size;
            if (address < rb) hi = mid - 1;
            else if (address >= re) lo = mid + 1;
            else return address + (ulong)size <= re;
        }
        return false;
    }

    private static void Scan(ProcessMemory process,
        IReadOnlyList<ProcessMemory.MemoryRegion> regions, byte[] chunk,
        Action<byte[], int, ulong> visit)
    {
        foreach (var region in regions)
        {
            if (region.Size > (nuint)0x4000_0000)       // skip giant reserved ranges
                continue;

            ulong offset = 0;
            while (offset < region.Size)
            {
                int want = (int)Math.Min((ulong)ChunkSize, region.Size - offset);
                if (want < 8)
                    break;

                nuint address = region.Base + (nuint)offset;
                if (!process.ReadInto(address, chunk, want))
                    break;

                visit(chunk, want, (ulong)address);

                if (offset + (ulong)want >= region.Size)
                    break;
                offset += (ulong)(want - Overlap);
            }
        }
    }

    private static bool IsIdentStart(byte b) =>
        (b >= 'A' && b <= 'Z') || (b >= 'a' && b <= 'z');

    private static bool IsIdentifierByte(byte b) =>
        IsIdentStart(b) || (b >= '0' && b <= '9') || b == '_';

    private static bool IsIdentifier(string s) =>
        s.Length > 0 && IsIdentStart((byte)s[0]) &&
        s.All(c => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')
                   || (c >= '0' && c <= '9') || c == '_');
}
