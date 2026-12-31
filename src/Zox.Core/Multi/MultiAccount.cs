using System.Text.RegularExpressions;

namespace Zox.Core.Multi;

/// <summary>
/// One saved Roblox account. <see cref="Cookie"/> is the raw .ROBLOSECURITY
/// value in memory only; the store encrypts it with Windows DPAPI on disk.
/// </summary>
public sealed class MultiAccount
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Alias { get; set; } = "";
    public string Username { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public long UserId { get; set; }
    public string Cookie { get; set; } = "";
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>What the list shows: alias wins, then @username, then a fallback.</summary>
    public string Label
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Alias))
                return Alias.Trim();
            if (!string.IsNullOrWhiteSpace(Username))
                return "@" + Username.Trim();
            return "Roblox account";
        }
    }
}

/// <summary>Input normalisation for cookies and bulk account lines.</summary>
public static partial class MultiAccountParser
{
    private const int MinCookieLength = 16;
    private const int MaxCookieLength = 4096;
    private const string WarningMarker = "_|WARNING";
    private const string WarningEnd = "|_";

    /// <summary>
    /// Turn whatever was pasted into a bare .ROBLOSECURITY token.
    /// Accepts a raw cookie, the modern <c>_|WARNING...|_&lt;token&gt;</c>
    /// banner format (banner stripped automatically), <c>.ROBLOSECURITY=...</c>,
    /// a full Cookie header, a quoted string, or a RAM-style
    /// <c>user:pass:cookie</c> line. Returns "" when no plausible cookie is left.
    /// </summary>
    public static string SanitizeCookie(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";

        string text = raw.Trim().Trim('"', '\'').Trim();

        // Roblox prepends a sharing-warning banner to the cookie value:
        // _|WARNING:-DO-NOT-SHARE-THIS...|_<token>. The banner contains ':'
        // and other punctuation, so strip it before the cookie-shape checks;
        // the token after '|_' is what auth.roblox.com accepts.
        text = StripWarningBanner(text);
        if (text.Length == 0)
            return "";

        // RAM export: user:pass:cookie. The cookie itself never contains ':'.
        if (text.Count(c => c == ':') >= 2 && !text.Contains("ROBLOSECURITY", StringComparison.OrdinalIgnoreCase))
        {
            int first = text.IndexOf(':');
            int second = text.IndexOf(':', first + 1);
            if (second > first)
            {
                string tail = text[(second + 1)..].Trim();
                if (LooksLikeCookie(tail) || tail.Contains("ROBLOSECURITY", StringComparison.OrdinalIgnoreCase))
                    text = tail;
            }
        }

        // Cookie header / .ROBLOSECURITY=... prefix. Split on ';' so extra
        // cookies in a copied header do not become part of the value.
        if (text.Contains("ROBLOSECURITY", StringComparison.OrdinalIgnoreCase))
        {
            var m = RobloxSecurityRegex().Match(text);
            if (m.Success)
                text = m.Groups[1].Value;
        }

        text = text.Trim().Trim('"', '\'').Trim();
        if (text.Contains(';'))
            text = text.Split(';')[0].Trim();
        text = text.Replace("\r", "").Replace("\n", "").Trim();

        // A second banner can survive a .ROBLOSECURITY=... wrapper.
        text = StripWarningBanner(text);
        if (text.Contains(';'))
            text = text.Split(';')[0].Trim();
        text = text.Trim().Trim('"', '\'').Trim();

        return LooksLikeCookie(text) ? text : "";
    }

    /// <summary>
    /// Remove the <c>_|WARNING...|_</c> cookie banner and keep the token after
    /// it. Input without the banner is returned untouched; a truncated banner
    /// with no closing <c>|_</c> yields "".
    /// </summary>
    public static string StripWarningBanner(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";
        string text = raw.Trim();
        int marker = text.IndexOf(WarningMarker, StringComparison.OrdinalIgnoreCase);
        if (marker < 0)
            return text;
        int end = text.IndexOf(WarningEnd, marker + WarningMarker.Length, StringComparison.Ordinal);
        if (end < 0)
            return "";
        return text[(end + WarningEnd.Length)..].Trim();
    }

    /// <summary>Plausible raw cookie value: printable, no whitespace, sane length.</summary>
    public static bool LooksLikeCookie(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return false;
        if (value.Length < MinCookieLength || value.Length > MaxCookieLength)
            return false;
        foreach (char c in value)
        {
            if (c <= 0x20 || c >= 0x7F)
                return false;
            if (c == ';' || c == ':' || c == '"' || c == '\'')
                return false;
        }
        return true;
    }

    /// <summary>
    /// Parse a bulk paste: one account per line, blank lines and '#' comments
    /// skipped, duplicates dropped, invalid lines counted in
    /// <paramref name="rejected"/>.
    /// </summary>
    public static List<string> ParseLines(string? text, out int rejected)
    {
        rejected = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var cookies = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
            return cookies;

        foreach (string line in text.Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                continue;

            string cookie = SanitizeCookie(trimmed);
            if (cookie.Length == 0)
            {
                rejected++;
                continue;
            }
            if (seen.Add(cookie))
                cookies.Add(cookie);
        }
        return cookies;
    }

    [GeneratedRegex(@"\.?ROBLOSECURITY\s*=\s*([^;\s]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RobloxSecurityRegex();
}
