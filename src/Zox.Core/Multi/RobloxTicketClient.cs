using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Zox.Core.Multi;

public sealed record AuthenticatedUser(long Id, string Name, string DisplayName);

public sealed record TicketResult(
    bool Ok,
    string Ticket,
    string Error,
    int Status = 0,
    int? RetryAfterSeconds = null)
{
    public static TicketResult Success(string ticket) => new(true, ticket, "", 200);
    public static TicketResult Fail(string error, int status = 0, int? retryAfter = null) =>
        new(false, "", error, status, retryAfter);
}

/// <summary>
/// Exchanges a .ROBLOSECURITY cookie for a game authentication ticket the way
/// the Roblox site does: optional client assertion, CSRF token from the first
/// 403, then POST /v1/authentication-ticket/ and read the
/// <c>rbx-authentication-ticket</c> response header.
/// </summary>
public sealed class RobloxTicketClient
{
    private const string AuthBase = "https://auth.roblox.com";
    private const string UsersBase = "https://users.roblox.com";
    private const string WebBase = "https://www.roblox.com/";

    /// <summary>
    /// Minimum spacing between ticket requests from this process. Roblox
    /// rate-limits bursts (429), so launches are paced like the site's own
    /// Play clicks. Mutable so settings/tests can adjust it.
    /// </summary>
    public static TimeSpan MinimumGap { get; set; } = TimeSpan.FromSeconds(8);

    private static readonly object PaceLock = new();
    private static DateTime _nextTicketSlotUtc = DateTime.MinValue;

    private static readonly HttpClient SharedHttp = CreateClient();

    private readonly HttpClient _http;
    private readonly bool _pace;

