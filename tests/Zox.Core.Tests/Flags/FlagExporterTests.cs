using Zox.Core.Flags;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// FlagExporter: the working / not-injected split, and the promise that an
/// exported file can be read back by the importer that wrote the list.
/// </summary>
public class FlagExporterTests
{
    private static FlagEntry Entry(string name, string value, FlagStatus status) =>
        new(name, value) { Status = status };

    private static FlagStatus[] AllFailures =>
    [
        FlagStatus.Pending, FlagStatus.Rejected, FlagStatus.Reverted,
        FlagStatus.Unsafe, FlagStatus.NoOffset,
    ];

    [Fact]
    public void OnlyOkFlagsAreWorking()
    {
        var flags = new[]
        {
            Entry("A", "true", FlagStatus.Ok),
            Entry("B", "false", FlagStatus.Ok),
        };

        var working = FlagExporter.Select(flags, FlagExportKind.Working);

        Assert.Equal(["A", "B"], working.Select(f => f.Name));
        Assert.Empty(FlagExporter.Select(flags, FlagExportKind.NotInjected));
    }

    [Theory]
    [InlineData(FlagStatus.Pending)]
    [InlineData(FlagStatus.Rejected)]
    [InlineData(FlagStatus.Reverted)]
    [InlineData(FlagStatus.Unsafe)]
    [InlineData(FlagStatus.NoOffset)]
    public void EveryNonOkStatusCountsAsNotInjected(FlagStatus status)
    {
        // The point of the negative branch: "not injected" has to include
        // Pending, because flags that were never attempted are exactly what
        // someone debugging a failed inject wants to see.
        var flags = new[] { Entry("A", "true", status) };

        Assert.Empty(FlagExporter.Select(flags, FlagExportKind.Working));
        Assert.Single(FlagExporter.Select(flags, FlagExportKind.NotInjected));
    }

    [Fact]
    public void TheTwoHalvesPartitionTheListExactly()
    {
        var flags = AllFailures
            .Select((s, i) => Entry($"F{i}", "1", s))
            .Append(Entry("Good1", "1", FlagStatus.Ok))
            .Append(Entry("Good2", "2", FlagStatus.Ok))
            .ToList();

        var working = FlagExporter.Select(flags, FlagExportKind.Working);
        var not = FlagExporter.Select(flags, FlagExportKind.NotInjected);

        Assert.Equal(flags.Count, working.Count + not.Count);
        Assert.Empty(working.Select(f => f.Name).Intersect(not.Select(f => f.Name)));
    }

    [Fact]
    public void OrderIsPreservedSoAnExportDiffsCleanly()
    {
        var flags = new[]
        {
            Entry("Z", "1", FlagStatus.Ok),
            Entry("A", "2", FlagStatus.Ok),
            Entry("M", "3", FlagStatus.Ok),
        };

        Assert.Equal(["Z", "A", "M"],
            FlagExporter.Select(flags, FlagExportKind.Working).Select(f => f.Name));
    }

    [Fact]
    public void CountsMatchSelectWithoutMaterializing()
    {
        var flags = new[]
        {
            Entry("A", "1", FlagStatus.Ok),
            Entry("B", "2", FlagStatus.Rejected),
        };

        Assert.Equal(1, FlagExporter.Count(flags, FlagExportKind.Working));
        Assert.Equal(1, FlagExporter.Count(flags, FlagExportKind.NotInjected));
    }

    [Fact]
    public void ExportedJsonReadsBackWithTheSameValues()
    {
        var flags = new[]
        {
            Entry("FFlagFoo", "true", FlagStatus.Ok),
            Entry("DFIntBar", "60", FlagStatus.Ok),
        };

        var json = FlagExporter.ToJson(
            FlagExporter.Select(flags, FlagExportKind.Working));

        var round = FlagsImporter.Parse(json);

        Assert.Equal(2, round.Count);
        Assert.Equal("FFlagFoo", round[0].Name);
        Assert.Equal("true", round[0].Value);
        Assert.Equal("DFIntBar", round[1].Name);
        Assert.Equal("60", round[1].Value);
    }

    [Fact]
    public void ExportReInfersTypeSoARoundTripIsSelfConsistent()
    {
        // A stale type on the entry (value edited in the table, type not yet
        // re-read) must not be exported: importing it back would then write the
        // wrong number of bytes.
        var flags = new[]
        {
            new FlagEntry { Name = "X", Value = "true", Type = "int",
                            Status = FlagStatus.Ok },
        };

        var round = FlagsImporter.Parse(FlagExporter.ToJson(flags));

        Assert.Equal("bool", round[0].Type);
    }

    [Fact]
    public void AnEmptySelectionExportsAsAnEmptyArray()
    {
        // Valid JSON that parses to nothing, rather than a file that is empty
        // or malformed — the importer has to be able to read it either way.
        string json = FlagExporter.ToJson([]);

        Assert.Equal("[]", json.Replace("\r\n", "\n").Replace("\n", "").Trim());
        Assert.Empty(FlagsImporter.Parse(json));
    }

