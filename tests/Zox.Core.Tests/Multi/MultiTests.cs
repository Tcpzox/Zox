using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using Zox.Core.Multi;
using Zox.Core.Storage;
using Xunit;

namespace Zox.Core.Tests.Multi;

public class MultiAccountParserTests
{
    private const string Cookie = "ABCDEF0123456789abcdef0123456789";
    private const string WarningBanner =
        "_|WARNING:-DO-NOT-SHARE-THIS.--Sharing-this-will-allow-someone-to-log-in-as-you-and-to-steal-your-ROBUX-and-items.|_";

    [Theory]
    [InlineData(Cookie)]
    [InlineData(".ROBLOSECURITY=" + Cookie)]
    [InlineData(".ROBLOSECURITY=" + Cookie + "; path=/; domain=.roblox.com")]
    [InlineData("\"" + Cookie + "\"")]
    [InlineData("someuser:somepass:" + Cookie)]
    [InlineData("  " + Cookie + "  ")]
    public void SanitizeCookie_accepts_every_paste_shape(string raw)
    {
        Assert.Equal(Cookie, MultiAccountParser.SanitizeCookie(raw));
    }

    [Theory]
    [InlineData(WarningBanner + Cookie)]
    [InlineData("\"" + WarningBanner + Cookie + "\"")]
    [InlineData(".ROBLOSECURITY=" + WarningBanner + Cookie)]
    [InlineData("Cookie: .ROBLOSECURITY=" + WarningBanner + Cookie + "; path=/; domain=.roblox.com")]
    [InlineData("someuser:somepass:" + WarningBanner + Cookie)]
    public void SanitizeCookie_strips_the_warning_banner_automatically(string raw)
    {
        Assert.Equal(Cookie, MultiAccountParser.SanitizeCookie(raw));
    }

    [Fact]
    public void SanitizeCookie_rejects_an_incomplete_warning_banner()
    {
        Assert.Equal("", MultiAccountParser.SanitizeCookie("_|WARNING:-DO-NOT-SHARE-THIS"));
        Assert.Equal("", MultiAccountParser.SanitizeCookie("_|WARNING:-DO-NOT-SHARE-THIS.--cut off"));
    }

    [Fact]
    public void ParseLines_strips_the_banner_on_every_line()
    {
        string other = "ZZZZZZ0123456789abcdef0123456789";
        string text = $"{WarningBanner}{Cookie}\n.ROBLOSECURITY={WarningBanner}{other}\n";
        var list = MultiAccountParser.ParseLines(text, out int rejected);
        Assert.Equal(2, list.Count);
        Assert.Equal(Cookie, list[0]);
        Assert.Equal(other, list[1]);
        Assert.Equal(0, rejected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("short")]
    [InlineData("has spaces in it and is long enough to look real")]
    [InlineData("user:pass:only:two")]
    public void SanitizeCookie_rejects_junk(string raw)
    {
        Assert.Equal("", MultiAccountParser.SanitizeCookie(raw));
    }

    [Fact]
    public void ParseLines_skips_comments_and_duplicates()
    {
        string other = "ZZZZZZ0123456789abcdef0123456789";
        string text = $"# my alts\n{Cookie}\n\n.ROBLOSECURITY={Cookie}\nnot a cookie\nuser:pass:{other}\n";
        var list = MultiAccountParser.ParseLines(text, out int rejected);
        Assert.Equal(2, list.Count);
        Assert.Equal(Cookie, list[0]);
        Assert.Equal(other, list[1]);
        Assert.Equal(1, rejected);
    }
}

public class MultiAccountStoreTests : IDisposable
{
    private readonly string _dir;
    private readonly string _path;