    public RobloxTicketClient(HttpMessageHandler? handler = null, bool pace = true)
    {
        _http = handler is null ? SharedHttp : new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(20) };
        _pace = pace;
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Zox/1.0");
        return client;
    }

    /// <summary>Ensure MinimumGap between ticket calls across the process.</summary>
    private static async Task PaceAsync(TimeSpan gap, CancellationToken ct)
    {
        if (gap <= TimeSpan.Zero)
            return;
        TimeSpan wait;
        lock (PaceLock)
        {
            DateTime now = DateTime.UtcNow;
            DateTime slot = _nextTicketSlotUtc > now ? _nextTicketSlotUtc : now;
            _nextTicketSlotUtc = slot + gap;
            wait = slot - now;
        }
        if (wait > TimeSpan.Zero)
            await Task.Delay(wait, ct).ConfigureAwait(false);
    }

    /// <summary>GET /v1/users/authenticated — who owns this cookie, and is it alive.</summary>
    public async Task<AuthenticatedUser?> GetAuthenticatedUserAsync(string cookie, CancellationToken ct = default)
    {
        string clean = MultiAccountParser.SanitizeCookie(cookie);
        if (clean.Length == 0)
            return null;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, UsersBase + "/v1/users/authenticated");
            request.Headers.TryAddWithoutValidation("Cookie", ".ROBLOSECURITY=" + clean);
            request.Headers.Referrer = new Uri(WebBase);
            using HttpResponseMessage response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            long id = root.TryGetProperty("id", out var idEl) && idEl.TryGetInt64(out long parsed) ? parsed : 0;
            string name = root.TryGetProperty("name", out var nameEl) ? nameEl.GetString() ?? "" : "";
            string display = root.TryGetProperty("displayName", out var dEl) ? dEl.GetString() ?? "" : "";
            if (name.Length == 0 && id == 0)
                return null;
            return new AuthenticatedUser(id, name, display);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Exchange the cookie for a game ticket. Never throws for expected
    /// auth/network outcomes; returns a failed <see cref="TicketResult"/> with
    /// a user-facing reason.
    /// </summary>
    public async Task<TicketResult> GetTicketAsync(string cookie, CancellationToken ct = default)
    {
        string clean = MultiAccountParser.SanitizeCookie(cookie);
        if (clean.Length == 0)
            return TicketResult.Fail("The saved cookie is not valid. Re-add this account.");

        if (_pace)
            await PaceAsync(MinimumGap, ct).ConfigureAwait(false);

        string? assertion = await FetchClientAssertionAsync(clean, ct).ConfigureAwait(false);

        if (!string.IsNullOrEmpty(assertion))
        {
            var withAssertion = await TicketOnceAsync(clean, assertion, ct).ConfigureAwait(false);
            var r = withAssertion.Result;
            bool settled = r.Ok
                || r.Status == 429
                || r.Status == 401
                || r.Error.Contains("verify", StringComparison.OrdinalIgnoreCase)
                || r.Error.Contains("moderated", StringComparison.OrdinalIgnoreCase);
            if (settled)
                return r;
            // The assertion path was refused for a plain reason: fall back to
            // the classic empty-body request so a site change cannot block play.
        }

        var plain = await TicketOnceAsync(clean, null, ct).ConfigureAwait(false);
        return plain.Result;
    }

    private async Task<string?> FetchClientAssertionAsync(string cookie, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var request = new HttpRequestMessage(HttpMethod.Get, AuthBase + "/v1/client-assertion/");
            request.Headers.TryAddWithoutValidation("Cookie", ".ROBLOSECURITY=" + cookie);
            request.Headers.Referrer = new Uri(WebBase);
            using HttpResponseMessage response = await _http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            string body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("clientAssertion", out var el))
            {
                string value = el.GetString()?.Trim() ?? "";
                return value.Length > 0 ? value : null;
            }
        }
        catch
        {
            // Assertion is an enhancement; failure falls back to the old method.
        }
        return null;
    }

    private sealed record TicketOutcome(TicketResult Result, bool Final);

    private async Task<TicketOutcome> TicketOnceAsync(string cookie, string? assertion, CancellationToken ct)
    {
        string body = assertion is null
            ? ""
            : "{\"clientAssertion\":\"" + JsonEncodedText.Encode(assertion) + "\"}";

        using var first = await SendTicketRequestAsync(cookie, body, csrf: null, ct).ConfigureAwait(false);
        if (first is null)
            return new TicketOutcome(TicketResult.Fail("Could not reach Roblox. Check your connection."), true);

        var picked = Interpret(first);
        if (picked is not null)
            return picked;

        // A 403 with an x-csrf-token is the normal first step: repeat once with it.
        string? csrf = Header(first, "x-csrf-token");
        if ((int)first.StatusCode == 403 && !string.IsNullOrEmpty(csrf))
        {
            first.Dispose();
            using var second = await SendTicketRequestAsync(cookie, body, csrf, ct).ConfigureAwait(false);
            if (second is null)
                return new TicketOutcome(TicketResult.Fail("Could not reach Roblox. Check your connection."), true);

            var final = Interpret(second);
            if (final is not null)
                return final;

            return new TicketOutcome(
                TicketResult.Fail(DescribeRejection(second, await SafeBodyAsync(second, ct).ConfigureAwait(false)),
                    (int)second.StatusCode),
                Final: true);
        }

        return new TicketOutcome(
            TicketResult.Fail(DescribeRejection(first, await SafeBodyAsync(first, ct).ConfigureAwait(false)),
                (int)first.StatusCode),
            Final: true);
    }

    private async Task<HttpResponseMessage?> SendTicketRequestAsync(
        string cookie, string body, string? csrf, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, AuthBase + "/v1/authentication-ticket/");
            request.Headers.TryAddWithoutValidation("Cookie", ".ROBLOSECURITY=" + cookie);
            request.Headers.Referrer = new Uri(WebBase);
            request.Headers.TryAddWithoutValidation("Origin", "https://www.roblox.com");
            if (!string.IsNullOrEmpty(csrf))
                request.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", csrf);
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            return await _http.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Returns a final outcome when this response already settles the ticket
    /// (success, rate limit, verification challenge, moderation); null when
    /// the caller should retry with the CSRF token.
    /// </summary>
    private static TicketOutcome? Interpret(HttpResponseMessage response)
    {
        string? ticket = Header(response, "rbx-authentication-ticket");
        if (!string.IsNullOrEmpty(ticket))
            return new TicketOutcome(TicketResult.Success(ticket), true);

        int status = (int)response.StatusCode;
        string? challenge = Header(response, "rblx-challenge-type");
        if (challenge is not null || Header(response, "rblx-challenge-id") is not null)
        {
            string kind = string.IsNullOrEmpty(challenge) ? "verification" : challenge;
            return new TicketOutcome(TicketResult.Fail(
                $"Roblox wants to verify this account ({kind}). Open roblox.com in a browser, finish the check, then try again.",
                status), true);
        }

        if (status == 429)
        {
            int? retry = RetryAfterSeconds(response);
            string wait = retry is { } s ? $" Wait {s}s and try again." : " Wait a moment and try again.";
            return new TicketOutcome(TicketResult.Fail("Roblox rate-limited the launch ticket." + wait, 429, retry), true);
        }

        if (status == 401)
            return new TicketOutcome(TicketResult.Fail("Roblox rejected the cookie (expired or logged out). Re-add the account."), true);

        return null;
    }

    private static string DescribeRejection(HttpResponseMessage response, string body)
    {
        int status = (int)response.StatusCode;
        if (body.Contains("moderated", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("moderation", StringComparison.OrdinalIgnoreCase))
            return $"This account is moderated or locked by Roblox ({status}). Check roblox.com and try again.";
        if (status is 401 or 403)
            return $"Roblox rejected the cookie ({status}) — it may have expired or been signed out. Re-add the account.";
        string trimmed = body.Length > 200 ? body[..200] + "…" : body;
        trimmed = trimmed.Replace('\n', ' ').Replace('\r', ' ').Trim();
        return trimmed.Length > 0
            ? $"Failed to get authentication ticket ({status}): {trimmed}"
            : $"Failed to get authentication ticket ({status}).";
    }

    private static int? RetryAfterSeconds(HttpResponseMessage response)
    {
        var retry = response.Headers.RetryAfter;
        if (retry is null)
            return null;
        if (retry.Delta is { } delta && delta > TimeSpan.Zero)
            return (int)Math.Ceiling(delta.TotalSeconds);
        if (retry.Date is { } date)
        {
            var left = date - DateTimeOffset.UtcNow;
            if (left > TimeSpan.Zero)
                return (int)Math.Ceiling(left.TotalSeconds);
        }
        return null;
    }

    private static string? Header(HttpResponseMessage response, string name)
    {
        if (response.Headers.TryGetValues(name, out var values))
        {
            foreach (string value in values)
            {
                if (!string.IsNullOrWhiteSpace(value))
                    return value.Trim();
            }
        }
        if (response.Content.Headers.TryGetValues(name, out var contentValues))
        {
            foreach (string value in contentValues)
            {
                if (!string.IsNullOrWhiteSpace(value))
                    return value.Trim();
            }
        }
        return null;
    }

    private static async Task<string> SafeBodyAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            return "";
        }
    }
}
