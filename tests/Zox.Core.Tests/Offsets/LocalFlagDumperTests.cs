using System.Text;
using Zox.Core.Memory;
using Zox.Core.Offsets;
using Xunit;

namespace Zox.Core.Tests;

public class LocalFlagDumperTests
{
    private sealed class SyntheticMemory : ProcessMemory
    {
        private readonly Dictionary<ulong, byte[]> _regions;
        private readonly List<MemoryRegion> _listed;

        public SyntheticMemory(Dictionary<ulong, byte[]> regions, ulong moduleBase, uint moduleSize)
        {
            _regions = regions;
            _listed = regions.Select(kv => new MemoryRegion(
                (nuint)kv.Key, (nuint)kv.Value.Length, 0x04,
                kv.Key >= moduleBase && kv.Key < moduleBase + moduleSize)).ToList();
            Base = (nuint)moduleBase;
            Size = moduleSize;
        }

        public nuint Base { get; }
        public uint Size { get; }

        public override uint Pid => 4242;
        public override nuint BaseAddress => Base;
        public override uint ModuleSize => Size;
        public override bool IsAttached => true;

        public override IReadOnlyList<MemoryRegion> ReadableRegions() => _listed;

        public override byte[]? Read(nuint address, int size)
        {
            var buf = new byte[size];
            return ReadInto(address, buf, size) ? buf : null;
        }

        public override bool ReadInto(nuint address, byte[] buffer, int count)
        {
            ulong a = (ulong)address;
            foreach (var (start, data) in _regions)
            {
                if (a >= start && a + (ulong)count <= start + (ulong)data.Length)
                {
                    Array.Copy(data, (int)(a - start), buffer, 0, count);
                    return true;
                }
            }
            return false;
        }
    }

    [Fact]
    public void Finds_flags_in_a_synthetic_registry()
    {
        const ulong moduleBase = 0x1000_0000;
        const uint moduleSize = 0x100_000;
        const ulong namesBase = 0x2000_0000;
        const ulong entriesBase = 0x3000_0000;
        const int count = 150;
        const int entrySize = 16;
        const int valueDelta = 8;

        // Value slots live in writable module data, each its own address.
        var values = new byte[count * 4];
        for (int i = 0; i < count; i++)
            values[i * 4] = (byte)(i % 2);

        // Name strings packed in one region.
        var names = new List<byte>();
        var nameOffsets = new List<ulong>();
        for (int i = 0; i < count; i++)
        {
            nameOffsets.Add(namesBase + (ulong)names.Count);
            names.AddRange(Encoding.ASCII.GetBytes($"FlagName{i:D4}"));
            names.Add(0);
        }

        // Registry entries: name pointer at +0, value RVA at +valueDelta.
        var entries = new byte[count * entrySize];
        for (int i = 0; i < count; i++)
        {
            BitConverter.GetBytes((uint)nameOffsets[i]).CopyTo(entries, i * entrySize);
            uint rva = 0x1000 + (uint)(i * 4);
            BitConverter.GetBytes(rva).CopyTo(entries, i * entrySize + valueDelta);
        }

        var memory = new SyntheticMemory(new Dictionary<ulong, byte[]>
        {
            [nameOffsets[0]] = names.ToArray(),
            [entriesBase] = entries,
            [moduleBase + 0x1000] = values,
        }, moduleBase, moduleSize);

        var known = Enumerable.Range(0, count).Select(i => $"FlagName{i:D4}").ToList();
        var result = LocalFlagDumper.DumpRunning("version-0000000000000000", known,
            process: memory);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(count, result.Offsets.Count);
        Assert.Equal(0x1000UL, result.Offsets["FlagName0000"]);
        Assert.Equal(0x1000UL + (ulong)((count - 1) * 4), result.Offsets[$"FlagName{count - 1:D4}"]);
    }

    [Fact]
    public void Refuses_a_layout_where_flags_share_addresses()
    {
        const ulong moduleBase = 0x1000_0000;
        const uint moduleSize = 0x100_000;
        const ulong namesBase = 0x2000_0000;
        const ulong entriesBase = 0x3000_0000;
        const int count = 150;
        const int entrySize = 16;
        const int valueDelta = 8;

        var values = new byte[count * 4];
        var names = new List<byte>();
        var nameOffsets = new List<ulong>();
        for (int i = 0; i < count; i++)
        {
            nameOffsets.Add(namesBase + (ulong)names.Count);
            names.AddRange(Encoding.ASCII.GetBytes($"SharedFlag{i:D3}"));
            names.Add(0);
        }

        var entries = new byte[count * entrySize];
        for (int i = 0; i < count; i++)
        {
            BitConverter.GetBytes((uint)nameOffsets[i]).CopyTo(entries, i * entrySize);
            // Every flag points at the same slot: the failure mode the 88aa
            // upload had. The dumper must refuse it rather than publish it.
            BitConverter.GetBytes((uint)0x1000).CopyTo(entries, i * entrySize + valueDelta);
        }

        var memory = new SyntheticMemory(new Dictionary<ulong, byte[]>
        {
            [nameOffsets[0]] = names.ToArray(),
            [entriesBase] = entries,
            [moduleBase + 0x1000] = values,
        }, moduleBase, moduleSize);

        var known = Enumerable.Range(0, count).Select(i => $"SharedFlag{i:D3}").ToList();
        var result = LocalFlagDumper.DumpRunning("version-0000000000000000", known,
            process: memory);

        Assert.False(result.Ok);
        Assert.Contains("share addresses", result.Message);
        Assert.Empty(result.Offsets);
    }

