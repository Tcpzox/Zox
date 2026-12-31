using System.Globalization;
using System.Text.Json;

namespace Zox.Core.Network;

/// <summary>One public server from Roblox's games API.</summary>
public sealed record RobloxServerInfo
{
    public string Id { get; init; } = "";
    public int Playing { get; init; }
    public int MaxPlayers { get; init; }
    public int Ping { get; init; }
    public int Fps { get; init; }

    public string Describe() =>
        $"{(Ping > 0 ? Ping.ToString(CultureInfo.InvariantCulture) + " ms" : "ping n/a")} - " +
        $"{Playing}/{Math.Max(Playing, MaxPlayers)} players" +
        (Fps > 0 ? $" - {Fps} fps" : "");
}

public sealed record RobloxServerListResult(
    bool Ok, string Message, IReadOnlyList<RobloxServerInfo> Servers, string NextCursor = "");

/// <summary>
/// Lists public servers for a place through
/// <c>games.roblox.com/v1/games/{placeId}/servers/Public</c>. The HTTP handler
/// is injectable so parsing and sorting are tested without the network.
/// </summary>
public sealed class RobloxServersClient : IDisposable
{
    public const string BaseUrl = "https://games.roblox.com/v1/games/";
    private const int MaxServersPerFetch = 100;

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public RobloxServersClient(HttpMessageHandler? handler = null)
    {
        _http = handler is null
            ? new HttpClient { Timeout = TimeSpan.FromSeconds(10) }
            : new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        _ownsHttp = true;
    }

    public static string BuildUrl(long placeId, string? cursor, int limit)
    {
        int capped = Math.Clamp(limit, 10, MaxServersPerFetch);
        string url = $"{BaseUrl}{placeId.ToString(CultureInfo.InvariantCulture)}/servers/Public" +
                     $"?sortOrder=Desc&limit={capped.ToString(CultureInfo.InvariantCulture)}";
        if (!string.IsNullOrWhiteSpace(cursor))
            url += "&cursor=" + Uri.EscapeDataString(cursor.Trim());
        return url;
    }

    public async Task<RobloxServerListResult> FetchAsync(
        long placeId, string? cursor = null, int limit = 100, CancellationToken ct = default)
    {
        if (placeId <= 0)
            return new RobloxServerListResult(false, "Enter a Place ID first.", []);

        try
        {
            using HttpResponseMessage response =
                await _http.GetAsync(BuildUrl(placeId, cursor, limit), ct).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
                return new RobloxServerListResult(
                    false, $"Roblox returned HTTP {(int)response.StatusCode}. Try again in a moment.", []);

            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return Parse(body);
        }
        catch (OperationCanceledException)
        {
            return new RobloxServerListResult(false, "The server list request timed out.", []);
        }
        catch (Exception ex)
        {
            return new RobloxServerListResult(false, $"Could not fetch servers: {ex.Message}", []);
        }
    }

    /// <summary>Parse the Public servers JSON into a sorted, bounded list.</summary>
    public static RobloxServerListResult Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            var servers = new List<RobloxServerInfo>();

            if (root.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement row in data.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Object)
                        continue;
                    if (!row.TryGetProperty("id", out JsonElement idEl) || idEl.ValueKind != JsonValueKind.String)
                        continue;
                    string id = idEl.GetString() ?? "";
                    if (id.Length == 0)
                        continue;

                    servers.Add(new RobloxServerInfo
                    {
                        Id = id,
                        Playing = IntProperty(row, "playing"),
                        MaxPlayers = IntProperty(row, "maxPlayers"),
                        Ping = IntProperty(row, "ping"),
                        Fps = IntProperty(row, "fps"),
                    });
                    if (servers.Count >= MaxServersPerFetch)
                        break;
                }
            }

            string next = "";
            if (root.TryGetProperty("nextPageCursor", out JsonElement cursor) &&
                cursor.ValueKind == JsonValueKind.String)
                next = cursor.GetString() ?? "";

            // Lowest ping first (unknown ping last), then the least-full server.
            servers.Sort((a, b) =>
            {
                int pa = a.Ping > 0 ? a.Ping : int.MaxValue;
                int pb = b.Ping > 0 ? b.Ping : int.MaxValue;
                int byPing = pa.CompareTo(pb);
                return byPing != 0 ? byPing : a.Playing.CompareTo(b.Playing);
            });

            return new RobloxServerListResult(
                true,
                servers.Count == 0 ? "No public servers returned for that place." : $"{servers.Count} server(s).",
                servers,
                next);
        }
        catch (Exception ex)
        {
            return new RobloxServerListResult(false, $"Could not read the server list: {ex.Message}", []);
        }
    }

    private static int IntProperty(JsonElement row, string name)
    {
        if (!row.TryGetProperty(name, out JsonElement value))
            return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number))
            return number;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double d) && double.IsFinite(d))
            return (int)Math.Clamp(d, 0, int.MaxValue);
        return 0;
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}
