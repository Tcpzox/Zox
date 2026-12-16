using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Zox.Core.Cheats;

/// <summary>
/// Community-shared struct offset tables. A local dump is uploaded to the Zox
/// board worker (the same Worker the Community page talks to), so a user who
/// dumps a new Roblox build shares the table with everyone instead of one
/// person updating it by hand.
///
/// The endpoints are public and anonymous; the Worker validates the shape and
/// the required keys before storing, and <see cref="CheatOffsetFetcher"/> reads
/// the table for a build back from <see cref="TableUrl"/>.
/// </summary>
public static class CommunityOffsets
{
    public const string BaseUrl = "https://zox-board.zoxboard.workers.dev";

    private static readonly Regex VersionPattern =
        new(@"^version-[0-9a-f]{16}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string TableUrl(string version) => $"{BaseUrl}/offsets/struct/{version}";

    public static string UploadUrl => $"{BaseUrl}/offsets/upload";

    /// <summary>True for a real Roblox build id ("version-" + 16 hex digits).</summary>
    public static bool IsValidVersion(string? version) =>
        version is not null && VersionPattern.IsMatch(version.Trim());

    /// <summary>
    /// Send a dumped table for <paramref name="version"/>. Never throws: sharing
    /// is a bonus after a working local dump, never a reason to fail one.
    /// </summary>
    public static async Task<(bool Ok, string Message)> UploadAsync(
        string version,
        IReadOnlyDictionary<string, ulong> offsets,
        HttpClient? http = null,
        CancellationToken ct = default)
    {
        version = (version ?? "").Trim();

        if (!IsValidVersion(version))
            return (false, "no valid Roblox build to share");
        if (offsets.Count < CheatOffsetTable.MinValidEntries)
            return (false, $"only {offsets.Count} keys — too few to share");

        bool owns = http is null;
        http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        try
        {
            string payload = JsonSerializer.Serialize(new { version, offsets });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await http.PostAsync(UploadUrl, content, ct)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
                return (false, $"HTTP {(int)response.StatusCode}");

            return (true, $"Shared {offsets.Count} keys for {version}");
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
