using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Zox.Core.Offsets;

/// <summary>
/// Community-shared FastFlag offset tables, one per Roblox build. A local flag
/// dump is uploaded here (anonymous, best effort), and the offset fetcher tries
/// this table first for the installed build so nobody else has to dump when the
/// normal upstream sources are down after a Roblox update.
/// </summary>
public static class CommunityFlagOffsets
{
    public const string BaseUrl = "https://zox-board.zoxboard.workers.dev";
    public const int MinValidEntries = 100;
    public const int MaxEntries = 40000;

    private static readonly Regex VersionPattern =
        new(@"^version-[0-9a-f]{16}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string TableUrl(string version) => $"{BaseUrl}/offsets/flags/{version}";

    public static string UploadUrl => $"{BaseUrl}/offsets/flags/upload";

    public static bool IsValidVersion(string? version) =>
        version is not null && VersionPattern.IsMatch(version.Trim());

    /// <summary>Put the community table for this build first in the fetch list.</summary>
    public static string[] UrlsFor(string[] baseUrls, string? version, string? sourceId)
    {
        string v = (version ?? "").Trim();
        if (!IsValidVersion(v) ||
            string.Equals(sourceId, OffsetCatalog.CustomSourceId,
                StringComparison.OrdinalIgnoreCase))
            return baseUrls;

        return [TableUrl(v), .. baseUrls];
    }

    /// <summary>Send a locally dumped flag table. Never throws.</summary>
    public static async Task<(bool Ok, string Message)> UploadAsync(
        string version,
        IReadOnlyDictionary<string, ulong> offsets,
        HttpClient? http = null,
        CancellationToken ct = default)
    {
        version = (version ?? "").Trim();
        if (!IsValidVersion(version))
            return (false, "no valid Roblox build to share");
        if (offsets.Count < MinValidEntries)
            return (false, $"only {offsets.Count} flags — too few to share");
        if (offsets.Count > MaxEntries)
            return (false, $"{offsets.Count} flags — over the board limit");

        bool owns = http is null;
        http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(20) };

        try
        {
            string payload = JsonSerializer.Serialize(new { version, offsets });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await http.PostAsync(UploadUrl, content, ct)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
                return (false, $"HTTP {(int)response.StatusCode}");

            return (true, $"Shared {offsets.Count:N0} flag offsets for {version}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
        finally
        {
            if (owns)
                http.Dispose();
        }
    }
}
