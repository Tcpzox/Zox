using Zox.Core.Flags;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// The shipped FastFlag packs.
///
/// These are invariants about a list a person can only check by eye: a typo in
/// a flag name writes a flag Roblox ignores, and a wrong TYPE writes a value
/// the client reads as the wrong kind. Both fail silently at runtime, which is
/// exactly why they are asserted here.
/// </summary>
public class BuiltInPacksTests
{
    [Fact]
    public void PacksHaveAnIdNameDescriptionAndAtLeastOneFlag()
    {
        Assert.NotEmpty(BuiltInPacks.All);

        foreach (FlagPack pack in BuiltInPacks.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(pack.Id));
            Assert.False(string.IsNullOrWhiteSpace(pack.Name));
            Assert.False(string.IsNullOrWhiteSpace(pack.Description));
            Assert.NotEmpty(pack.Flags);
        }
    }

    [Fact]
    public void PackIdsAndFlagNamesAreUnique()
    {
        var ids = BuiltInPacks.All.Select(p => p.Id).ToList();
        Assert.Equal(ids.Distinct(StringComparer.OrdinalIgnoreCase).Count(), ids.Count);

        foreach (FlagPack pack in BuiltInPacks.All)
        {
            var names = pack.Flags.Select(f => f.Name).ToList();
            Assert.Equal(names.Distinct(StringComparer.OrdinalIgnoreCase).Count(), names.Count);
        }
    }

    [Fact]
    public void EveryFlagUsesTheTypeItsNameImplies()
    {
        foreach (FlagPack pack in BuiltInPacks.All)
        {
            foreach (FlagEntry flag in pack.Flags)
            {
                bool boolPrefix = flag.Name.StartsWith("FFlag", StringComparison.Ordinal)
                    || flag.Name.StartsWith("DFFlag", StringComparison.Ordinal);
                bool intPrefix = flag.Name.StartsWith("FInt", StringComparison.Ordinal)
                    || flag.Name.StartsWith("DFInt", StringComparison.Ordinal);

                Assert.True(boolPrefix || intPrefix,
                    $"{pack.Id}: {flag.Name} is not an FFlag/FInt name.");

                Assert.Equal(boolPrefix ? "bool" : "int", flag.Type);
                Assert.False(string.IsNullOrWhiteSpace(flag.Value));
            }
        }
    }
}
