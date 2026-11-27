using System.Security.Cryptography;

namespace Zox.Core.Deployment;

/// <summary>Download progress for the UI.</summary>
public readonly record struct CdnProgress(string PackageName, long BytesRead, long TotalBytes)
{
    public double Fraction => TotalBytes <= 0 ? 0 : (double)BytesRead / TotalBytes;
}

/// <summary>
/// Fetches manifests and packages from Roblox's CDN mirrors.
///
/// The base-URL list and the "package files are addressed by their MD5
/// signature" trick are ported from Bloxstrap (MIT) and cross-checked against
/// the Bloxstrap wiki's CDN table:
///
///   https://setup.rbxcdn.com/            balanced (preferred)
///   https://setup-ak.rbxcdn.com/         Akamai mirror
///   https://setup-cfly.rbxcdn.com/       Cachefly mirror
///   https://roblox-setup.cachefly.net/   Cachefly, original domain
///   https://s3.amazonaws.com/setup.roblox.com/   origin, slowest
///
/// Every fetch walks the list in order, so one dead mirror degrades to a
/// slower download rather than a failed install.
/// </summary>
public sealed class CdnClient
{
    public static readonly string[] DefaultBaseUrls =
    [
        "https://setup.rbxcdn.com/",
        "https://setup-ak.rbxcdn.com/",
        "https://setup-cfly.rbxcdn.com/",
        "https://roblox-setup.cachefly.net/",
        "https://s3.amazonaws.com/setup.roblox.com/",
    ];

    private const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";

    private readonly HttpClient _http;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public CdnClient(HttpClient http,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _delay = delay ?? Task.Delay;
    }

    /// <summary>Per-request timeout.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Pause before retrying the next mirror.</summary>
    public TimeSpan MirrorRetryDelay { get; init; } = TimeSpan.FromMilliseconds(300);

    // ------------------------------------------------------------- URLs

    /// <summary>"{guid}-rbxPkgManifest.txt" at the root of a base URL.</summary>
    public static string ManifestUrl(string baseUrl, string versionGuid) =>
        baseUrl.TrimEnd('/') + "/" + versionGuid + "-rbxPkgManifest.txt";

    /// <summary>
    /// Package binaries are addressed as "&lt;guid&gt;-&lt;filename&gt;" at the
    /// mirror root — NOT by their signature. Verified against the live CDN
    /// 2026-10-02: /&lt;signature&gt; returns 403, while
    /// /&lt;guid&gt;-content-avatar.zip returns the package whose MD5 matches the
    /// manifest signature exactly. The signature is only a cache key and a
    /// checksum, never a URL. (Bloxstrap builds the same string in
    /// Bootstrapper.cs via Deployment.GetLocation.)
    /// </summary>
    public static string PackageUrl(string baseUrl, string versionGuid,
                                    string packageName) =>
        baseUrl.TrimEnd('/') + "/" + versionGuid + "-" + packageName;

    // ------------------------------------------------------------- manifest