    public MultiAccountStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "zox-multi-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "accounts.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void Save_then_load_round_trips_and_encrypts_cookie_on_disk()
    {
        var store = new MultiAccountStore(_path);
        string cookie = "ABCDEF0123456789abcdef0123456789";
        var account = new MultiAccount
        {
            Alias = "Main",
            Username = "tester",
            DisplayName = "Tester",
            UserId = 12345,
            Cookie = cookie,
        };

        Assert.True(store.Save([account]));
        string disk = File.ReadAllText(_path);
        Assert.DoesNotContain(cookie, disk);
        Assert.Contains("CookieProtected", disk);

        var loaded = store.Load();
        Assert.Single(loaded);
        Assert.Equal(cookie, loaded[0].Cookie);
        Assert.Equal("Main", loaded[0].Alias);
        Assert.Equal("tester", loaded[0].Username);
        Assert.Equal(12345, loaded[0].UserId);
        Assert.Equal(account.Id, loaded[0].Id);
    }

    [Fact]
    public void Load_missing_or_corrupt_file_returns_empty_without_throwing()
    {
        var store = new MultiAccountStore(_path);
        Assert.Empty(store.Load());
        File.WriteAllText(_path, "{ not json");
        Assert.Empty(store.Load());
    }

    [Fact]
    public void Save_skips_rows_without_a_valid_cookie()
    {
        var store = new MultiAccountStore(_path);
        Assert.True(store.Save([new MultiAccount { Cookie = "bad" }]));
        Assert.Empty(store.Load());
    }
}

public class LaunchLinkTests
{
    [Fact]
    public void ParseTarget_accepts_numeric_place_id()
    {
        Assert.True(LaunchLink.TryParseTarget("1818", out var target, out _));
        Assert.Equal(1818, target.PlaceId);
        Assert.Equal("", target.JobId);
        Assert.False(target.IsPrivateServer);
    }

    [Fact]
    public void ParseTarget_accepts_game_url_with_job_id()
    {
        Assert.True(LaunchLink.TryParseTarget(
            "https://www.roblox.com/games/920587237?gameId=abc-123", out var target, out _));
        Assert.Equal(920587237, target.PlaceId);
        Assert.Equal("abc-123", target.JobId);
    }

    [Fact]
    public void ParseTarget_accepts_private_server_link()
    {
        Assert.True(LaunchLink.TryParseTarget(
            "https://www.roblox.com/games/1818/Adopt-Me?privateServerLinkCode=0123456789ABCDEF", out var target, out _));
        Assert.Equal(1818, target.PlaceId);
        Assert.True(target.IsPrivateServer);
        Assert.Equal("0123456789ABCDEF", target.LinkCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("https://www.roblox.com/home")]
    public void ParseTarget_rejects_missing_place(string input)
    {
        Assert.False(LaunchLink.TryParseTarget(input, out _, out string error));
        Assert.NotEqual("", error);
    }

    [Fact]
    public void PlaceLauncherUrl_public_has_request_place_tracker_and_attempt()
    {
        var target = new JoinTarget { PlaceId = 1818, JobId = "job-1" };
        string url = LaunchLink.BuildPlaceLauncherUrl(target, "123456789012", "attempt-1");
        Assert.StartsWith(LaunchLink.PlaceLauncherBase, url);
        Assert.Contains("request=RequestGameJob", url);
        Assert.Contains("placeId=1818", url);
        Assert.Contains("gameId=job-1", url);
        Assert.Contains("browserTrackerId=123456789012", url);
        Assert.Contains("joinAttemptId=attempt-1", url);
        Assert.Contains("joinAttemptOrigin=PlayButton", url);
    }

    [Fact]
    public void PlaceLauncherUrl_private_uses_request_private_game()
    {
        var target = new JoinTarget { PlaceId = 1818, LinkCode = "code+/=" };
        string url = LaunchLink.BuildPlaceLauncherUrl(target, "123456789012", "attempt-1");
        Assert.Contains("request=RequestPrivateGame", url);
        Assert.Contains("linkCode=code%2B%2F%3D", url);
        Assert.DoesNotContain("browserTrackerId", url);
    }

    [Fact]
    public void BuildLaunchUrl_matches_roblox_player_shape()
    {
        var target = new JoinTarget { PlaceId = 1818 };
        var now = DateTimeOffset.FromUnixTimeMilliseconds(1700000000000);
        string url = LaunchLink.BuildLaunchUrl("TICKET123", target, "123456789012", now, "attempt-1");
        Assert.StartsWith("roblox-player:1+launchmode:play+gameinfo:TICKET123+launchtime:1700000000000+placelauncherurl:", url);
        Assert.Contains(Uri.EscapeDataString(LaunchLink.PlaceLauncherBase), url);
        Assert.Contains("+browsertrackerid:123456789012+robloxLocale:en_us+gameLocale:en_us+channel:+LaunchExp:InApp", url);
        // Encoded destination must not leak raw separators into the outer URL.
        string inner = url["placelauncherurl:".Length..];
        inner = inner[..inner.IndexOf("+browsertrackerid:")];
        Assert.DoesNotContain("?", inner);
        Assert.DoesNotContain("&", inner);
    }

    [Fact]
    public void NewIds_have_expected_shapes()
    {
        Assert.Matches(@"^\d{12}$", LaunchLink.NewBrowserTrackerId(new Random(7)));
        Assert.Matches(@"^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$",
            LaunchLink.NewJoinAttemptId());
    }
}

public class RobloxTicketClientTests
{
    private sealed class ScriptedHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, int, HttpResponseMessage> _respond;
        public int Calls { get; private set; }
        public List<HttpRequestMessage> Requests { get; } = [];

