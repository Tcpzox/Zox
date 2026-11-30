using System.Text.Json;
using System.Text.Json.Serialization;

namespace Zox.Core.Deployment;

/// <summary>
/// Latest WindowsPlayer client info. Field names mirror Roblox's JSON exactly
/// (port of Bloxstrap's Models/APIs/Roblox/ClientVersion.cs, MIT).
/// </summary>
public sealed class ClientVersion
{
    [JsonPropertyName("version")]
    public string Version { get; set; } = "";

    /// <summary>The version GUID, e.g. "version-02c37bc51a384b8f". This is the
    /// key to every other deployment URL.</summary>
    [JsonPropertyName("clientVersionUpload")]
    public string VersionGuid { get; set; } = "";

    [JsonPropertyName("bootstrapperVersion")]
    public string BootstrapperVersion { get; set; } = "";
}

/// <summary>
/// Asks Roblox's settings CDN which client version is current.
/// Port of the version-check half of Bloxstrap's Bootstrapper.
///
/// Endpoint verified live 2026-10-02; it returns exactly three keys:
/// version, clientVersionUpload, bootstrapperVersion.
/// </summary>
public sealed class VersionCheck
{
    public const string DefaultUrl =
        "https://clientsettingscdn.roblox.com/v2/client-version/WindowsPlayer";

    private const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";

    private readonly HttpClient _http;

    public VersionCheck(HttpClient http) => _http = http;

    /// <summary>
    /// The version endpoint for a deployment channel. Production is the plain
    /// endpoint; every other channel appends <c>/channel/&lt;name&gt;</c>, which is
    /// what Voidstrap's Deployment.GetInfo builds and what the CDN serves.
    /// </summary>
    public static string UrlForChannel(string? channel)
    {
        string normalized = DeploymentChannel.Normalize(channel);
        return normalized == DeploymentChannel.Production
            ? DefaultUrl
            : DefaultUrl + "/channel/" + Uri.EscapeDataString(normalized);
    }

    /// <summary>Fetch the latest version. Throws if the endpoint is unreachable
    /// or the payload is unusable — the caller decides whether that's fatal.</summary>
    public async Task<ClientVersion> GetLatestAsync(
        string url = DefaultUrl, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);

        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        ClientVersion? version;
        try
        {
            version = JsonSerializer.Deserialize<ClientVersion>(body);
        }
        catch (JsonException ex)
        {
            // a proxy/captive portal can answer 200 with non-JSON. Don't leak
            // JsonException past this boundary — callers handle one type.
            throw new InvalidDataException(
                $"client-version response was not JSON: {ex.Message}", ex);
        }

        if (version is null || string.IsNullOrWhiteSpace(version.VersionGuid))
            throw new InvalidDataException(
                "client-version response had no clientVersionUpload field");

        return version;
    }

    /// <summary>
    /// True when <paramref name="installedGuid"/> differs from the latest —
    /// i.e. an update is warranted. A missing install always counts as stale.
    /// </summary>
    public bool NeedsUpdate(string? installedGuid, ClientVersion latest) =>
        !string.Equals(installedGuid, latest.VersionGuid, StringComparison.OrdinalIgnoreCase);
}