    /// <summary>Fetch and parse the package manifest, walking the mirrors.</summary>
    public async Task<List<RobloxPackage>> FetchManifestAsync(
        string versionGuid,
        IReadOnlyList<string>? baseUrls = null,
        CancellationToken ct = default)
    {
        baseUrls ??= DefaultBaseUrls;
        var errors = new List<string>();

        foreach (string baseUrl in baseUrls)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                string body = await GetStringAsync(
                    ManifestUrl(baseUrl, versionGuid), ct).ConfigureAwait(false);
                return PackageManifest.Parse(body);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                errors.Add($"{baseUrl}: {ex.Message}");
                await _delay(MirrorRetryDelay, ct).ConfigureAwait(false);
            }
        }

        throw new HttpRequestException(
            "could not fetch rbxPkgManifest.txt from any mirror: "
            + string.Join("; ", errors));
    }

    // ------------------------------------------------------------- packages

    /// <summary>
    /// Download one package to <paramref name="destination"/>, verifying its
    /// MD5 and reporting progress. A cached file whose MD5 already matches is
    /// reused without touching the network, which is what makes a re-run after
    /// a failure cheap.
    /// </summary>
    /// <returns>true when the file is present and verified.</returns>
    public async Task<bool> DownloadPackageAsync(
        RobloxPackage package,
        string versionGuid,
        string destination,
        IProgress<CdnProgress>? progress = null,
        string? stealFromDir = null,
        IReadOnlyList<string>? baseUrls = null,
        CancellationToken ct = default)
    {
        baseUrls ??= DefaultBaseUrls;

        if (File.Exists(destination)
            && string.Equals(await Md5FileAsync(destination, ct).ConfigureAwait(false),
                             package.Signature, StringComparison.OrdinalIgnoreCase))
        {
            progress?.Report(new CdnProgress(package.Name, package.PackedSize,
                                            package.PackedSize));
            return true;                      // cached and intact
        }

        // The stock Roblox bootstrapper also caches packages keyed by MD5, so if
        // Roblox has already downloaded this version we can copy instead of
        // re-fetching. Same trick Bloxstrap calls "let's cheat".
        if (stealFromDir is not null)
        {
            string donor = Path.Combine(stealFromDir, package.Signature);
            if (File.Exists(donor)
                && string.Equals(await Md5FileAsync(donor, ct).ConfigureAwait(false),
                                 package.Signature, StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(donor, destination, overwrite: true);
                progress?.Report(new CdnProgress(package.Name, package.PackedSize,
                                                package.PackedSize));
                return true;
            }
        }

        var errors = new List<string>();
        foreach (string baseUrl in baseUrls)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await DownloadToFileAsync(PackageUrl(baseUrl, versionGuid, package.Name),
                                         destination, package, progress, ct)
                    .ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                errors.Add($"{baseUrl}: {ex.Message}");
                TryDelete(destination);
                await _delay(MirrorRetryDelay, ct).ConfigureAwait(false);
            }
        }

        throw new HttpRequestException(
            $"could not download {package.Name} from any mirror: "
            + string.Join("; ", errors));
    }

    private async Task DownloadToFileAsync(string url, string destination,
        RobloxPackage package, IProgress<CdnProgress>? progress, CancellationToken ct)
    {
        string? dir = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        // download to a temp file so a cancelled/partial download can never be
        // mistaken for a cached-good package on the next run
        string tmp = destination + ".part";

        using (var req = new HttpRequestMessage(HttpMethod.Get, url))
        {
            req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Timeout);

            using var resp = await _http.SendAsync(req,
                HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            long total = resp.Content.Headers.ContentLength
                         ?? package.PackedSize;

            await using var src = await resp.Content.ReadAsStreamAsync(cts.Token)
                .ConfigureAwait(false);
            await using var dst = new FileStream(tmp, FileMode.Create,
                FileAccess.Write, FileShare.None, 81920, useAsync: true);

            byte[] buffer = new byte[81920];
            long read = 0;
            int n;
            while ((n = await src.ReadAsync(buffer, cts.Token).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, n), cts.Token).ConfigureAwait(false);
                read += n;
                progress?.Report(new CdnProgress(package.Name, read, total));
            }
        }

        string md5 = await Md5FileAsync(tmp, ct).ConfigureAwait(false);
        if (!string.Equals(md5, package.Signature, StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(tmp);
            throw new InvalidDataException(
                $"{package.Name}: MD5 mismatch (expected {package.Signature}, got {md5})");
        }

        File.Move(tmp, destination, overwrite: true);
        progress?.Report(new CdnProgress(package.Name, package.PackedSize,
                                        package.PackedSize));
    }

    // ------------------------------------------------------------- helpers

    private async Task<string> GetStringAsync(string url, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Timeout);

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);

        using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
    }

    /// <summary>Lowercase hex MD5 of a file.</summary>
    public static async Task<string> Md5FileAsync(string path, CancellationToken ct = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read, 81920, useAsync: true);
        byte[] hash = await MD5.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // best effort — a locked temp file must not mask the real error
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}