        public ScriptedHandler(Func<HttpRequestMessage, int, HttpResponseMessage> respond) => _respond = respond;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Requests.Add(request);
            return Task.FromResult(_respond(request, Calls));
        }
    }

    private static HttpResponseMessage Response(HttpStatusCode status, string body = "")
    {
        return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    [Fact]
    public async Task GetTicket_retries_with_csrf_token_and_reads_ticket_header()
    {
        var handler = new ScriptedHandler((request, call) =>
        {
            // Call 1: client-assertion GET -> not found, falls back to old method.
            if (request.Method == HttpMethod.Get)
                return Response(HttpStatusCode.NotFound);
            if (call == 2)
            {
                var first = Response(HttpStatusCode.Forbidden);
                first.Headers.TryAddWithoutValidation("x-csrf-token", "CSRF1");
                return first;
            }
            var ok = Response(HttpStatusCode.OK);
            ok.Headers.TryAddWithoutValidation("rbx-authentication-ticket", "TICKET-OK");
            return ok;
        });

        var client = new RobloxTicketClient(handler, pace: false);
        var result = await client.GetTicketAsync("ABCDEF0123456789abcdef0123456789");

        Assert.True(result.Ok);
        Assert.Equal("TICKET-OK", result.Ticket);
        var posts = handler.Requests.Where(r => r.Method == HttpMethod.Post).ToList();
        Assert.Equal(2, posts.Count);
        Assert.False(posts[0].Headers.Contains("X-CSRF-TOKEN"));
        Assert.True(posts[1].Headers.TryGetValues("X-CSRF-TOKEN", out var tokens));
        Assert.Equal("CSRF1", tokens.Single());
    }

    private sealed class AssertionHandler : HttpMessageHandler
    {
        public List<string> PostBodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get)
                return Response(HttpStatusCode.OK, """{"clientAssertion":"ASSERT-123"}""");

            PostBodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
            if (PostBodies.Count == 1)
            {
                var first = Response(HttpStatusCode.Forbidden);
                first.Headers.TryAddWithoutValidation("x-csrf-token", "CSRF1");
                return first;
            }
            var ok = Response(HttpStatusCode.OK);
            ok.Headers.TryAddWithoutValidation("rbx-authentication-ticket", "TICKET-A");
            return ok;
        }
    }

    [Fact]
    public async Task GetTicket_sends_client_assertion_json_body_when_offered()
    {
        var handler = new AssertionHandler();
        var client = new RobloxTicketClient(handler, pace: false);
        var result = await client.GetTicketAsync("ABCDEF0123456789abcdef0123456789");

        Assert.True(result.Ok, result.Error);
        Assert.Equal("TICKET-A", result.Ticket);
        Assert.Equal(2, handler.PostBodies.Count);
        Assert.All(handler.PostBodies,
            body => Assert.Equal("""{"clientAssertion":"ASSERT-123"}""", body));
    }

    [Fact]
    public async Task GetTicket_surfaces_rate_limit_with_retry_after()
    {
        var handler = new ScriptedHandler((request, _) =>
        {
            if (request.Method == HttpMethod.Get)
                return Response(HttpStatusCode.NotFound);
            var limited = Response(HttpStatusCode.TooManyRequests);
            limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(9));
            return limited;
        });

        var client = new RobloxTicketClient(handler, pace: false);
        var result = await client.GetTicketAsync("ABCDEF0123456789abcdef0123456789");

        Assert.False(result.Ok);
        Assert.Equal(429, result.Status);
        Assert.Equal(9, result.RetryAfterSeconds);
    }

    [Fact]
    public async Task GetTicket_reports_verification_challenge()
    {
        var handler = new ScriptedHandler((request, _) =>
        {
            if (request.Method == HttpMethod.Get)
                return Response(HttpStatusCode.NotFound);
            var challenge = Response(HttpStatusCode.Forbidden);
            challenge.Headers.TryAddWithoutValidation("rblx-challenge-type", "captcha");
            return challenge;
        });

        var client = new RobloxTicketClient(handler, pace: false);
        var result = await client.GetTicketAsync("ABCDEF0123456789abcdef0123456789");

        Assert.False(result.Ok);
        Assert.Contains("verify", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetTicket_rejects_malformed_cookie_without_network()
    {
        var handler = new ScriptedHandler((_, _) => throw new InvalidOperationException("must not be called"));
        var client = new RobloxTicketClient(handler, pace: false);
        var result = await client.GetTicketAsync("bad");
        Assert.False(result.Ok);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task GetAuthenticatedUser_parses_profile()
    {
        var handler = new ScriptedHandler((_, _) => Response(HttpStatusCode.OK,
            """{"id":42,"name":"alice","displayName":"Alice A"}"""));
        var client = new RobloxTicketClient(handler, pace: false);
        var user = await client.GetAuthenticatedUserAsync("ABCDEF0123456789abcdef0123456789");
        Assert.NotNull(user);
        Assert.Equal(42, user!.Id);
        Assert.Equal("alice", user.Name);
        Assert.Equal("Alice A", user.DisplayName);
    }
}

public class MultiLaunchServiceTests : IDisposable
{
    private readonly string _exe;

    public MultiLaunchServiceTests()
    {
        _exe = Path.Combine(Path.GetTempPath(), "zox-multi-fake-" + Guid.NewGuid().ToString("N") + ".exe");
        File.WriteAllText(_exe, "");
    }

    public void Dispose()
    {
        try { File.Delete(_exe); } catch { }
    }

    private sealed class TicketHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            var ok = new HttpResponseMessage(HttpStatusCode.OK);
            ok.Headers.TryAddWithoutValidation("rbx-authentication-ticket", "TICKET-XYZ");
            return Task.FromResult(ok);
        }
    }

    [Fact]
    public async Task LaunchAsync_starts_process_with_built_deep_link()
    {
        string? capturedExe = null;
        string? capturedUrl = null;
        var tickets = new RobloxTicketClient(new TicketHandler(), pace: false);
        var service = new MultiLaunchService(tickets, (exe, url) =>
        {
            capturedExe = exe;
            capturedUrl = url;
            return Process.GetCurrentProcess();
        });

        var account = new MultiAccount { Cookie = "ABCDEF0123456789abcdef0123456789" };
        var outcome = await service.LaunchAsync(account, new JoinTarget { PlaceId = 1818 }, _exe);

        Assert.True(outcome.Ok, outcome.Message);
        Assert.Equal(_exe, capturedExe);
        Assert.NotNull(capturedUrl);
        Assert.StartsWith("roblox-player:1+launchmode:play+gameinfo:TICKET-XYZ+", capturedUrl);
        Assert.Contains(Uri.EscapeDataString("placeId=1818"), capturedUrl);
    }

    [Fact]
    public async Task LaunchAsync_fails_cleanly_when_roblox_exe_is_missing()
    {
        var service = new MultiLaunchService(
            new RobloxTicketClient(new TicketHandler(), pace: false),
            (_, _) => throw new InvalidOperationException("must not start"));
        var outcome = await service.LaunchAsync(
            new MultiAccount { Cookie = "ABCDEF0123456789abcdef0123456789" },
            new JoinTarget { PlaceId = 1818 },
            Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N") + ".exe"));
        Assert.False(outcome.Ok);
        Assert.Contains("not found", outcome.Message, StringComparison.OrdinalIgnoreCase);
    }
}

public class MultiInstanceTests
{
    [Theory]
    [InlineData(@"\Sessions\1\BaseNamedObjects\ROBLOX_singletonEvent", true)]
    [InlineData("ROBLOX_singletonEvent", true)]
    [InlineData(@"\Sessions\1\BaseNamedObjects\roblox_singletonevent", true)]
    [InlineData(@"\Sessions\1\BaseNamedObjects\ROBLOX_singletonMutex", false)]
    [InlineData(@"\Sessions\1\BaseNamedObjects\FAKE_ROBLOX_singletonEvent", false)]
    [InlineData(@"\Sessions\1\BaseNamedObjects\ROBLOX_singletonEventX", false)]
    [InlineData("", false)]
    public void SingletonEvent_name_match_is_boundary_exact(string name, bool expected)
    {
        Assert.Equal(expected, SingletonEventUnlocker.NameMatches(name, SingletonEventUnlocker.EventName));
    }

    [Fact]
    public void Handle_snapshot_and_object_name_read_work_on_this_os()
    {
        string name = "ZoxMultiTestEvent_" + Guid.NewGuid().ToString("N");
        var (snapshotOk, typeIndexFound, nameRead) = SingletonEventUnlocker.SelfTest(name);
        Assert.True(snapshotOk, "handle snapshot failed");
        Assert.True(typeIndexFound, "event type index not discovered");
        Assert.True(nameRead, "object name not read/matched");
    }

    [Fact]
    public void Mutex_holder_is_owned_by_its_thread_and_released_on_dispose()
    {
        string name = "ZoxMultiTestMutex_" + Guid.NewGuid().ToString("N");
        var first = new SingletonMutexHolder(name);
        Assert.True(first.TryAcquire());
        Assert.True(first.IsHeld);

        var second = new SingletonMutexHolder(name);
        Assert.False(second.TryAcquire(TimeSpan.FromMilliseconds(300)));
        Assert.False(second.IsHeld);
        second.Dispose();

        first.Dispose();
        Assert.False(first.IsHeld);

        var third = new SingletonMutexHolder(name);
        try
        {
            Assert.True(third.TryAcquire());
        }
        finally
        {
            third.Dispose();
        }
    }

    [Fact]
    public void Settings_normalize_clamps_multi_delay_and_trims_target()
    {
        var settings = new ZoxSettings
        {
            MultiLaunchDelaySeconds = 500,
            MultiLastTarget = "  1818  ",
            MultiLastJobId = "  job-abc  ",
        };
        settings.Normalize();
        Assert.Equal(60, settings.MultiLaunchDelaySeconds);
        Assert.Equal("1818", settings.MultiLastTarget);
        Assert.Equal("job-abc", settings.MultiLastJobId);

        settings.MultiLaunchDelaySeconds = -4;
        settings.Normalize();
        Assert.Equal(0, settings.MultiLaunchDelaySeconds);
    }

    [Fact]
    public void Settings_normalize_clamps_ram_target()
    {
        var settings = new ZoxSettings { MultiRamTargetMb = 99999 };
        settings.Normalize();
        Assert.Equal(4096, settings.MultiRamTargetMb);

        settings.MultiRamTargetMb = -10;
        settings.Normalize();
        Assert.Equal(0, settings.MultiRamTargetMb);
    }

    [Fact]
    public void Ram_trimmer_ignores_bad_pids_and_trims_without_throwing()
    {
        MultiRamTrimmer.Track(0, 64);
        MultiRamTrimmer.Track(-5, 64);
        MultiRamTrimmer.Untrack(0);
        MultiRamTrimmer.TrimNow(0);
        MultiRamTrimmer.TrimNow(int.MaxValue);
        MultiRamTrimmer.TrimNow(Environment.ProcessId);
        MultiRamTrimmer.RetargetAll(0);
    }
}
