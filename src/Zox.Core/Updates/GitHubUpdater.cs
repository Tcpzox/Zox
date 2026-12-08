using System.Text.Json;
using Zox.Core.Logging;

namespace Zox.Core.Updates;

/// <summary>One downloadable file on a GitHub release.</summary>
public sealed record UpdateAsset(string Name, string DownloadUrl, long Size);

/// <summary>A GitHub release, reduced to what an updater needs.</summary>
public sealed record ReleaseInfo(
    string Tag,
    string Name,
    string Notes,
    string HtmlUrl,
    IReadOnlyList<UpdateAsset> Assets);

/// <summary>
/// Reads Zox's own releases from GitHub and stages the new executable.
///
/// Unauthenticated GitHub API, one request per launch: the public endpoint
/// allows 60 requests an hour per IP, and /releases/latest already excludes
/// drafts and prereleases, so a beta tag never installs itself on anyone.
///
/// The two halves are deliberately separate: this class knows how to read a
/// release and put a file on disk, and <c>UpdateHost</c> in the app knows when
/// to do it. Everything here is testable without a network or a running exe.
/// </summary>
public sealed class GitHubUpdater
{
    public const string Owner = "Tcpzox";
    public const string Repository = "Zox";

    /// <summary>GitHub rejects API calls that do not identify themselves.</summary>
    public const string UserAgent = "Zox-Updater";

    public static string LatestUrl =>
        $"https://api.github.com/repos/{Owner}/{Repository}/releases/latest";

    private readonly HttpClient _http;
    private readonly EventSink? _log;

    public GitHubUpdater(HttpClient http, EventSink? log = null)
    {
        _http = http;
        _log = log;
    }

