using Zox.Core.Flags;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// <see cref="ListFix"/> — the split behind the Listfix tab. The rule that
/// matters to the user's bisect is that every flag is in exactly one part and
/// the order never changes, at any part size.
/// </summary>
public class ListFixTests
{
    private static List<int> Numbers(int count) =>
        Enumerable.Range(1, count).ToList();

    [Fact]
    public void SplitKeepsEveryFlagExactlyOnceInOrder()
    {
        var flags = Numbers(46);

        var parts = ListFix.Split(flags, 10);

        Assert.Equal([10, 10, 10, 10, 6], parts.Select(p => p.Count));
        Assert.Equal(flags, parts.SelectMany(p => p));
    }

    [Fact]
    public void AnExactMultipleDoesNotGrowAnEmptyPart()
    {
        var parts = ListFix.Split(Numbers(20), 10);

        Assert.Equal(2, parts.Count);
        Assert.All(parts, p => Assert.Equal(10, p.Count));
    }

    [Fact]
    public void APartSizeLargerThanTheListIsOnePart()
    {
        var parts = ListFix.Split(Numbers(7), 50);

        Assert.Single(parts);
        Assert.Equal(Numbers(7), parts[0]);
    }

    [Fact]
    public void AnEmptyListHasNoParts()
    {
        Assert.Empty(ListFix.Split(Array.Empty<int>(), 10));
        Assert.Equal(0, ListFix.PartCount(0, 10));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void ASillyPartSizeIsClampedToOneRatherThanLoopingForever(int requested)
    {
        // A zero part size would make Split never advance; the clamp is what
        // turns a typo in the number box into a working (if slow) bisect.
        Assert.Equal(1, ListFix.NormalizeFlagsPerPart(requested));
        Assert.Equal(3, ListFix.Split(Numbers(3), requested).Count);
        Assert.Equal(3, ListFix.PartCount(3, requested));
    }

    [Fact]
    public void PartCountRoundsUpTheRemainder()
    {
        Assert.Equal(5, ListFix.PartCount(46, 10));
        Assert.Equal(2, ListFix.PartCount(20, 10));
        Assert.Equal(1, ListFix.PartCount(1, 10));
    }

    [Fact]
    public void RangeIsOneBasedInclusiveAndTheLastPartStopsAtTheList()
    {
        Assert.Equal((1, 10), ListFix.Range(0, 46, 10));
        Assert.Equal((11, 20), ListFix.Range(1, 46, 10));
        Assert.Equal((41, 46), ListFix.Range(4, 46, 10));
    }

    [Fact]
    public void AnOutOfRangePartReportsNothingRatherThanAnImpossibleRange()
    {
        Assert.Equal((0, 0), ListFix.Range(5, 46, 10));
        Assert.Equal((0, 0), ListFix.Range(-1, 46, 10));
        Assert.Equal((0, 0), ListFix.Range(0, 0, 10));
    }
}
