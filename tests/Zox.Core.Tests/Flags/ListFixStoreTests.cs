using Zox.Core.Flags;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// <see cref="ListFixStore"/> — the marks that let a Listfix session be
/// resumed. The tests care about three promises: a part's verdict follows its
/// flags (not a part number), a crash mark outranks a pass, and the file round
/// trips without the page having to remember anything in memory.
/// </summary>
public sealed class ListFixStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(),
        "zox-listfix-" + Guid.NewGuid());
    private readonly string _path;

    public ListFixStoreTests() => _path = Path.Combine(_dir, "listfix.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void MissingFileMeansNothingIsMarked()
    {
        var store = new ListFixStore(_path);

        Assert.Equal(PartVerdict.Untested, store.VerdictOf(["FFlagA", "FFlagB"]));
        Assert.Equal(0, store.PassedCount);
        Assert.Equal(0, store.CrashedCount);
    }

    [Fact]
    public void AWholePartMarkedPassedReadsPassed()
    {
        var store = new ListFixStore(_path);

        store.MarkPassed(["FFlagA", "FFlagB"]);

        Assert.Equal(PartVerdict.Passed, store.VerdictOf(["FFlagA", "FFlagB"]));
        Assert.Equal(2, store.PassedCount);
    }

    [Fact]
    public void OneCrashMarkMakesTheWholePartCrashed()
    {
        var store = new ListFixStore(_path);

        store.MarkPassed(["FFlagA", "FFlagB"]);
        store.MarkCrashed(["FFlagB"]);

        Assert.Equal(PartVerdict.Crashed, store.VerdictOf(["FFlagA", "FFlagB"]));
        Assert.Equal(1, store.PassedCount);
        Assert.Equal(1, store.CrashedCount);
    }

    [Fact]
    public void SomePassedFlagsReadAsPartlyPassedNotUntested()
    {
        var store = new ListFixStore(_path);

        store.MarkPassed(["FFlagA"]);

        Assert.Equal(PartVerdict.PartlyPassed,
            store.VerdictOf(["FFlagA", "FFlagB"]));
    }

    [Fact]
    public void MarkingOneVerdictReplacesTheOther()
    {
        var store = new ListFixStore(_path);

        store.MarkCrashed(["FFlagA"]);
        store.MarkPassed(["FFlagA"]);

        Assert.Equal(PartVerdict.Passed, store.VerdictOf(["FFlagA"]));
        Assert.Equal(0, store.CrashedCount);
    }

    [Fact]
    public void ClearRemovesAPartFromBothVerdicts()
    {
        var store = new ListFixStore(_path);
        store.MarkPassed(["FFlagA"]);
        store.MarkCrashed(["FFlagB"]);

        store.Clear(["FFlagA", "FFlagB"]);

        Assert.Equal(PartVerdict.Untested, store.VerdictOf(["FFlagA", "FFlagB"]));
        Assert.Equal(0, store.PassedCount);
        Assert.Equal(0, store.CrashedCount);
    }

    [Fact]
    public void MarksAreCaseInsensitiveLikeEveryOtherFlagLookup()
    {
        var store = new ListFixStore(_path);
        store.MarkPassed(["  FFlagA  "]);

        Assert.Equal(PartVerdict.Passed, store.VerdictOf(["fflaga"]));
    }

    [Fact]
    public void SaveThenLoadRoundTripsBothLists()
    {
        var store = new ListFixStore(_path);
        store.MarkPassed(["FFlagA"]);
        store.MarkCrashed(["DFIntB"]);

        Assert.True(store.Save());
        var reloaded = new ListFixStore(_path);

        Assert.Equal(PartVerdict.Passed, reloaded.VerdictOf(["FFlagA"]));
        Assert.Equal(PartVerdict.Crashed, reloaded.VerdictOf(["DFIntB"]));
    }

    [Fact]
    public void ACorruptFileLoadsNoMarksInsteadOfThrowing()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_path, "{ not json");

        var store = new ListFixStore(_path);

        Assert.Equal(PartVerdict.Untested, store.VerdictOf(["FFlagA"]));
    }

    [Fact]
    public void AHandEditedNameInBothListsCountsAsCrashed()
    {
        // Crash is the stronger claim: if a name ever appears in both lists,
        // treating it as passed would hide the flag that is breaking things.
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_path,
            """{ "passed": ["FFlagA"], "crashed": ["FFlagA"] }""");

        var store = new ListFixStore(_path);

        Assert.Equal(PartVerdict.Crashed, store.VerdictOf(["FFlagA"]));
        Assert.Equal(0, store.PassedCount);
        Assert.Equal(1, store.CrashedCount);
    }

    [Fact]
    public void MarksSurviveADifferentPartSize()
    {
        // The whole reason marks are stored by flag name: dropping from 10 per
        // part to 5 must keep the first half's "passed" and leave the rest
        // untested, rather than shifting the mark onto different flags.
        var store = new ListFixStore(_path);
        var flags = Enumerable.Range(1, 20).Select(i => $"FFlag{i}").ToList();

        var coarse = ListFix.Split(flags, 10);
        store.MarkPassed(coarse[0]);

        var fine = ListFix.Split(flags, 5);

        Assert.Equal(PartVerdict.Passed,
            store.VerdictOf(fine[0]));
        Assert.Equal(PartVerdict.Passed,
            store.VerdictOf(fine[1]));
        Assert.Equal(PartVerdict.Untested,
            store.VerdictOf(fine[2]));
        Assert.Equal(PartVerdict.Untested,
            store.VerdictOf(fine[3]));
    }
}
