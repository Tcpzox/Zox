using System.Text.RegularExpressions;

namespace Zox.Core.Multi;

/// <summary>Where a multi-launch sends its accounts.</summary>
public sealed record JoinTarget
{
    public long PlaceId { get; init; }
    public string JobId { get; init; } = "";
    public string LinkCode { get; init; } = "";
    public string AccessCode { get; init; } = "";

    public bool IsPrivateServer => LinkCode.Length > 0 || AccessCode.Length > 0;

    public string Describe()
    {
        string text = $"place {PlaceId}";
        if (IsPrivateServer)
            text += " · private server";
        else if (JobId.Length > 0)
            text += $" · job {JobId}";
        return text;
    }
}

/// <summary>
/// Roblox deep-link construction: the same <c>roblox-player:</c> URL the site
/// produces, with a fresh joinAttemptId and browser tracker per launch so
/// parallel clients do not look like one duplicated request.
/// </summary>
public static partial class LaunchLink
{
    public const string PlaceLauncherBase = "https://www.roblox.com/Game/PlaceLauncher.ashx?";

    /// <summary>
    /// Accepts a numeric place id, a roblox.com game URL, a private-server
    /// link, or a raw <c>roblox-player:</c> URL (returns its place launcher
    /// target untouched is not possible here, so only place/access parts are
    /// extracted). Rejects anything without a positive place id.
    /// </summary>
    public static bool TryParseTarget(string? input, out JoinTarget target, out string error)
    {
        target = new JoinTarget();
        error = "";
        string text = (input ?? "").Trim();
        if (text.Length == 0)
        {
            error = "Enter a Place ID or a Roblox game link.";
            return false;
        }

        if (long.TryParse(text, out long direct) && direct > 0)
        {
            target = new JoinTarget { PlaceId = direct };
            return true;
        }

        Match games = GamesPathRegex().Match(text);
        if (!games.Success)
            games = PlaceIdParamRegex().Match(text);
        if (!games.Success || !long.TryParse(games.Groups[1].Value, out long placeId) || placeId <= 0)
        {
            error = "No Place ID found. Paste a Place ID, a roblox.com/games/<id> link or a roblox:// link.";
            return false;
        }

        string jobId = QueryValue(text, "gameId");
        if (jobId.Length == 0)
            jobId = QueryValue(text, "jobId");
        if (jobId.Length == 0)
            jobId = QueryValue(text, "gameInstanceId");
        string linkCode = QueryValue(text, "privateServerLinkCode");
        if (linkCode.Length == 0)
            linkCode = QueryValue(text, "linkCode");
        string accessCode = QueryValue(text, "accessCode");

        target = new JoinTarget
        {
            PlaceId = placeId,
            JobId = jobId,
            LinkCode = linkCode,
            AccessCode = accessCode,
        };
        return true;
    }

    private static string QueryValue(string url, string name)
    {
        var match = Regex.Match(url, $@"[?&]{Regex.Escape(name)}=([^&#\s]+)", RegexOptions.IgnoreCase);
        return match.Success ? Uri.UnescapeDataString(match.Groups[1].Value) : "";
    }

    /// <summary>The PlaceLauncher.ashx destination the client fetches after parsing the URL.</summary>
    public static string BuildPlaceLauncherUrl(JoinTarget target, string browserTrackerId, string joinAttemptId)
    {
        var query = new List<string>();
        if (target.IsPrivateServer)
        {
            query.Add("request=RequestPrivateGame");
            query.Add($"placeId={target.PlaceId}");
            if (target.AccessCode.Length > 0)
                query.Add("accessCode=" + Uri.EscapeDataString(target.AccessCode));
            if (target.LinkCode.Length > 0)
                query.Add("linkCode=" + Uri.EscapeDataString(target.LinkCode));
        }
        else
        {
            query.Add(target.JobId.Length > 0 ? "request=RequestGameJob" : "request=RequestGame");
            query.Add("browserTrackerId=" + Uri.EscapeDataString(browserTrackerId));
            query.Add($"placeId={target.PlaceId}");
            if (target.JobId.Length > 0)
                query.Add("gameId=" + Uri.EscapeDataString(target.JobId));
            query.Add("isPlayTogetherGame=false");
        }
        query.Add("joinAttemptId=" + Uri.EscapeDataString(joinAttemptId));
        query.Add("joinAttemptOrigin=PlayButton");
        return PlaceLauncherBase + string.Join("&", query);
    }

    /// <summary>The <c>roblox-player:</c> URL passed to RobloxPlayerBeta.exe.</summary>
    public static string BuildLaunchUrl(
        string ticket, JoinTarget target, string browserTrackerId, DateTimeOffset now, string? joinAttemptId = null)
    {
        string destination = BuildPlaceLauncherUrl(
            target, browserTrackerId, joinAttemptId ?? NewJoinAttemptId());
        long launchTimeMs = now.ToUnixTimeMilliseconds();
        return "roblox-player:1+launchmode:play"
            + "+gameinfo:" + ticket
            + "+launchtime:" + launchTimeMs
            + "+placelauncherurl:" + Uri.EscapeDataString(destination)
            + "+browsertrackerid:" + browserTrackerId
            + "+robloxLocale:en_us+gameLocale:en_us+channel:+LaunchExp:InApp";
    }

    /// <summary>12-digit tracker in the same ranges the site uses.</summary>
    public static string NewBrowserTrackerId(Random? random = null)
    {
        var rng = random ?? Random.Shared;
        int head = 100_000 + rng.Next(75_000);
        int tail = 100_000 + rng.Next(800_000);
        return $"{head}{tail}";
    }

    /// <summary>A fresh RFC 4122 v4 id for joinAttemptId.</summary>
    public static string NewJoinAttemptId()
    {
        byte[] bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x40);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        string hex = Convert.ToHexString(bytes).ToLowerInvariant();
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..32]}";
    }

    [GeneratedRegex(@"roblox\.com/games/(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex GamesPathRegex();

    [GeneratedRegex(@"[?&]placeId=(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex PlaceIdParamRegex();
}
