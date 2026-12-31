using System.IO;
using Zox.Core.Injection;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// <see cref="FpsCapManager"/> - writing FramerateCap into Roblox's
/// GlobalBasicSettings_13.xml.
///
/// The field failure this guards: Roblox can leave the XML with the ReadOnly
/// attribute set, and File.Move(tmp, path, overwrite: true) throws
/// UnauthorizedAccessException even though the folder is writable. The write
/// must clear that attribute, survive a stale .tmp, and keep one entry when
/// an older build already left two FramerateCap lines behind.
/// </summary>
public class FpsCapManagerTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "zox-fps-" + Guid.NewGuid().ToString("N"));

    private string SettingsPath => Path.Combine(_dir, "GlobalBasicSettings_13.xml");

    public FpsCapManagerTests()
    {
        Directory.CreateDirectory(_dir);
        FpsCapManager.SetPathForTests(SettingsPath);
    }

    public void Dispose()
    {
        FpsCapManager.SetPathForTests(null);
        try
        {
            foreach (string file in Directory.EnumerateFiles(_dir))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // scratch cleanup only
        }
    }

    private const string SampleXml = """
        <roblox version="4">
          <Item class="UserGameSettings">
            <Properties>
              <int name="FramerateCap">60</int>
              <bool name="Fullscreen">false</bool>
            </Properties>
          </Item>
        </roblox>
        """;

    [Fact]
    public void ApplyCap_replaces_the_existing_entry_and_stays_single()
    {
        string text = SampleXml + "\n";

        string? result = FpsCapManager.ApplyCap(text, 9999);

        Assert.NotNull(result);
        Assert.Contains("<int name=\"FramerateCap\"> 9999 </int>", result);
        Assert.DoesNotContain(">60<", result);
        Assert.Equal(1, CountOccurrences(result!, "FramerateCap"));
    }

    [Fact]
    public void ApplyCap_dedupes_multiple_entries_left_by_older_builds()
    {
        string text = SampleXml.Replace(
            "<bool name=\"Fullscreen\">false</bool>",
            "<int name=\"FramerateCap\">60</int>\n      <bool name=\"Fullscreen\">false</bool>");

        string? result = FpsCapManager.ApplyCap(text, 9999);

        Assert.NotNull(result);
        Assert.Equal(1, CountOccurrences(result!, "FramerateCap"));
        Assert.Contains("<int name=\"FramerateCap\"> 9999 </int>", result);
    }

    [Fact]
    public void ApplyCap_inserts_before_the_closing_settings_tag()
    {
        string text = "<settings>\n  <bool name=\"Fullscreen\">false</bool>\n</settings>";

        string? result = FpsCapManager.ApplyCap(text, 120);

        Assert.NotNull(result);
        Assert.Equal(1, CountOccurrences(result!, "FramerateCap"));
        Assert.True(result!.IndexOf("FramerateCap", StringComparison.Ordinal) <
                    result.IndexOf("</settings>", StringComparison.Ordinal));
    }

    [Fact]
    public void ApplyCap_refuses_xml_without_a_closing_settings_tag()
    {
        Assert.Null(FpsCapManager.ApplyCap("<roblox>broken", 120));
    }

    [Fact]
    public void WriteCap_overwrites_a_readonly_settings_file()
    {
        File.WriteAllText(SettingsPath, SampleXml);
        File.SetAttributes(SettingsPath, FileAttributes.ReadOnly);

        bool ok = FpsCapManager.WriteCap(9999);

        Assert.True(ok);
        Assert.Contains("9999", File.ReadAllText(SettingsPath));
        Assert.False(File.GetAttributes(SettingsPath).HasFlag(FileAttributes.ReadOnly));
    }

    [Fact]
    public void WriteCap_drops_a_stale_tmp_file_and_leaves_no_tmp_behind()
    {
        File.WriteAllText(SettingsPath, SampleXml);
        string tmp = SettingsPath + ".tmp";
        File.WriteAllText(tmp, "stale");
        File.SetAttributes(tmp, FileAttributes.ReadOnly);

        bool ok = FpsCapManager.WriteCap(144);

        Assert.True(ok);
        Assert.False(File.Exists(tmp));
        Assert.Contains("144", File.ReadAllText(SettingsPath));
    }

    [Fact]
    public void WriteCap_creates_the_file_when_missing()
    {
        bool ok = FpsCapManager.WriteCap(240);

        Assert.True(ok);
        Assert.True(File.Exists(SettingsPath));
        Assert.Contains("240", File.ReadAllText(SettingsPath));
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }
}
