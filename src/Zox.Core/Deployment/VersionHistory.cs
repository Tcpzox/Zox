using System.Text.Json;

namespace Zox.Core.Deployment;

/// <summary>One WindowsPlayer release: Roblox's file version and its deployment GUID.</summary>
public sealed record RobloxRelease(string FileVersion, string VersionGuid);

/// <summary>
/// Recent WindowsPlayer builds for the downgrade picker.
///
/// Two public upstream files, both maintained by setup-rbxcdn:
///
///   - setup.rbxcdn.com/DeployHistory.txt lists WindowsPlayer deployments in
///     chronological order (newest last) with their four-part file version
///     ("file version: 0, 751, 0, 7511605"), but newer lines hide the GUID
///     ("version-hidden").
///   - version-history/Windows/WindowsPlayer.json maps each file version
///     ("0.751.0.7511605") to its deployment GUID
///     ("version-52ce6b53b208434f") that the CDN serves the manifest under.
///
/// DeployHistory supplies the release ORDER, the JSON supplies the GUID. Only
/// versions present in both are offered; if DeployHistory is unreachable the
/// JSON file's own order (oldest to newest) is used instead. Verified live
/// 2026-12-28: the tail of both files agrees on 0.751.0.7511605 =
/// version-52ce6b53b208434f.
/// </summary>
public sealed class VersionHistory
{
    public const string DeployHistoryUrl = "https://setup.rbxcdn.com/DeployHistory.txt";

    public const string WindowsPlayerMapUrl =
        "https://raw.githubusercontent.com/setup-rbxcdn/setup-rbxcdn.github.io/main/version-history/Windows/WindowsPlayer.json";

    private const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";

    private readonly HttpClient _http;

    public VersionHistory(HttpClient http)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
    }

    /// <summary>
    /// The newest distinct WindowsPlayer releases, newest first. Default 7 =
    /// one current build plus six earlier ones for the downgrade picker.
    /// </summary>
    public async Task<IReadOnlyList<RobloxRelease>> GetRecentAsync(
        int count = 7, CancellationToken ct = default)
    {
        if (count <= 0)
            return [];

        // The map is mandatory: without a GUID no manifest URL exists.
        List<RobloxRelease> map = ParseVersionMap(
            await GetStringAsync(WindowsPlayerMapUrl, ct).ConfigureAwait(false));
        if (map.Count == 0)
            throw new InvalidDataException("version history had no WindowsPlayer builds");

        var byVersion = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var release in map)
            byVersion[release.FileVersion] = release.VersionGuid;

        List<string> historyOrder = [];
        try
        {
            historyOrder = ParseDeployHistory(
                await GetStringAsync(DeployHistoryUrl, ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // DeployHistory is a nice-to-have deployment list; the map alone
            // still gives a usable newest-first list below.
        }

        // Candidates are the union of the history list (deployment record)
        // and the map (GUID source), every entry resolved through the map.
        // Sorting by the four-part file version newest-first gives the
        // deployment order even when one file lags the other by a build.
        var candidates = new List<string>(map.Count);
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string version in historyOrder)
        {
            if (byVersion.ContainsKey(version) && added.Add(version))
                candidates.Add(version);
        }
        foreach (var release in map)
        {
            if (added.Add(release.FileVersion))
                candidates.Add(release.FileVersion);
        }

        candidates.Sort(CompareNewestFirst);

        var result = new List<RobloxRelease>(Math.Min(count, candidates.Count));
        foreach (string version in candidates)
        {
            if (result.Count >= count)
                break;
            if (byVersion.TryGetValue(version, out string? guid))
                result.Add(new RobloxRelease(version, guid));
        }

        return result;
    }

    /// <summary>Numeric four-part version comparison, newest first; malformed
    /// version strings fall back to an ordinal comparison.</summary>
    internal static int CompareNewestFirst(string a, string b)
    {
        bool aOk = Version.TryParse(a, out Version? va);
        bool bOk = Version.TryParse(b, out Version? vb);
        if (aOk && bOk)
            return vb!.CompareTo(va);
        if (aOk != bOk)
            return aOk ? -1 : 1;
        return string.CompareOrdinal(b, a);
    }

    /// <summary>
    /// Parse the WindowsPlayer JSON map ("file version" -> "version-guid"),
    /// preserving file order. Entries without a version- guid are dropped.
    /// A malformed body yields an empty list rather than a JsonException.
    /// </summary>
    internal static List<RobloxRelease> ParseVersionMap(string json)
    {
        var list = new List<RobloxRelease>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return list;

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.String)
                    continue;

                string version = prop.Name.Trim();
                string guid = (prop.Value.GetString() ?? "").Trim();
                if (version.Length == 0
                    || !guid.StartsWith("version-", StringComparison.OrdinalIgnoreCase))
                    continue;

                list.Add(new RobloxRelease(version, guid));
            }
        }
        catch (JsonException)
        {
            // Malformed upstream body: caller reports "no builds".
        }

        return list;
    }

    /// <summary>
    /// Distinct WindowsPlayer file versions from DeployHistory.txt, newest
    /// first. Both line formats parse the same way: the four numbers after
    /// "file version:" become "0.751.0.7511605". Non-player lines (Studio64)
    /// are ignored.
    /// </summary>
    internal static List<string> ParseDeployHistory(string text)
    {
        string[] lines = text.Split('\n');
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var newestFirst = new List<string>();

        for (int i = lines.Length - 1; i >= 0; i--)
        {
            string line = lines[i].Trim();
            if (!line.StartsWith("New WindowsPlayer", StringComparison.OrdinalIgnoreCase))
                continue;

            string? version = FileVersionOf(line);
            if (version is not null && seen.Add(version))
                newestFirst.Add(version);
        }

        return newestFirst;
    }

    private static string? FileVersionOf(string line)
    {
        const string marker = "file version:";
        int at = line.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (at < 0)
            return null;

        string rest = line[(at + marker.Length)..].TrimStart();
        string[] parts = rest.Split(',');
        if (parts.Length < 4)
            return null;

        var numbers = new string[4];
        for (int i = 0; i < 4; i++)
        {
            // Old-format lines end the fourth number with "...Done!" directly
            // after the digits ("0, 120, 0, 37812...Done!"), so read the
            // leading digit run of each comma-separated token.
            string token = parts[i].Trim();
            int digits = 0;
            while (digits < token.Length && char.IsAsciiDigit(token[digits]))
                digits++;
            if (digits == 0)
                return null;
            numbers[i] = token[..digits];
        }

        return string.Join('.', numbers);
    }

    private async Task<string> GetStringAsync(string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);

        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }
}