    [Fact]
    public void NothingIsWorkingBeforeAnyInjectionHappened()
    {
        // Status is transient and only an injection run fills it in, so a
        // fresh list has nothing "working". This is the honest answer and it
        // is what the status line warns about.
        var flags = new[] { Entry("A", "1", FlagStatus.Pending) };

        Assert.Equal(0, FlagExporter.Count(flags, FlagExportKind.Working));
        Assert.Equal(1, FlagExporter.Count(flags, FlagExportKind.NotInjected));
    }

    [Fact]
    public void FileNamesDifferPerHalfAndSortTogether()
    {
        string working = FlagExporter.SuggestFileName(FlagExportKind.Working);
        string not = FlagExporter.SuggestFileName(FlagExportKind.NotInjected);

        Assert.NotEqual(working, not);
        Assert.StartsWith("zox-flags-", working, StringComparison.Ordinal);
        Assert.EndsWith(".json", working, StringComparison.Ordinal);
    }

    [Fact]
    public void FullTakesEveryStatusIncludingOk()
    {
        // Full is the whole list regardless of state — the export a user grabs
        // to move their setup to another machine, not a debugging slice.
        var flags = AllFailures
            .Select((s, i) => Entry($"F{i}", "1", s))
            .Append(Entry("Good", "1", FlagStatus.Ok))
            .ToList();

        var full = FlagExporter.Select(flags, FlagExportKind.Full);

        Assert.Equal(flags.Count, full.Count);
        Assert.Equal(flags.Count,
            FlagExporter.Count(flags, FlagExportKind.Full));
    }

    [Fact]
    public void FullHasItsOwnFileNameAndLabel()
    {
        // Distinct from the two status halves so a saved full list is never
        // mistaken for a debugging slice, and never overwrites one.
        string full = FlagExporter.SuggestFileName(FlagExportKind.Full);

        Assert.NotEqual(FlagExporter.SuggestFileName(FlagExportKind.Working), full);
        Assert.NotEqual(FlagExporter.SuggestFileName(FlagExportKind.NotInjected), full);
        Assert.Equal("full list", FlagExporter.Label(FlagExportKind.Full));
    }

    // ------------------------------------------------- name -> value shape

    [Fact]
    public void TypedListIsStillTheDefaultShape()
    {
        var flags = new[] { Entry("FFlagFoo", "true", FlagStatus.Ok) };

        Assert.Equal(FlagExporter.ToJson(flags, FlagExportFormat.TypedList),
            FlagExporter.ToJson(flags));
    }

    [Fact]
    public void NameValueShapeIsOneObjectTheImporterReadsBack()
    {
        var flags = new[]
        {
            Entry("FFlagFoo", "true", FlagStatus.Ok),
            Entry("DFIntBar", "60", FlagStatus.Ok),
            Entry("SFStringBaz", "hello world", FlagStatus.Ok),
        };

        string json = FlagExporter.ToJson(flags, FlagExportFormat.NameValue);

        Assert.StartsWith("{", json.TrimStart(), StringComparison.Ordinal);

        var round = FlagsImporter.Parse(json);

        Assert.Equal(3, round.Count);
        Assert.Equal("true", round.Single(f => f.Name == "FFlagFoo").Value);
        Assert.Equal("bool", round.Single(f => f.Name == "FFlagFoo").Type);
        Assert.Equal("60", round.Single(f => f.Name == "DFIntBar").Value);
        Assert.Equal("int", round.Single(f => f.Name == "DFIntBar").Type);
        Assert.Equal("hello world", round.Single(f => f.Name == "SFStringBaz").Value);
    }

    [Fact]
    public void NameValueShapeEscapesAValueRatherThanProducingBrokenJson()
    {
        var flags = new[] { Entry("SFStringFoo", "say \"hi\"", FlagStatus.Ok) };

        var round = FlagsImporter.Parse(
            FlagExporter.ToJson(flags, FlagExportFormat.NameValue));

        Assert.Single(round);
        Assert.Equal("say \"hi\"", round[0].Value);
    }

    [Fact]
    public void NameValueShapeKeepsTheFirstOccurrenceOfARepeatedName()
    {
        // An object cannot carry the same property twice and mean two things;
        // the first spelling wins, the same as a clipboard copy does.
        var flags = new[]
        {
            Entry("FFlagFoo", "true", FlagStatus.Ok),
            Entry("fflagfoo", "false", FlagStatus.Ok),
        };

        var round = FlagsImporter.Parse(
            FlagExporter.ToJson(flags, FlagExportFormat.NameValue));

        Assert.Single(round);
        Assert.Equal("FFlagFoo", round[0].Name);
        Assert.Equal("true", round[0].Value);
    }

    [Fact]
    public void NameValueHasItsOwnFileNameSoAnExportCannotOverwriteTheTypedOne()
    {
        string typed = FlagExporter.SuggestFileName(
            FlagExportKind.Full, FlagExportFormat.TypedList);
        string simple = FlagExporter.SuggestFileName(
            FlagExportKind.Full, FlagExportFormat.NameValue);

        Assert.NotEqual(typed, simple);
        Assert.EndsWith("-simple.json", simple, StringComparison.Ordinal);
    }

    [Fact]
    public void EachFormatHasItsOwnLabelForTheStatusLine()
    {
        Assert.NotEqual(
            FlagExporter.FormatLabel(FlagExportFormat.TypedList),
            FlagExporter.FormatLabel(FlagExportFormat.NameValue));
    }
}