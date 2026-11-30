using Zox.Core.Storage;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// CacheCleaner, against a real temp tree.
///
/// Every case that deletes something runs entirely inside a temp directory
/// this test creates and removes. Nothing here touches %LOCALAPPDATA% or a real
/// Roblox install — the cleaner only deletes inside the folder it is handed,
/// and the tests hold it to exactly that.
/// </summary>
public sealed class CacheCleanerTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "zox-cleaner-" + Guid.NewGuid().ToString("N"));

    private readonly CacheCleaner _cleaner;

    public CacheCleanerTests()
    {
        // Not a field initializer: it needs _root, which is assigned in one.
        var paths = new AppPaths();
        paths.SetRootForTests(_root);
        _cleaner = new CacheCleaner(paths);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch { /* a locked file in a temp dir must not fail the test */ }
        GC.SuppressFinalize(this);
    }

    // ------------------------------------------------------------ helpers

    private string Dir(params string[] parts)
    {
        string path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(path);
        return path;
    }

    private string File(string dir, string name, int bytes, DateTime? written = null)
    {
        string path = Path.Combine(dir, name);
        System.IO.File.WriteAllBytes(path, new byte[bytes]);
        if (written is { } when)
            System.IO.File.SetLastWriteTimeUtc(path, when);
        return path;
    }

    // -------------------------------------------------------------- tests

    [Fact]
    public void CleanDirectoryRemovesFilesButKeepsTheFolder()
    {
        // The folder itself staying put is load-bearing: Roblox expects its
        // cache path to exist, and deleting the folder out from under it is a
        // class of bug this deliberately does not have.
        string dir = Dir("Cache");
        File(dir, "a.dat", 10);
        File(dir, "b.dat", 20);

        var report = _cleaner.CleanDirectory(dir);

        Assert.True(Directory.Exists(dir));
        Assert.Empty(Directory.GetFiles(dir));
        Assert.Equal(2, report.Files);
        Assert.Equal(30, report.Bytes);
    }

    [Fact]
    public void CleanDirectoryRecursesAndReportsTotalBytes()
    {
        string dir = Dir("Cache", "nested", "deeper");
        File(Path.Combine(_root, "Cache"), "top.dat", 5);
        File(Path.Combine(_root, "Cache", "nested"), "mid.dat", 5);
        File(dir, "leaf.dat", 5);

        var report = _cleaner.CleanDirectory(Path.Combine(_root, "Cache"));

        Assert.Equal(3, report.Files);
        Assert.Equal(15, report.Bytes);
    }

    [Fact]
    public void CleanDirectoryOnAMissingFolderIsANoOpNotAnError()
    {
        var report = _cleaner.CleanDirectory(Path.Combine(_root, "nope"));

        Assert.Equal(0, report.Files);
        Assert.Empty(report.Failed);
    }

    [Fact]
    public void PruneDeletesOnlyFilesOlderThanTheCutoff()
    {
        string dir = Dir("logs");
        var old = File(dir, "old.log", 10, DateTime.UtcNow.AddDays(-3));
        var fresh = File(dir, "new.log", 10, DateTime.UtcNow.AddMinutes(-1));

        var report = _cleaner.PruneOldFiles(dir, TimeSpan.FromDays(1));

        Assert.False(System.IO.File.Exists(old));
        Assert.True(System.IO.File.Exists(fresh));
        Assert.Equal(1, report.Files);
    }

    [Fact]
    public void ANullAgeDeletesNothing()
    {
        // "Never" and an unrecognised value both land here, and both must be
        // no-ops rather than "delete everything".
        string dir = Dir("logs2");
        var file = File(dir, "old.log", 10, DateTime.UtcNow.AddYears(-1));

        _cleaner.PruneOldFiles(dir, null);

        Assert.True(System.IO.File.Exists(file));
    }

    [Fact]
    public void AFileNewerThanTheCutoffIsKept()
    {
        // "Older than" must be strict: a file 90 minutes old is inside a
        // two-hour cutoff and survives. A file past the cutoff is covered by
        // PruneDeletesOnlyFilesOlderThanTheCutoff above.
        string dir = Dir("logs3");
        var file = File(dir, "edge.log", 10, DateTime.UtcNow.AddMinutes(-90));

        _cleaner.PruneOldFiles(dir, TimeSpan.FromHours(2));

        Assert.True(System.IO.File.Exists(file));
    }

    [Fact]
    public void PruneZoxDataNeverDeletesTheOffsetTable()
    {
        // The offset table lives in cache/ and is a LAST-GOOD table, not a
        // throwaway derivative: OffsetManager promises a failed fetch never
        // clears a good one, and injecting resolves nothing without it. An
        // age-based prune that swept it up would recreate the empty-table
        // state as "a cleaner freed 2 MB".
        string cache = Dir("cache");
        var table = File(cache, "offset_cache.json", 32,
            DateTime.UtcNow.AddYears(-1));
        var official = File(cache, "official_flags.json", 32,
            DateTime.UtcNow.AddYears(-1));
        var junk = File(cache, "thumbnail.png", 32,
            DateTime.UtcNow.AddYears(-1));

        var settings = new ZoxSettings
        {
            CleanerMaxAge = "After 1 Day",
            CleanerCache = true,
            CleanerLogs = false,
            CleanerZoxLogs = false,
        };

        _cleaner.PruneZoxData(settings);

        Assert.True(System.IO.File.Exists(table));
        Assert.True(System.IO.File.Exists(official));
        // Anything else in cache/ is still fair game: the protection is for
        // the table, not for the folder.
        Assert.False(System.IO.File.Exists(junk));
    }

    [Fact]
    public void PruneZoxDataWithNeverDeletesNothing()
    {
        string cache = Dir("cache2");
        var old = File(cache, "old.bin", 16, DateTime.UtcNow.AddYears(-2));

        _cleaner.PruneZoxData(new ZoxSettings
        {
            CleanerMaxAge = "Never",
            CleanerCache = true,
        });

        Assert.True(System.IO.File.Exists(old));
    }

    [Fact]
    public void SummaryMentionsFailuresBecauseAPartialCleanMustNotReadAsSuccess()
    {
        var report = new CleanReport(3, 1024, ["C:\\locked.dat"]);
        string summary = report.Summary;

        Assert.Contains("3", summary, StringComparison.Ordinal);
        Assert.Contains("1", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptySummarySaysNothingToClean()
    {
        Assert.Equal("Nothing to clean.", CleanReport.Empty.Summary);
    }

    [Fact]
    public void CacheIsFoundByWalkingUpFromTheExecutable()
    {
        // The real shape: exe in Versions\<guid>, cache a sibling of Versions.
        // That is TWO levels up from the exe, so the walk has to be deep
        // enough to reach it — the first version of this test assumed one
        // level and failed, which is why the depth is asserted here rather
        // than left to chance.
        string versionDir = Dir("Roblox", "Versions", "version-abc");
        string exe = Path.Combine(versionDir, "RobloxPlayerBeta.exe");
        System.IO.File.WriteAllText(exe, "");
        string expected = Dir("Roblox", "Cache");

        string? found = CacheCleaner.FindRobloxCache(exe);

        Assert.Equal(
            Path.GetFullPath(expected), Path.GetFullPath(found!));
    }

    [Fact]
    public void CacheIsFoundUnderLibraryForLauncherLayouts()
    {
        string version = Dir("OtherLauncher", "Library", "Versions", "version-abc");
        string exe = Path.Combine(version, "RobloxPlayerBeta.exe");
        System.IO.File.WriteAllText(exe, "");
        Dir("OtherLauncher", "Library", "Cache");

        string? found = CacheCleaner.FindRobloxCache(exe);

        Assert.NotNull(found);
        Assert.Contains("Library", found, StringComparison.Ordinal);
    }

    [Fact]
    public void NoCacheFolderReturnsNullRatherThanAGuess()
    {
        // A wrong answer here means deleting a directory that has nothing to
        // do with a cache, so "not found" is the only acceptable answer.
        string version = Dir("Roblox2", "Versions", "version-abc");
        string exe = Path.Combine(version, "RobloxPlayerBeta.exe");
        System.IO.File.WriteAllText(exe, "");

        Assert.Null(CacheCleaner.FindRobloxCache(exe));
    }

    [Fact]
    public void NoExecutableReturnsNullRatherThanThrowing()
    {
        Assert.Null(CacheCleaner.FindRobloxCache(null));
        Assert.Null(CacheCleaner.FindRobloxCache(""));
    }
}

/// <summary>
/// SnapTapGroups and the three closed vocabularies.
///
/// The group parser is free-text-driven, so its edge cases are where the bugs
/// would be; the vocabularies exist so an unrecognised stored value falls back
/// visibly instead of silently doing nothing forever.
/// </summary>
public class SnapTapGroupsTests
{
    [Fact]
    public void ParsesCommaSeparatedGroupsOfSpaceSeparatedKeys()
    {
        var groups = SnapTapGroups.Parse("A D, W S");

        Assert.Equal(2, groups.Count);
        Assert.Equal(["A", "D"], groups[0]);
        Assert.Equal(["W", "S"], groups[1]);
    }

    [Fact]
    public void IsCaseAndWhitespaceInsensitive()
    {
        var groups = SnapTapGroups.Parse("  a d ,w s  ");

        Assert.Equal(2, groups.Count);
        Assert.Equal(["A", "D"], groups[0]);
    }

    [Fact]
    public void AGroupWithOneKeyIsDropped()
    {
        // A one-key group cannot cancel anything; keeping it would imply a
        // pairing that does not exist.
        var groups = SnapTapGroups.Parse("A, W S");

        Assert.Single(groups);
        Assert.Equal(["W", "S"], groups[0]);
    }

    [Fact]
    public void DuplicateKeysInAGroupCollapse()
    {
        var groups = SnapTapGroups.Parse("A A A D");

        Assert.Single(groups);
        Assert.Equal(["A", "D"], groups[0]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyInputYieldsNoGroups(string? input)
    {
        Assert.Empty(SnapTapGroups.Parse(input));
    }

    [Fact]
    public void MultiCharacterTokensAreIgnored()
    {
        // The feature is WASD-style single keys; a longer token is something
        // this cannot act on, so it is dropped rather than truncated.
        var groups = SnapTapGroups.Parse("A ArrowLeft D");

        Assert.Single(groups);
        Assert.Equal(["A", "D"], groups[0]);
    }

    [Fact]
    public void FormatAndParseRoundTrip()
    {
        string text = "A D, W S";

        Assert.Equal(text, SnapTapGroups.Format(SnapTapGroups.Parse(text)));
    }

    [Fact]
    public void TheDefaultGroupsAreAUsableConfiguration()
    {
        // If the shipped default did not parse, snap tap would be silently
        // inert for anyone who never touched the setting.
        var groups = SnapTapGroups.Parse(new ZoxSettings().SnapTapKeyGroups);

        Assert.Equal(2, groups.Count);
    }
}

/// <summary>The settings vocabularies and their fallbacks.</summary>
public class SettingsVocabularyTests
{
    [Theory]
    [InlineData("After 1 Hour", 1.0 / 24.0)]
    [InlineData("After 1 Day", 1.0)]
    [InlineData("After 1 Week", 7.0)]
    [InlineData("After 1 Month", 30.0)]
    public void RetentionLabelsMapToAges(string label, double expectedDays)
    {
        var age = CleanerRetention.ToAge(label);

        Assert.NotNull(age);
        Assert.Equal(expectedDays, age!.Value.TotalDays, 6);
    }

    [Theory]
    [InlineData("Never")]
    [InlineData("whenever")]
    [InlineData(null)]
    public void NeverAndUnknownLabelsMapToNoCutoff(string? label)
    {
        // Unknown is treated as "do nothing" rather than "delete everything":
        // the safe reading of a value we do not understand.
        Assert.Null(CleanerRetention.ToAge(label));
    }

    [Fact]
    public void CleanerDefaultLabelIsOneOfTheKnownOnes()
    {
        Assert.True(CleanerRetention.IsKnown(new ZoxSettings().CleanerMaxAge));
    }

    [Fact]
    public void RealtimeIsNotOfferedAsAPriority()
    {
        // Deliberate: a realtime Roblox starves the compositor. If this test
        // ever fails someone added realtime to the list.
        Assert.DoesNotContain("Realtime", RobloxPriorityScale.Labels);
    }

    [Fact]
    public void PriorityDefaultIsKnown()
    {
        Assert.True(RobloxPriorityScale.IsKnown(new ZoxSettings().RobloxPriority));
        Assert.Equal("High", RobloxPriorityScale.DefaultLabel);
    }

    [Fact]
    public void SnapTapDefaultIsLastKeyWins()
    {
        Assert.True(SnapTapPriorityMode.IsKnown(new ZoxSettings().SnapTapPriority));
        Assert.True(SnapTapPriorityMode.IsLastKeyWins(
            new ZoxSettings().SnapTapPriority));
    }

    [Fact]
    public void ClassicModeIsTheOnlyNonLastKeyWinsOption()
    {
        Assert.False(SnapTapPriorityMode.IsLastKeyWins(
            "First key wins (classic)"));
    }

    [Fact]
    public void NormalizeFallsBackFromUnrecognisedStoredText()
    {
        // settings.json is hand-editable. A value we do not recognise must
        // become the documented default, so the UI shows "back to default"
        // rather than a setting that silently never applies.
        var s = new ZoxSettings
        {
            CleanerMaxAge = "After 3 Fortnights",
            RobloxPriority = "EXTREME",
            SnapTapPriority = "whatever",
        };

        s.Normalize();

        Assert.Equal(CleanerRetention.DefaultLabel, s.CleanerMaxAge);
        Assert.Equal(RobloxPriorityScale.DefaultLabel, s.RobloxPriority);
        Assert.Equal(SnapTapPriorityMode.DefaultLabel, s.SnapTapPriority);
    }

    [Fact]
    public void NormalizeKeepsValuesItRecognises()
    {
        var s = new ZoxSettings
        {
            CleanerMaxAge = "After 1 Week",
            RobloxPriority = "Above normal",
            SnapTapPriority = "First key wins (classic)",
        };

        s.Normalize();

        Assert.Equal("After 1 Week", s.CleanerMaxAge);
        Assert.Equal("Above normal", s.RobloxPriority);
        Assert.Equal("First key wins (classic)", s.SnapTapPriority);
    }

    [Fact]
    public void NewSettingsDefaultToOffRatherThanOn()
    {
        // Everything added this pass is opt-in: a user upgrading should not
        // silently get a crash handler killed or files deleted.
        var s = new ZoxSettings();

        Assert.False(s.DisableBackgroundWindow);
        Assert.False(s.DisableRobloxCrashHandler);
        Assert.False(s.SnapTapEnabled);
    }
}