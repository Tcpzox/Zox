using System.Text;

namespace Zox.Core.Multi;

/// <summary>
/// Builds the <c>roblox://</c> deep link the installed Roblox app already
/// handles for the logged-in account. Unlike <see cref="LaunchLink"/>, no game
/// ticket is needed: this is the same link a browser's "Play" button ends up
/// opening, so Quick Launch and auto-rejoin work without touching cookies.
/// </summary>
public static class RobloxDeepLink
{
    public const string Scheme = "roblox://experiences/start?";

    public static string Build(JoinTarget target)
    {
        if (target is null || target.PlaceId <= 0)
            return "";

        var query = new List<string>
        {
            "placeId=" + target.PlaceId.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };

        if (target.IsPrivateServer)
        {
            if (target.AccessCode.Length > 0)
                query.Add("accessCode=" + Escape(target.AccessCode));
            if (target.LinkCode.Length > 0)
                query.Add("linkCode=" + Escape(target.LinkCode));
        }
        else if (target.JobId.Length > 0)
        {
            query.Add("gameInstanceId=" + Escape(target.JobId));
        }

        return Scheme + string.Join("&", query);
    }

    private static string Escape(string value) => Uri.EscapeDataString(value);
}
