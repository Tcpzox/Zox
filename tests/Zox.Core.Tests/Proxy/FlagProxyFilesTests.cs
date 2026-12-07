using System.Text;
using System.Text.Json.Nodes;
using Zox.Core.Proxy;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// The files the flag proxy edits: the machine's hosts file, Roblox's bundled
/// trust store, and the client's settings cache.
///
/// All three belong to something else, so "restore exactly what was there" is
/// the property under test — a proxy that leaves a stray hosts line breaks
/// Roblox for good, not just while Zox runs.
/// </summary>
public class HostsFileTests
{
    private static string TempFile(string content)
    {
        string path = Path.Combine(Path.GetTempPath(),
            "zox-hosts-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void Applying_adds_marked_lines_and_removing_leaves_the_rest_untouched()
    {
        string path = TempFile("# Copyright (c) 1993-2009 Microsoft Corp.\r\n" +
                               "127.0.0.1 localhost\r\n");

        try
        {
            Assert.True(HostsFile.TryApply(path, ["settings.example"], out _));

            string applied = File.ReadAllText(path);
            Assert.Contains("127.0.0.1 settings.example # Zox flag proxy", applied);
            Assert.Contains("127.0.0.1 localhost", applied);
            Assert.True(HostsFile.IsApplied(path));

            Assert.True(HostsFile.TryRemove(path, out _));

            string removed = File.ReadAllText(path);
            Assert.DoesNotContain("Zox flag proxy", removed);
            Assert.Contains("127.0.0.1 localhost", removed);
            Assert.False(HostsFile.IsApplied(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Applying_twice_does_not_duplicate_the_entries()
    {
        string path = TempFile("");

        try
        {
            HostsFile.TryApply(path, ["settings.example"], out _);
            HostsFile.TryApply(path, ["settings.example"], out _);

            string text = File.ReadAllText(path);
            int occurrences = text.Split("settings.example").Length - 1;
            Assert.Equal(1, occurrences);
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public class CacertPatcherTests
{
    [Fact]
    public void Patching_inserts_the_ca_and_unpatching_restores_the_bundle()
    {
        string path = Path.Combine(Path.GetTempPath(),
            "zox-cacert-" + Guid.NewGuid().ToString("N"));
        const string original = "# Roblox's bundle\n-----BEGIN CERTIFICATE-----\nAAAA\n-----END CERTIFICATE-----\n";
        File.WriteAllText(path, original);

        try
        {
            Assert.True(CacertPatcher.TryPatch(path, "-----BEGIN CERTIFICATE-----\nZOZ\n-----END CERTIFICATE-----", out _));
            Assert.True(CacertPatcher.IsPatched(path));

            string patched = File.ReadAllText(path);
            Assert.Contains(CacertPatcher.StartMarker, patched);
            Assert.Contains("ZOZ", patched);
            Assert.Contains("AAAA", patched);

            Assert.True(CacertPatcher.TryUnpatch(path, out _));

            string restored = File.ReadAllText(path);
            Assert.DoesNotContain("ZOZ", restored);
            Assert.DoesNotContain(CacertPatcher.StartMarker, restored);
            Assert.Contains("AAAA", restored);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Unpatching_an_unpatched_file_is_a_no_op()
    {
        string path = Path.Combine(Path.GetTempPath(),
            "zox-cacert-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, "unchanged");

        try
        {
            Assert.True(CacertPatcher.TryUnpatch(path, out _));
            Assert.Equal("unchanged", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public class FlagRewriterTests
{
    private const string Document = """
        {
          "applicationSettings": {
            "DFFlagTestAlias": "old",
            "FFlagTestFull": "old",
            "Unrelated": "keep"
          },
          "somethingElse": 7
        }
        """;

    [Fact]
    public void A_prefixed_key_is_matched_by_its_short_name()
    {
        string? rewritten = FlagRewriter.RewriteDocument(Document,
            new Dictionary<string, string> { ["TestAlias"] = "new" });

        Assert.NotNull(rewritten);
        var root = JsonNode.Parse(rewritten!);
        var settings = root!["applicationSettings"]!;

        Assert.Equal("new", settings["DFFlagTestAlias"]!.GetValue<string>());
        Assert.Equal("old", settings["FFlagTestFull"]!.GetValue<string>());
    }

    [Fact]
    public void A_known_full_key_is_overwritten_in_place()
    {
        string? rewritten = FlagRewriter.RewriteDocument(Document,
            new Dictionary<string, string> { ["FFlagTestFull"] = "on" });

        var settings = JsonNode.Parse(rewritten!)!["applicationSettings"]!;
        Assert.Equal("on", settings["FFlagTestFull"]!.GetValue<string>());
    }

    [Fact]
    public void An_unknown_flag_is_added_rather_than_dropped()
    {
        string? rewritten = FlagRewriter.RewriteDocument(Document,
            new Dictionary<string, string> { ["BrandNew"] = "1" });

        var settings = JsonNode.Parse(rewritten!)!["applicationSettings"]!;
        Assert.Equal("1", settings["BrandNew"]!.GetValue<string>());
    }

    [Fact]
    public void The_rest_of_the_document_survives()
    {
        string? rewritten = FlagRewriter.RewriteDocument(Document,
            new Dictionary<string, string> { ["TestAlias"] = "new" });

        var root = JsonNode.Parse(rewritten!)!;
        Assert.Equal("keep", root["applicationSettings"]!["Unrelated"]!.GetValue<string>());
        Assert.Equal(7, root["somethingElse"]!.GetValue<int>());
    }

    [Fact]
    public void A_body_that_is_not_a_settings_document_is_not_rewritten()
    {
        byte[] body = Encoding.UTF8.GetBytes("{\"other\":1}");

        Assert.Null(FlagRewriter.RewriteBody(body,
            new Dictionary<string, string> { ["A"] = "b" }, out int applied));
        Assert.Equal(-1, applied);
    }

    [Fact]
    public void A_settings_body_is_rewritten_as_utf8_json()
    {
        byte[] body = Encoding.UTF8.GetBytes(Document);

        byte[]? rewritten = FlagRewriter.RewriteBody(body,
            new Dictionary<string, string> { ["TestAlias"] = "new" }, out int applied);

        Assert.Equal(1, applied);
        Assert.NotNull(rewritten);

        string text = Encoding.UTF8.GetString(rewritten!);
        Assert.Contains("\"new\"", text);
    }
}

public class RobloxFlagCacheTests
{
    /// <summary>The file as Roblox writes it: header length, header, NUL, JSON.</summary>
    private static void WriteCache(string path, string json, string header = "HDR")
    {
        byte[] headerBytes = Encoding.UTF8.GetBytes(header);
        byte[] jsonBytes = Encoding.UTF8.GetBytes(json);

        var bytes = new byte[4 + headerBytes.Length + 1 + jsonBytes.Length];
        Buffer.BlockCopy(BitConverter.GetBytes(headerBytes.Length), 0, bytes, 0, 4);
        Buffer.BlockCopy(headerBytes, 0, bytes, 4, headerBytes.Length);
        bytes[4 + headerBytes.Length] = 0;
        Buffer.BlockCopy(jsonBytes, 0, bytes, 4 + headerBytes.Length + 1, jsonBytes.Length);

        File.WriteAllBytes(path, bytes);
    }

    [Fact]
    public void The_header_is_preserved_and_the_flags_are_written()
    {
        string path = Path.Combine(Path.GetTempPath(),
            "zox-flagcache-" + Guid.NewGuid().ToString("N"));

        try
        {
            WriteCache(path, """
                { "applicationSettings": { "DFFlagTestAlias": "old" } }
                """);

            Assert.Equal(1, RobloxFlagCache.TryRewrite(path,
                new Dictionary<string, string> { ["TestAlias"] = "new" }));

            byte[] raw = File.ReadAllBytes(path);
            int headerLength = BitConverter.ToInt32(raw, 0);
            Assert.Equal("HDR", Encoding.UTF8.GetString(raw, 4, headerLength));
            Assert.Equal(0, raw[4 + headerLength]);

            var settings = RobloxFlagCache.ReadSettings(path);
            Assert.NotNull(settings);
            Assert.Equal("new", settings!["DFFlagTestAlias"]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_missing_flag_makes_the_watchdog_want_to_prime()
    {
        string path = Path.Combine(Path.GetTempPath(),
            "zox-flagcache-" + Guid.NewGuid().ToString("N"));

        try
        {
            WriteCache(path, """
                { "applicationSettings": { "DFFlagTestAlias": "new" } }
                """);

            var matching = new Dictionary<string, string> { ["TestAlias"] = "new" };
            var drifted = new Dictionary<string, string> { ["TestAlias"] = "different" };
            var missing = new Dictionary<string, string> { ["NeverWritten"] = "1" };

            Assert.False(RobloxFlagCache.NeedsPrime(path, matching));
            Assert.True(RobloxFlagCache.NeedsPrime(path, drifted));
            Assert.True(RobloxFlagCache.NeedsPrime(path, missing));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_file_that_is_not_the_expected_shape_is_left_alone()
    {
        string path = Path.Combine(Path.GetTempPath(),
            "zox-flagcache-" + Guid.NewGuid().ToString("N"));
        File.WriteAllBytes(path, [1, 2, 3]);

        try
        {
            Assert.Equal(-1, RobloxFlagCache.TryRewrite(path,
                new Dictionary<string, string> { ["A"] = "b" }));
            Assert.Null(RobloxFlagCache.ReadSettings(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