    [Fact]
    public void Stray_name_copies_do_not_steal_another_flags_address()
    {
        const ulong moduleBase = 0x1000_0000;
        const uint moduleSize = 0x100_000;
        const ulong namesBase = 0x2000_0000;
        const ulong entriesBase = 0x3000_0000;
        const ulong strayBase = 0x4000_0000;
        const int count = 150;
        const int entrySize = 16;
        const int valueDelta = 8;

        var values = new byte[count * 4];
        var names = new List<byte>();
        var nameOffsets = new List<ulong>();
        for (int i = 0; i < count; i++)
        {
            nameOffsets.Add(namesBase + (ulong)names.Count);
            names.AddRange(Encoding.ASCII.GetBytes($"FlagName{i:D4}"));
            names.Add(0);
        }

        var entries = new byte[count * entrySize];
        for (int i = 0; i < count; i++)
        {
            BitConverter.GetBytes((uint)nameOffsets[i]).CopyTo(entries, i * entrySize);
            BitConverter.GetBytes((uint)(0x1000 + i * 4)).CopyTo(entries, i * entrySize + valueDelta);
        }

        // Two extra copies of FlagName0000 whose +valueDelta points at
        // FlagName0001's address. A majority vote would hand that address to
        // FlagName0000 and drop FlagName0001; the one-to-one matching keeps both.
        var stray = new byte[2 * entrySize];
        for (int i = 0; i < 2; i++)
        {
            BitConverter.GetBytes((uint)nameOffsets[0]).CopyTo(stray, i * entrySize);
            BitConverter.GetBytes((uint)(0x1000 + 4)).CopyTo(stray, i * entrySize + valueDelta);
        }

        var memory = new SyntheticMemory(new Dictionary<ulong, byte[]>
        {
            [nameOffsets[0]] = names.ToArray(),
            [entriesBase] = entries,
            [strayBase] = stray,
            [moduleBase + 0x1000] = values,
        }, moduleBase, moduleSize);

        var known = Enumerable.Range(0, count).Select(i => $"FlagName{i:D4}").ToList();
        var result = LocalFlagDumper.DumpRunning("version-0000000000000000", known,
            process: memory);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(count, result.Offsets.Count);
        Assert.Equal(0x1000UL, result.Offsets["FlagName0000"]);
        Assert.Equal(0x1004UL, result.Offsets["FlagName0001"]);
    }

    [Fact]
    public void A_large_fetched_flag_table_drops_shared_and_isolated_offsets()
    {
        var raw = new List<(string Name, ulong Value)>();
        for (int i = 0; i < 250; i++)
            raw.Add(($"Flag{i:D3}", (ulong)(0x100000 + i * 16)));
        raw.Add(("DupA", 0x200000));
        raw.Add(("DupB", 0x200000));
        raw.Add(("Outlier", 0x9000000));

        var cleaned = Zox.Core.Offsets.OffsetParser.SanitizeFlagEntries(raw);

        Assert.Equal(250, cleaned.Count);
        Assert.DoesNotContain(cleaned, r => r.Name is "DupA" or "DupB" or "Outlier");
    }

    [Fact]
    public void Fails_when_no_flag_names_exist_in_memory()
    {
        var memory = new SyntheticMemory(new Dictionary<ulong, byte[]>
        {
            [0x2000_0000] = new byte[64],
        }, 0x1000_0000, 0x100_000);

        var result = LocalFlagDumper.DumpRunning("version-0000000000000000",
            ["SomeFlagOne", "SomeFlagTwo"], process: memory);

        Assert.False(result.Ok);
    }

    [Fact]
    public void Community_url_is_first_for_a_known_build_unless_custom()
    {
        string[] baseUrls = ["https://example.test/fflags.json"];
        var withCommunity = CommunityFlagOffsets.UrlsFor(
            baseUrls, "version-0123456789abcdef", "all");

        Assert.Equal(2, withCommunity.Length);
        Assert.Equal(CommunityFlagOffsets.TableUrl("version-0123456789abcdef"), withCommunity[0]);

        var custom = CommunityFlagOffsets.UrlsFor(
            baseUrls, "version-0123456789abcdef", OffsetCatalog.CustomSourceId);
        Assert.Single(custom);
        Assert.Equal(baseUrls[0], custom[0]);
    }
}
