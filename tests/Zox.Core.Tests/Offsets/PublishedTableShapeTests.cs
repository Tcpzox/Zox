using Zox.Core.Cheats;
using Zox.Core.Offsets;
using Xunit;

namespace Zox.Core.Tests.Offsets;

/// <summary>
/// The tables Zox fetches now come from our own publisher
/// (github.com/Tcpzox/zox-offsets), whose files are written by
/// <c>tools/ZoxOffsets/Table.cs</c>. These pin the shape that file writes to the
/// parsers that consume it: quoted-hex values, a flat <c>offsets</c> map, the
/// build id under <c>metadata.client_version</c>, and dotted struct keys.
///
/// If either side drifts (a number instead of "0x…" would be read as DECIMAL and
/// every offset would be wrong by a factor of ten per digit), this fails here
/// instead of in a running game.
/// </summary>
public class PublishedTableShapeTests
{
    private const string FFlagsJson = """
    {
      "metadata": {
        "client_version": "version-a6be0dc9d0dd480e",
        "generated_at": "2026-12-07T12:58:47Z",
        "dumped_at": "2026-12-07T12:58:47Z",
        "count": 2,
        "kind": "fflags",
        "generator": "zox-offsets 1.0.0",
        "sources": [
          { "name": "offsets.imtheo.lol", "url": "https://offsets.imtheo.lol", "entries": 2, "matched": 0, "kind": "fflags" }
        ]
      },
      "offsets": {
        "FFlagFeatureMatchingEnabled": "0x82b7ca0",
        "DFIntTaskSchedulerMaxFPS": "0x1f8"
      }
    }
    """;

    private const string StructJson = """
    {
      "metadata": {
        "client_version": "version-a6be0dc9d0dd480e",
        "count": 2,
        "kind": "struct"
      },
      "offsets": {
        "FakeDataModel.Pointer": "0x8f64f10",
        "VisualEngine.ViewMatrix": "0x1b0"
      }
    }
    """;

    [Fact]
    public void The_published_flag_table_parses_as_hex_and_names_its_build()
    {
        var (map, _) = OffsetParser.ParseJsonTable(FFlagsJson);

        Assert.Equal(0x82b7ca0UL, map["FFlagFeatureMatchingEnabled"]);
        Assert.Equal(0x1f8UL, map["DFIntTaskSchedulerMaxFPS"]);

        // A number here would have been decimal: "0x" is what makes it an address.
        Assert.NotEqual(82_000_000UL, map["FFlagFeatureMatchingEnabled"]);

        Assert.Equal("version-a6be0dc9d0dd480e", OffsetParser.FindVersion(FFlagsJson));
    }

    [Fact]
    public void The_published_struct_table_keeps_its_dotted_keys()
    {
        var map = CheatOffsetParser.Parse(StructJson);

        Assert.Equal(0x8f64f10UL, map["FakeDataModel.Pointer"]);
        Assert.Equal(0x1b0UL, map["VisualEngine.ViewMatrix"]);
    }
}
