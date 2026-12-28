using System.Text;
using Zox.Core.Cheats;
using Xunit;

namespace Zox.Core.Tests;

public class CheatOffsetParserTests
{
    [Fact]
    public void Hpp_drops_the_wrapper_namespace_and_keeps_the_path()
    {
        const string hpp = """
            namespace Offsets {
                namespace Camera {
                    constexpr uintptr_t Rotation = 0x1C;
                    inline constexpr uintptr_t FieldOfView = 0x140;
                }
                namespace Primitive {
                    constexpr uintptr_t Position = 0xEC;
                }
            }
            """;

        var map = CheatOffsetParser.ParseHpp(hpp);

        Assert.Equal(0x1CUL, map["Camera.Rotation"]);
        Assert.Equal(0x140UL, map["Camera.FieldOfView"]);
        Assert.Equal(0xECUL, map["Primitive.Position"]);
        Assert.DoesNotContain("Offsets.Camera.Rotation", map.Keys);
    }

    [Fact]
    public void Hpp_with_a_single_namespace_keeps_the_bare_name()
    {
        var map = CheatOffsetParser.ParseHpp("""
            namespace Offsets {
                constexpr uintptr_t Rotation = 0x1C;
            }
            """);

        Assert.Equal(0x1CUL, map["Rotation"]);
    }

    [Fact]
    public void Json_reads_decimal_numbers_and_hex_strings()
    {
        const string json = """
            { "offsets": { "Camera.Rotation": 216, "Primitive.Size": "0x1BC" } }
            """;

        var map = CheatOffsetParser.ParseJson(json);

        Assert.Equal(216UL, map["Camera.Rotation"]);
        Assert.Equal(0x1BCUL, map["Primitive.Size"]);
    }

    [Fact]
    public void A_broken_json_body_is_an_empty_table_not_a_throw()
    {
        Assert.Empty(CheatOffsetParser.ParseJson("<html>rate limited</html>"));
    }

