namespace Zox.Core.Deployment;

/// <summary>
/// Roblox's deployment channels, ported from Voidstrap's Channel page
/// (<c>Deployment.DefaultChannel</c> + the channel/bucket rule).
///
/// A channel is not a setting Roblox reads from disk — it decides which build
/// the client-version endpoint names, and therefore which build gets installed.
/// Switching it means downloading that channel's client; that is why the values
/// are a closed, validated vocabulary instead of a free-text box that could put
/// a typo into the install path.
/// </summary>
public static class DeploymentChannel
{
    public const string Production = "production";

    /// <summary>The channels Roblox publicly serves. Order = picker order.</summary>
    public static readonly string[] All = [Production, "zlive", "zcanary", "zintegration"];

    /// <summary>
    /// Lowercase, trimmed, and safe to put in a URL path. Anything that is not
    /// letters/digits/-/_ falls back to production — the same "never leave a
    /// typo in charge" rule the rest of the settings use.
    /// </summary>
    public static string Normalize(string? value)
    {
        string channel = (value ?? "").Trim().ToLowerInvariant();
        if (channel.Length == 0 || channel.Length > 40)
            return Production;

        foreach (char c in channel)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_')
                return Production;
        }

        return channel;
    }

    public static bool IsKnown(string? channel) =>
        Array.IndexOf(All, Normalize(channel)) >= 0;

    /// <summary>Picker label for a channel id.</summary>
    public static string Label(string? channel) => Normalize(channel) switch
    {
        "zlive" => "ZLive (beta)",
        "zcanary" => "ZCanary (experimental)",
        "zintegration" => "ZIntegration",
        _ => "Production",
    };

    /// <summary>Channel id for a picker label. Unknown labels normalize to production.</summary>
    public static string IdForLabel(string? label)
    {
        foreach (string channel in All)
        {
            if (string.Equals(Label(channel), label, StringComparison.OrdinalIgnoreCase))
                return channel;
        }

        return Normalize(label);
    }
}
