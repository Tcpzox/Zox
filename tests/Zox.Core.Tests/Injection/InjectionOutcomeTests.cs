using Zox.Core.Flags;
using Zox.Core.Injection;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// <see cref="InjectionOutcome"/> — the sentence the FastFlags status bar shows
/// after an inject.
///
/// It exists because "328 attempted · 0 OK" was four different failures wearing
/// one sentence, and the owner's friend had no way to tell which one she had.
/// Each case below is one of those failures, and each asserts that the line
/// now names it and says what to do about it.
/// </summary>
public class InjectionOutcomeTests
{
    private static List<FlagEntry> With(FlagStatus status, int count)
    {
        var flags = new List<FlagEntry>();
        for (int i = 0; i < count; i++)
            flags.Add(new FlagEntry($"FFlag{i}", "true") { Status = status });
        return flags;
    }

    [Fact]
    public void AllOkSaysSoAndOffersNothing()
    {
        string line = InjectionOutcome.Describe(With(FlagStatus.Ok, 12), 12);

        Assert.Equal("12 attempted · 12 OK", line);
    }

    [Fact]
    public void NoOffsetsNamesTheMissingTable()
    {
        string line = InjectionOutcome.Describe(
            With(FlagStatus.NoOffset, 328), 328,
            tableVersion: "", clientVersion: "version-abc");

        Assert.Contains("0 OK", line, StringComparison.Ordinal);
        Assert.Contains("328 no offset", line, StringComparison.Ordinal);
        Assert.Contains("Update Offsets", line, StringComparison.Ordinal);
    }

    [Fact]
    public void AMismatchedTableNamesBothBuilds()
    {
        string line = InjectionOutcome.Describe(
            With(FlagStatus.NoOffset, 4), 4,
            tableVersion: "version-old", clientVersion: "version-new");

        Assert.Contains("version-old", line, StringComparison.Ordinal);
        Assert.Contains("version-new", line, StringComparison.Ordinal);
        Assert.Contains("Update Offsets", line, StringComparison.Ordinal);
    }

    [Fact]
    public void UnsafeAddressesBlameTheTableRatherThanTheUser()
    {
        string line = InjectionOutcome.Describe(
            With(FlagStatus.Unsafe, 9), 9,
            tableVersion: "version-x", clientVersion: "version-x");

        Assert.Contains("9 unsafe address", line, StringComparison.Ordinal);
        Assert.Contains("does not match this Roblox build", line, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusedWritesPointAtElevation()
    {
        string line = InjectionOutcome.Describe(With(FlagStatus.Rejected, 5), 5);

        Assert.Contains("5 write refused", line, StringComparison.Ordinal);
        Assert.Contains("administrator", line, StringComparison.Ordinal);
    }

    [Fact]
    public void RevertedWritesSayInjectionWorked()
    {
        var flags = With(FlagStatus.Reverted, 3);
        flags.AddRange(With(FlagStatus.Ok, 7));

        string line = InjectionOutcome.Describe(flags, 10);

        Assert.Contains("10 attempted · 7 OK", line, StringComparison.Ordinal);
        Assert.Contains("3 changed back", line, StringComparison.Ordinal);
        // The useful thing to say: it is working, the client just resets these.
        Assert.Contains("Re-assert", line, StringComparison.Ordinal);
    }

    [Fact]
    public void BlacklistedFlagsAreNamedButGetNoFailureAdvice()
    {
        var flags = With(FlagStatus.Ok, 2);
        flags.AddRange(With(FlagStatus.Skipped, 3));

        string line = InjectionOutcome.Describe(flags, 2);

        Assert.Contains("2 attempted · 2 OK", line, StringComparison.Ordinal);
        Assert.Contains("3 blacklisted", line, StringComparison.Ordinal);
        // A deliberate skip is not a broken offset table or a rights problem.
        Assert.DoesNotContain("Update Offsets", line, StringComparison.Ordinal);
        Assert.DoesNotContain("administrator", line, StringComparison.Ordinal);
    }

    [Fact]
    public void PendingFlagsAreNotReportedAsFailures()
    {
        var flags = With(FlagStatus.Ok, 2);
        flags.AddRange(With(FlagStatus.Pending, 5));

        string line = InjectionOutcome.Describe(flags, 2);

        Assert.Equal("2 attempted · 2 OK", line);
    }

    [Fact]
    public void TheBareCountsStillLeadTheLine()
    {
        // Whatever else changes, the numbers the owner already reads stay at
        // the front — this replaces the old sentence, it does not hide it.
        string line = InjectionOutcome.Describe(With(FlagStatus.Rejected, 2), 2);

        Assert.StartsWith("2 attempted · 0 OK", line, StringComparison.Ordinal);
    }
}