    [Fact]
    public void Json_with_trailing_commas_like_the_published_struct_dump_parses()
    {
        // The zox-offsets struct file has a trailing comma in its metadata
        // block; strict parsing rejected the whole file ("0 entries, not a
        // layout") and the merge never saw its keys.
        const string json = """
            {
              "metadata": {
                "client_version": "version-c1f9d027352b4852",
                "count": 3,
              },
              "offsets": {
                "Primitive.Size": "0x1c4",
                "Primitive.CanCollide": "0x1be",
                "Primitive.Anchored": "0x1be",
              }
            }
            """;

        var map = CheatOffsetParser.ParseJson(json);

        Assert.Equal(3, map.Count);
        Assert.Equal(0x1c4UL, map["Primitive.Size"]);
        Assert.Equal(0x1beUL, map["Primitive.CanCollide"]);
        Assert.False(map.Keys.Any(k => k.StartsWith("metadata", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_version_header_is_read_back()
    {
        Assert.Equal("version-02c37bc51a384b8f",
            CheatOffsetParser.FindVersion("// Roblox Version : version-02c37bc51a384b8f\n"));
    }
}

public class CheatOffsetTableTests
{
    [Fact]
    public void The_shipped_table_is_usable()
    {
        var table = CheatOffsetTable.Defaults;

        Assert.True(table.IsUsable);
        Assert.True(table.Count >= CheatOffsetTable.MinValidEntries);
        Assert.Equal(216, table.CameraRotation);
    }

    [Fact]
    public void Merge_overrides_by_name_and_counts_only_real_changes()
    {
        var table = CheatOffsetTable.Defaults;
        ulong oldRotation = (ulong)table.CameraRotation;

        Assert.Equal(1, table.Merge(new Dictionary<string, ulong>
        {
            ["Camera.Rotation"] = 0x777,
        }));

        Assert.Equal(0x777, table.CameraRotation);

        // Merging the same value again changed nothing.
        Assert.Equal(0, table.Merge(new Dictionary<string, ulong>
        {
            ["Camera.Rotation"] = 0x777,
        }));

        Assert.NotEqual(oldRotation, (ulong)table.CameraRotation);
    }

    [Fact]
    public void A_zero_offset_is_a_real_offset_and_is_merged()
    {
        // `Instance.Name = 0x0` is how a real dump describes "the name starts at
        // the container". Dropping zeros kept a stale 8 and every name read came
        // out "unknown" — this test pins the fix.
        var table = new CheatOffsetTable(new Dictionary<string, ulong>
        {
            ["Instance.Name"] = 8,
        });

        Assert.Equal(1, table.Merge(new Dictionary<string, ulong> { ["Instance.Name"] = 0 }));
        Assert.Equal(0, table.InstanceName);
    }

    [Fact]
    public void A_zero_in_a_critical_key_makes_the_table_unusable()
    {
        var table = CheatOffsetTable.Defaults;
        table.Merge(new Dictionary<string, ulong> { ["VisualEngine.ViewMatrix"] = 0 });

        Assert.False(table.IsUsable);
    }

    [Fact]
    public void A_dump_with_no_camera_frame_is_still_usable()
    {
        // The live dump for version-a6be0dc9d0dd480e reports 0 for both camera
        // CFrame fields (the object holds them at +192/+228, which GameSession
        // resolves geometrically). Requiring the dump's number here made every
        // attach fail with `win32 0` and switched off the aimbot, the ESP, the
        // FOV and movement together.
        var table = CheatOffsetTable.Defaults;
        table.Merge(new Dictionary<string, ulong>
        {
            ["Camera.Rotation"] = 0,
            ["Camera.Position"] = 0,
        });

        Assert.True(table.IsUsable);
        Assert.Equal(0, table.CameraRotation);
    }

    [Fact]
    public void A_table_missing_the_roots_is_not_usable()
    {
        var table = new CheatOffsetTable(new Dictionary<string, ulong>
        {
            ["Camera.Rotation"] = 0x1C,
        });

        Assert.False(table.IsUsable);
    }

    [Fact]
    public void The_cache_round_trips_with_its_build_stamp()
    {
        string dir = Path.Combine(Path.GetTempPath(), "zox-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "cheat_offsets.json");

        try
        {
            var table = CheatOffsetTable.Defaults;
            table.Merge(new Dictionary<string, ulong> { ["Camera.Rotation"] = 0x321 });

            var store = new CheatOffsetStore(path);
            Assert.True(store.Save(table, "version-abc"));

            var (loaded, version) = new CheatOffsetStore(path).Load();

            Assert.NotNull(loaded);
            Assert.Equal("version-abc", version);
            Assert.Equal(0x321, loaded!.CameraRotation);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void A_corrupt_cache_loads_as_no_cache()
    {
        string dir = Path.Combine(Path.GetTempPath(), "zox-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "cheat_offsets.json");
        File.WriteAllText(path, "{ not json");

        try
        {
            var (loaded, _) = new CheatOffsetStore(path).Load();
            Assert.Null(loaded);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void The_dump_urls_try_the_live_route_first_then_community_then_our_own()
    {
        var urls = CheatOffsetFetcher.UrlsFor("version-02c37bc51a384b8f");

        Assert.Equal(4, urls.Length);
        // The LIVE route is unversioned on purpose: a Roblox update must not
        // change the address, or every feature breaks after a deploy.
        Assert.Equal("https://getvexor.fyi/offsets.json", urls[0]);
        Assert.Contains("getvexor.fyi", urls[1]);
        Assert.Contains("version-02c37bc51a384b8f", urls[1]);
        // Community table for this exact build: before our own fallback, but
        // after the authoritative live route and checked by the caller's probe.
        Assert.Equal("https://zox-board.zoxboard.workers.dev/offsets/struct/version-02c37bc51a384b8f", urls[2]);
        Assert.Contains("zox-offsets", urls[3]);
        Assert.Contains("version-02c37bc51a384b8f", urls[3]);
        Assert.Empty(CheatOffsetFetcher.UrlsFor(""));

        // A non-build string still gets the getvexor routes, not a bad community URL.
        var odd = CheatOffsetFetcher.UrlsFor("version-abc");
        Assert.Equal(3, odd.Length);
        Assert.Equal("https://getvexor.fyi/offsets.json", odd[0]);
    }

    [Fact]
    public async Task A_table_that_fails_the_live_check_is_skipped_for_the_next_source()
    {
        static string TableJson(int rotation)
        {
            var entries = new List<string> { $"\"Camera.Rotation\": {rotation}" };
            for (int i = 0; i < CheatOffsetTable.MinValidEntries; i++)
                entries.Add($"\"Test.Key{i}\": {i + 1}");
            return "{ \"offsets\": { " + string.Join(", ", entries) + " } }";
        }

        // The first URL (the live getvexor route) returns a complete-looking
        // table the live check rejects; the versioned route must then be used.
        var handler = new Handler(req =>
        {
            bool versioned = req.RequestUri!.AbsoluteUri.Contains("/version-", StringComparison.Ordinal);
            string body = TableJson(versioned ? 192 : 999);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(body),
            });
        });

        using var http = new HttpClient(handler);
        using var fetcher = new CheatOffsetFetcher(http)
        {
            Validate = table => table.CameraRotation == 192,
        };

        var (table, _, errors) = await fetcher.FetchAsync("version-02c37bc51a384b8f");

        Assert.NotNull(table);
        Assert.Equal(192, table!.CameraRotation);
        Assert.Contains(errors, e => e.Contains("failed the live check"));
    }

    [Fact]
    public void MergeMissing_adds_absent_keys_and_never_overrides_a_key_the_base_names()
    {
        var table = new CheatOffsetTable();
        table.Merge(new Dictionary<string, ulong>
        {
            ["Camera.Rotation"] = 192,
            ["Primitive.Flags"] = 81,
        });

        int added = table.MergeMissing(new Dictionary<string, ulong>
        {
            ["Camera.Rotation"] = 216,          // base wins
            ["Primitive.Flags"] = 446,          // base wins
            ["Primitive.CanCollide"] = 0x1be,   // absent: added
            ["Primitive.Anchored"] = 0x1be,     // absent: added
        });

        Assert.Equal(2, added);
        Assert.Equal(192, table.CameraRotation);
        Assert.Equal(0x1beL, table.PrimitiveFlags);   // dump key now resolves
        // The same keys again are all present: nothing more is added.
        Assert.Equal(0, table.MergeMissing(new Dictionary<string, ulong>
        {
            ["Primitive.CanCollide"] = 0x1be,
        }));
    }

    [Fact]
    public async Task A_second_source_that_passes_fills_the_keys_the_first_table_lacks()
    {
        static string Body(bool dump)
        {
            var entries = new List<string> { "\"Camera.Rotation\": " + (dump ? 192 : 100) };
            if (dump)
            {
                entries.Add("\"Primitive.CanCollide\": \"0x1be\"");
                entries.Add("\"Primitive.Anchored\": \"0x1be\"");
            }
            else
            {
                entries.Add("\"Primitive.Flags\": 81");
            }
            for (int i = 0; i < CheatOffsetTable.MinValidEntries; i++)
                entries.Add($"\"Test.Key{i}\": {i + 1}");
            return "{ \"offsets\": { " + string.Join(", ", entries) + " } }";
        }

        // The live getvexor route answers first and passes; the per-build
        // zox-offsets dump (later URL) carries Primitive.CanCollide which the
        // live table lacks. Stopping at the first table left it missing.
        var handler = new Handler(req =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url == "https://getvexor.fyi/offsets.json")
                return Task.FromResult(Ok(Body(dump: false)));
            if (url.Contains("raw.githubusercontent.com", StringComparison.Ordinal))
                return Task.FromResult(Ok(Body(dump: true)));
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        });

        using var http = new HttpClient(handler);
        using var fetcher = new CheatOffsetFetcher(http)
        {
            Validate = table => table.CameraRotation is 100 or 192,
        };

        var (table, source, _) = await fetcher.FetchAsync("version-02c37bc51a384b8f");

        Assert.NotNull(table);
        Assert.Equal("getvexor.fyi", source);
        Assert.Equal(100, table!.CameraRotation);       // base value kept
        Assert.Equal(0x1beL, table.PrimitiveFlags);     // dump key merged in
        Assert.True(table.Count >= CheatOffsetTable.MinValidEntries + 2);

        static HttpResponseMessage Ok(string body) =>
            new(System.Net.HttpStatusCode.OK) { Content = new StringContent(body) };
    }

    [Fact]
    public async Task A_second_source_that_fails_the_live_check_is_not_merged()
    {
        static string Body(bool later)
        {
            var entries = new List<string>
            {
                "\"Camera.Rotation\": 100",
                "\"Primitive.CanCollide\": \"0x1be\"",
            };
            if (later)
                entries.Add("\"Primitive.Anchored\": \"0x1be\"");
            for (int i = 0; i < CheatOffsetTable.MinValidEntries; i++)
                entries.Add($"\"Test.Key{i}\": {i + 1}");
            return "{ \"offsets\": { " + string.Join(", ", entries) + " } }";
        }

        var handler = new Handler(req =>
        {
            bool first = req.RequestUri!.AbsoluteUri == "https://getvexor.fyi/offsets.json";
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(Body(later: !first)),
            });
        });

        // Accept only the first request's table; any later one is "wrong for
        // the running client" and must not contribute keys.
        int calls = 0;
        using var http = new HttpClient(handler);
        using var fetcher = new CheatOffsetFetcher(http)
        {
            Validate = _ => Interlocked.Increment(ref calls) == 1,
        };

        var (table, _, _) = await fetcher.FetchAsync("version-02c37bc51a384b8f");

        Assert.NotNull(table);
        Assert.Equal(100, table!.CameraRotation);
        Assert.Equal(0x1beL, table.PrimitiveFlags);     // came from the first table itself
        Assert.False(table.Has("Primitive.Anchored"));  // only the rejected later table had it
    }

    [Fact]
    public void Community_upload_validates_the_build_id_and_table_shape()
    {
        Assert.True(CommunityOffsets.IsValidVersion("version-02c37bc51a384b8f"));
        Assert.False(CommunityOffsets.IsValidVersion("version-abc"));
        Assert.False(CommunityOffsets.IsValidVersion(""));
        Assert.False(CommunityOffsets.IsValidVersion(null));
        Assert.Equal("https://zox-board.zoxboard.workers.dev/offsets/struct/version-02c37bc51a384b8f",
            CommunityOffsets.TableUrl("version-02c37bc51a384b8f"));
    }

    [Fact]
    public async Task Community_upload_posts_the_table_and_reports_the_result()
    {
        Uri? posted = null;
        string? bodyText = null;
        var handler = new Handler(async req =>
        {
            posted = req.RequestUri;
            bodyText = await req.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
        });

        var values = new Dictionary<string, ulong> { ["Camera.Rotation"] = 176 };
        for (int i = 0; i < CheatOffsetTable.MinValidEntries; i++)
            values[$"Test.Key{i}"] = (ulong)(i + 1);

        using var http = new HttpClient(handler);
        var (ok, message) = await CommunityOffsets.UploadAsync(
            "version-02c37bc51a384b8f", values, http);

        Assert.True(ok);
        Assert.Contains("version-02c37bc51a384b8f", message);
        Assert.Equal("https://zox-board.zoxboard.workers.dev/offsets/upload", posted!.ToString());
        Assert.Contains("\"Camera.Rotation\":176", bodyText);
        Assert.Contains("version-02c37bc51a384b8f", bodyText);

        // Too few keys or a bad version never hit the network.
        Uri? none = null;
        using var http2 = new HttpClient(new Handler(req =>
        {
            none = req.RequestUri;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        }));
        var (fewOk, _) = await CommunityOffsets.UploadAsync(
            "version-02c37bc51a384b8f", new Dictionary<string, ulong> { ["A.B"] = 1 }, http2);
        Assert.False(fewOk);
        var (badVersionOk, _) = await CommunityOffsets.UploadAsync("nope", values, http2);
        Assert.False(badVersionOk);
        Assert.Null(none);
    }

    private sealed class Handler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _respond;
        public Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) => _respond = respond;
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => _respond(request);
    }

    [Fact]
    public void The_namespaced_getvexor_shape_parse_to_dotted_keys()
    {
        const string json = """
            {
              "Dumped By": "dumper",
              "Roblox Version": "version-70bb79661b974de9",
              "Offsets": {
                "Camera": { "Rotation": 192, "Position": 228 },
                "Primitive": { "Position": 212 },
                "FakeDataModel": { "Pointer": 150530408 }
              }
            }
            """;

        var map = CheatOffsetParser.ParseJson(json);

        Assert.Equal(192ul, map["Camera.Rotation"]);
        Assert.Equal(228ul, map["Camera.Position"]);
        Assert.Equal(212ul, map["Primitive.Position"]);
        Assert.Equal(150530408ul, map["FakeDataModel.Pointer"]);
        Assert.False(map.ContainsKey("Dumped By"));
        Assert.False(map.ContainsKey("Camera"));
    }

    [Fact]
    public void World_feature_getters_read_the_fetched_table_by_name()
    {
        // The zox-offsets shape: namespaced keys, hex string values.
        const string json = """
            {
              "Dumped By": "zox-offsets",
              "Roblox Version": "version-c1f9d027352b4852",
              "Offsets": {
                "Lighting": {
                  "Brightness": "0x104",
                  "Ambient": "0xb8",
                  "OutdoorAmbient": "0xe8",
                  "FogEnd": "0x118",
                  "FogStart": "0x11c",
                  "ColorShift_Top": "0xd0",
                  "ColorShift_Bottom": "0xc4",
                  "GradientTop": "0x140",
                  "GradientBottom": "0x180",
                  "GlobalShadows": "0x134"
                },
                "Humanoid": { "Jump": "0x1d4", "JumpPower": "0x19c" },
                "Primitive": { "Size": "0x1c4" }
              }
            }
            """;

        var table = new CheatOffsetTable();
        table.Merge(CheatOffsetParser.ParseJson(json));

        Assert.Equal(0x104L, table.LightingBrightness);
        Assert.Equal(0xb8L, table.LightingAmbient);
        Assert.Equal(0xe8L, table.LightingOutdoorAmbient);
        Assert.Equal(0x118L, table.LightingFogEnd);
        Assert.Equal(0x11cL, table.LightingFogStart);
        Assert.Equal(0xd0L, table.LightingColorShiftTop);
        Assert.Equal(0xc4L, table.LightingColorShiftBottom);
        Assert.Equal(0x140L, table.LightingGradientTop);
        Assert.Equal(0x180L, table.LightingGradientBottom);
        Assert.Equal(0x134L, table.LightingGlobalShadows);
        Assert.Equal(0x1d4L, table.HumanoidJump);
        Assert.Equal(0x19cL, table.HumanoidJumpPower);
        Assert.Equal(0x1c4L, table.PrimitiveSize);
    }

    [Fact]
    public void World_feature_getters_are_zero_when_the_table_lacks_the_keys()
    {
        // No shipped constant stands in: a table without the name reports
        // unavailable so the UI says so instead of writing a guessed offset.
        var table = new CheatOffsetTable();

        Assert.Equal(0L, table.LightingBrightness);
        Assert.Equal(0L, table.LightingAmbient);
        Assert.Equal(0L, table.LightingOutdoorAmbient);
        Assert.Equal(0L, table.LightingFogEnd);
        Assert.Equal(0L, table.LightingFogStart);
        Assert.Equal(0L, table.LightingColorShiftTop);
        Assert.Equal(0L, table.LightingColorShiftBottom);
        Assert.Equal(0L, table.LightingGradientTop);
        Assert.Equal(0L, table.LightingGradientBottom);
        Assert.Equal(0L, table.LightingGlobalShadows);
        Assert.Equal(0L, table.HumanoidJump);
        Assert.Equal(0L, table.HumanoidJumpPower);
    }

    [Fact]
    public void PrimitiveFlags_prefers_the_dump_flag_byte_and_rejects_a_header_offset()
    {
        // The zox-offsets dump names the flag byte through Primitive.CanCollide
        // (0x1be); the community 501-entry table calls the same key
        // "Primitive.Flags" but carries 81 (0x51) — inside the Instance header,
        // where a byte write corrupts a pointer and crashes the client.
        var merged = new CheatOffsetTable();
        merged.Merge(new Dictionary<string, ulong>
        {
            ["Primitive.Flags"] = 81,
            ["Primitive.CanCollide"] = 0x1be,
        });
        Assert.Equal(0x1beL, merged.PrimitiveFlags);

        var bad = new CheatOffsetTable();
        bad.Merge(new Dictionary<string, ulong> { ["Primitive.Flags"] = 81 });
        Assert.Equal(0L, bad.PrimitiveFlags);

        var legacy = new CheatOffsetTable();
        legacy.Merge(new Dictionary<string, ulong> { ["Primitive.Flags"] = 446 });
        Assert.Equal(446L, legacy.PrimitiveFlags);
    }
}

public class AimGateTests
{
    [Fact]
    public void Hold_is_active_only_while_the_key_is_down()
    {
        var gate = new AimGate();

        Assert.True(gate.Update(true, toggleMode: false).Active);
        Assert.False(gate.Update(false, toggleMode: false).Active);
    }

    [Fact]
    public void Toggle_flips_once_per_real_press_and_ignores_auto_repeat()
    {
        var gate = new AimGate();

        Assert.True(gate.Update(true, toggleMode: true).Active);
        // Windows repeats key-down while held; none of those are presses.
        for (int i = 0; i < 20; i++)
            Assert.True(gate.Update(true, toggleMode: true).Active);

        Assert.True(gate.Update(false, toggleMode: true).Active);    // still on after release
        Assert.False(gate.Update(true, toggleMode: true).Active);    // a fresh press turns it off
    }

    [Fact]
    public void Pressed_is_only_the_rising_edge()
    {
        var gate = new AimGate();

        Assert.True(gate.Update(true, toggleMode: false).Pressed);
        Assert.False(gate.Update(true, toggleMode: false).Pressed);
        Assert.False(gate.Update(false, toggleMode: false).Pressed);
    }

    [Fact]
    public void Reset_returns_it_to_idle()
    {
        var gate = new AimGate();
        gate.Update(true, toggleMode: true);

        gate.Reset();

        Assert.False(gate.Update(false, toggleMode: true).Active);
    }
}

/// <summary>Aim selection over plain data — no process, no screen.</summary>
public class AimRulesTests
{
    private static PlayerSnapshot Player(string name, float x, float y,
        params (string Name, float X, float Y)[] parts) =>
        new()
        {
            Address = name.GetHashCode(),
            Name = name,
            Root = new Vec3(x, y, 0),
            Parts = parts.Select(p => new PartInfo(p.Name, 0, 0, new Vec3(p.X, p.Y, 0),
                new Vec3(1, 1, 1), Vec3.Zero)).ToList(),
        };

    private static readonly AimOptions HeadOptions = new(AimParts.Head, 200f, true);

    [Fact]
    public void The_nearest_head_inside_the_circle_wins()
    {
        var players = new[]
        {
            Player("far", 400, 0, ("Head", 400, 0)),
            Player("near", 60, 0, ("Head", 60, 0)),
        };

        var target = AimRules.PickBest(players, HeadOptions, new Vec2(0, 0),
            world => new Vec2(world.X, world.Y));

        Assert.NotNull(target);
        Assert.Equal("near", target!.PlayerName);
    }

    [Fact]
    public void A_target_outside_the_fov_circle_is_not_picked()
    {
        var players = new[] { Player("edge", 400, 0, ("Head", 400, 0)) };

        Assert.Null(AimRules.PickBest(players, HeadOptions, new Vec2(0, 0),
            world => new Vec2(world.X, world.Y)));
    }

    [Fact]
    public void Without_the_circle_anything_visible_can_be_picked()
    {
        var players = new[] { Player("edge", 900, 0, ("Head", 900, 0)) };
        var options = HeadOptions with { UseFov = false };

        Assert.NotNull(AimRules.PickBest(players, options, new Vec2(0, 0),
            world => new Vec2(world.X, world.Y)));
    }

    [Fact]
    public void A_target_that_projects_off_screen_is_skipped()
    {
        var players = new[] { Player("behind", 0, 0, ("Head", 0, 0)) };

        Assert.Null(AimRules.PickBest(players, HeadOptions, new Vec2(0, 0),
            _ => null));
    }

    [Fact]
    public void The_local_player_is_never_a_target()
    {
        var players = new[] { Player("me", 10, 0, ("Head", 10, 0)) };

        Assert.Null(AimRules.PickBest(players, HeadOptions, new Vec2(0, 0),
            world => new Vec2(world.X, world.Y), localPlayer: "me".GetHashCode()));
    }

    [Fact]
    public void Nearest_part_falls_back_to_the_root_part()
    {
        var player = Player("p", 0, 10,
            ("Head", 0, 15),
            ("HumanoidRootPart", 0, 10));

        var point = AimRules.AimPoint(player, new AimOptions(AimParts.Nearest, 100f, true));

        Assert.NotNull(point);
        Assert.Equal(10f, point!.Value.World.Y);
    }

    [Fact]
    public void Prediction_moves_the_aim_point_along_the_velocity()
    {
        var player = new PlayerSnapshot
        {
            Address = 1,
            Name = "runner",
            Root = new Vec3(0, 0, 0),
            Parts =
            [
                new PartInfo("Head", 0, 0, new Vec3(0, 5, 0), new Vec3(1, 1, 1),
                    new Vec3(100, 0, 0)),
            ],
        };

        var still = AimRules.AimPoint(player, new AimOptions(AimParts.Head, 100f, true));
        var led = AimRules.AimPoint(player, new AimOptions(AimParts.Head, 100f, true,
            Prediction: true, PredictionFactor: 1f));

        Assert.Equal(0f, still!.Value.World.X);
        Assert.Equal(1.6f, led!.Value.World.X, 2);
    }
}