    /// <summary>The latest release, or null when GitHub cannot be read.</summary>
    public async Task<ReleaseInfo?> GetLatestAsync(CancellationToken ct = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestUrl);
            request.Headers.UserAgent.ParseAdd(UserAgent);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");

            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                // 404 means no published release yet, which is not an error.
                _log?.Warn($"update: GitHub answered {(int)response.StatusCode}");
                return null;
            }

            return ParseRelease(await response.Content.ReadAsStringAsync(ct));
        }
        catch (Exception ex)
        {
            _log?.Warn($"update: could not read the latest release: {ex.Message}");
            return null;
        }
    }

    // ------------------------------------------------------------- parsing

    /// <summary>Parse the /releases/latest body. Null when it is not a release.</summary>
    public static ReleaseInfo? ParseRelease(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            string tag = Text(root, "tag_name");
            if (tag.Length == 0)
                return null;

            var assets = new List<UpdateAsset>();
            if (root.TryGetProperty("assets", out JsonElement list)
                && list.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in list.EnumerateArray())
                {
                    string name = Text(item, "name");
                    string url = Text(item, "browser_download_url");
                    if (name.Length == 0 || url.Length == 0)
                        continue;

                    long size = 0;
                    if (item.TryGetProperty("size", out JsonElement s)
                        && s.ValueKind == JsonValueKind.Number)
                        size = s.GetInt64();

                    assets.Add(new UpdateAsset(name, url, size));
                }
            }

            return new ReleaseInfo(tag, Text(root, "name"), Text(root, "body"),
                Text(root, "html_url"), assets);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    /// <summary>
    /// A tag as a comparable version: "v0.2.0", "0.2", "Zox 0.2.0" all work.
    /// Null when there is no version in it — an updater that guesses is worse
    /// than one that says "no".
    /// </summary>
    public static Version? ParseVersion(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return null;

        string tag2 = tag.Trim();
        int start = 0;
        while (start < tag2.Length && !char.IsAsciiDigit(tag2[start]))
            start++;
        if (start >= tag2.Length)
            return null;

        string text = tag2[start..];
        var numbers = new List<int>();
        foreach (string part in text.Split('.'))
        {
            int end = 0;
            while (end < part.Length && char.IsAsciiDigit(part[end]))
                end++;
            if (end == 0 || !int.TryParse(part[..end], out int number) || number < 0)
                break;

            numbers.Add(number);
            if (numbers.Count == 3)
                break;
        }

        if (numbers.Count == 0)
            return null;

        while (numbers.Count < 3)
            numbers.Add(0);

        return new Version(numbers[0], numbers[1], numbers[2]);
    }

    /// <summary>
    /// The release version when it is newer than <paramref name="current"/>,
    /// else null. Only major/minor/build count: the repository's assembly
    /// version carries a fourth part that tags never have, and comparing those
    /// directly would call every release newer than itself.
    /// </summary>
    public static string? NewerVersion(string? current, ReleaseInfo release)
    {
        Version? latest = ParseVersion(release.Tag);
        Version? installed = ParseVersion(current);
        if (latest is null || installed is null)
            return null;

        return latest > installed ? latest.ToString(3) : null;
    }

    /// <summary>
    /// The file to install: the bare exe if the release publishes one, because
    /// the setup needs a person to click through it. Assets that are not Zox
    /// executables are never downloaded.
    /// </summary>
    public static UpdateAsset? PickAsset(ReleaseInfo release)
    {
        List<UpdateAsset> exes = release.Assets
            .Where(a => a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            .ToList();

        // Deliberately NO last-resort "any Zox exe": a setup needs a person to
        // click through it and a standalone is a different artifact. Installing
        // either as if it were the app would be a silent wrong answer, so the
        // caller reports "the release has no Zox executable" instead.
        return exes.FirstOrDefault(a => a.Name.Equals("Zox.exe", StringComparison.OrdinalIgnoreCase))
            ?? exes.FirstOrDefault(a =>
                a.Name.Contains("Zox", StringComparison.OrdinalIgnoreCase)
                && !a.Name.Contains("Setup", StringComparison.OrdinalIgnoreCase)
                && !a.Name.Contains("standalone", StringComparison.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------ download

    /// <summary>
    /// Download an asset into <paramref name="directory"/> and return its path.
    /// A download that does not match GitHub's size, or that is not an
    /// executable, is deleted instead of being handed to the installer.
    /// </summary>
    public async Task<string> DownloadAsync(
        UpdateAsset asset, string directory, IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(directory);

        string name = Path.GetFileName(asset.Name);
        string path = Path.Combine(directory, name);
        string temp = path + ".part";

        using var response = await _http.GetAsync(
            asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        long total = response.Content.Headers.ContentLength ?? asset.Size;
        long written = 0;

        await using (Stream source = await response.Content.ReadAsStreamAsync(ct))
        await using (var target = File.Create(temp))
        {
            byte[] buffer = new byte[81920];
            int read;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), ct);
                written += read;
                if (total > 0)
                    progress?.Report(Math.Min(1.0, (double)written / total));
            }
        }

        if (total > 0 && written != total)
        {
            File.Delete(temp);
            throw new InvalidOperationException(
                $"update: download ended at {written} of {total} bytes");
        }

        if (!LooksExecutable(temp))
        {
            File.Delete(temp);
            throw new InvalidOperationException("update: the download is not a Windows executable");
        }

        File.Move(temp, path, overwrite: true);
        _log?.Info($"update: downloaded {name} ({written / 1024} KB)");
        return path;
    }

    private static bool LooksExecutable(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return stream.ReadByte() == 'M' && stream.ReadByte() == 'Z';
        }
        catch (IOException)
        {
            return false;
        }
    }

    // --------------------------------------------------------------- apply

    /// <summary>Attempts at staging the new build beside the target exe.</summary>
    private const int CopyAttempts = 4;

    /// <summary>Gap between staging attempts, in milliseconds.</summary>
    private const int CopyRetryDelayMs = 150;

    /// <summary>
    /// Put <paramref name="stagedExe"/> in place of <paramref name="targetExe"/>.
    /// See the overload carrying the failure reason.
    /// </summary>
    public static bool Apply(string stagedExe, string targetExe, EventSink? log = null) =>
        Apply(stagedExe, targetExe, log, out _);

    /// <summary>
    /// Put <paramref name="stagedExe"/> in place of <paramref name="targetExe"/>.
    ///
    /// Windows locks the image of a running exe, so the swap is rename-then-
    /// rename: the new build is copied BESIDE the target first (no installed
    /// file is touched if that fails), the running build becomes <c>.old</c>,
    /// and the staged one takes its name with a same-folder move.
    ///
    /// The copy that used to go straight onto <c>Zox.exe</c> was the reported
    /// "Downloaded 0.1.2, but could not install it": a freshly downloaded exe is
    /// often held for a moment by the antivirus scan that runs when it lands, so
    /// the copy failed even though the download was fine. It is retried now, and
    /// a real failure leaves the installed build exactly as it was instead of a
    /// half-written exe with the good copy parked in <c>.old</c>.
    ///
    /// <paramref name="error"/> carries the reason for the caller's status line.
    /// <c>.old</c> is deleted on the next launch (<see cref="CleanupOld"/>), when
    /// nothing holds it.
    /// </summary>
    public static bool Apply(string stagedExe, string targetExe, EventSink? log,
                             out string error)
    {
        error = "";
        string incoming = targetExe + ".new";
        string backup = targetExe + ".old";

        try
        {
            if (!File.Exists(stagedExe))
            {
                error = $"nothing staged at {stagedExe}";
                log?.Warn($"update: {error}");
                return false;
            }

            if (!StageBeside(stagedExe, incoming, log, out error))
                return false;

            if (File.Exists(backup))
                File.Delete(backup);

            File.Move(targetExe, backup, overwrite: true);
            try
            {
                File.Move(incoming, targetExe);
            }
            catch (Exception moveError)
            {
                // Half-an-update is worse than none: put the old build back
                // before reporting, so the app is still runnable.
                TryDelete(incoming);
                if (!File.Exists(targetExe))
                    File.Move(backup, targetExe, overwrite: true);
                throw new IOException(
                    $"could not move the staged build into place ({moveError.Message})",
                    moveError);
            }

            log?.Ok($"update: installed {Path.GetFileName(stagedExe)} over {Path.GetFileName(targetExe)}");
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            log?.Error($"update: could not replace {targetExe} — {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Copy the staged exe next to the target, retrying a few times. A download
    /// that has just landed is regularly held for a few hundred milliseconds by
    /// the antivirus scan of the new file; one attempt reported that as "could
    /// not install it". A partial copy is removed before each retry, so nothing
    /// half-written can be mistaken for the build.
    /// </summary>
    private static bool StageBeside(string stagedExe, string destination,
                                    EventSink? log, out string error)
    {
        error = "";

        for (int attempt = 1; attempt <= CopyAttempts; attempt++)
        {
            try
            {
                File.Copy(stagedExe, destination, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                TryDelete(destination);

                if (attempt == CopyAttempts)
                {
                    error = ex.Message;
                    log?.Warn($"update: could not stage the new build " +
                              $"({CopyAttempts} attempts) — {ex.Message}");
                    return false;
                }

                log?.Info($"update: staging failed (attempt {attempt} of " +
                          $"{CopyAttempts}), retrying — {ex.Message}");
                Thread.Sleep(CopyRetryDelayMs);
            }
        }

        return false;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception)
        {
            // Held by something else; the next launch cleans it up.
        }
    }

    /// <summary>Remove the <c>.old</c> image left by an earlier update, and
    /// any <c>.new</c> staging file an interrupted swap left behind.</summary>
    public static void CleanupOld(string targetExe, EventSink? log = null)
    {
        try
        {
            string backup = targetExe + ".old";
            if (File.Exists(backup))
            {
                File.Delete(backup);
                log?.Info("update: removed the previous build");
            }
        }
        catch (Exception)
        {
            // Still locked by a dying process; the next launch tries again.
        }

        TryDelete(targetExe + ".new");
    }
}
