using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;

namespace Zox.Setup;

/// <summary>
/// Where this installer gets Zox.exe from, and the small net48 bits
/// the app needs that net8 handed over for free.
///
/// THE APP IS DOWNLOADED, NOT EMBEDDED. Zox-Setup.exe no longer carries a
/// copy of Zox.exe inside it: an exe hidden inside another exe and written
/// to disk is the shape of a dropper, and it made Windows Defender flag the
/// installer as a Trojan. Install downloads Zox.exe from this version's
/// GitHub release and checks its SHA-256 against the SHA256SUMS.txt in the
/// same release before it replaces the real file. The install therefore
/// needs an internet connection.
///
/// For developer builds a sidecar is still preferred when present:
///   1. .\payload\Zox.exe          — the old release folder layout
///   2. .\Zox.exe                  — a Zox.exe you dropped next to it
/// </summary>
internal static class Payload
{
    /// <summary>The app image the installer lays down.</summary>
    public const string AppExeName = "Zox.exe";

    private const string ReleasesUrl = "https://github.com/Tcpzox/Zox/releases";
    private const string ChecksumFileName = "SHA256SUMS.txt";

    /// <summary>Logical name of the embedded WPF-UI copy.</summary>
    private const string WpfUiResourceName = "Wpf.Ui.dll";

    /// <summary>
    /// The folder holding Zox.exe beside the installer (developer builds only).
    /// Null when there is no sidecar; the shipped installer downloads the app
    /// from GitHub instead.
    /// </summary>
    public static string? SidecarDir()
    {
        string baseDir = BaseDirectory;

        string payloadDir = Path.Combine(baseDir, "payload");
        if (File.Exists(Path.Combine(payloadDir, AppExeName)))
            return payloadDir;

        if (File.Exists(Path.Combine(baseDir, AppExeName)))
            return baseDir;

        return null;
    }

    /// <summary>
    /// The version this installer was built for, e.g. "0.1.10". It picks the
    /// GitHub release the app is downloaded from (tag v0.1.10).
    /// </summary>
    public static string? InstalledVersion()
    {
        Version? version = Assembly.GetEntryAssembly()?.GetName().Version;
        if (version is null)
            return null;

        return $"{version.Major}.{version.Minor}.{(version.Build < 0 ? 0 : version.Build)}";
    }

    /// <summary>
    /// Download Zox.exe for this installer's version from the GitHub release
    /// and write it directly into the install folder.
    ///
    /// The download is checked against the SHA-256 listed for Zox.exe in the
    /// release's SHA256SUMS.txt before it is written to the install folder,
    /// so a broken or wrong download can never replace a working install.
    /// </summary>
    public static bool DownloadApp(string installDir, Action<int>? progress, out string error)
    {
        error = "";
        string? version = InstalledVersion();
        if (version is null)
        {
            error = "this installer does not know its own version.";
            return false;
        }

        string baseUrl = $"{ReleasesUrl}/download/v{version}";
        string appUrl = $"{baseUrl}/{AppExeName}";
        string sumsUrl = $"{baseUrl}/{ChecksumFileName}";

        try
        {
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("Zox-Setup/" + version);

                string sums = http.GetStringAsync(sumsUrl).GetAwaiter().GetResult();
                string? expected = FindChecksum(sums, AppExeName);
                if (expected is null)
                {
                    error = $"{ChecksumFileName} in release v{version} does not list {AppExeName}.";
                    return false;
                }

                byte[] data;
                using (var response = http.GetAsync(appUrl,
                           HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        error = $"GitHub returned HTTP {(int)response.StatusCode} for release v{version}.";
                        return false;
                    }

                    long? total = response.Content.Headers.ContentLength;
                    using (Stream stream = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                    using (var buffer = new MemoryStream())
                    {
                        var chunk = new byte[81920];
                        long readTotal = 0;
                        int lastPercent = -1;
                        int n;
                        while ((n = stream.Read(chunk, 0, chunk.Length)) > 0)
                        {
                            buffer.Write(chunk, 0, n);
                            readTotal += n;
                            if (progress is not null && total is > 0)
                            {
                                int percent = (int)(readTotal * 100 / total.Value);
                                if (percent != lastPercent)
                                {
                                    lastPercent = percent;
                                    progress(percent);
                                }
                            }
                        }

                        data = buffer.ToArray();
                    }
                }

                string actual;
                using (var sha = SHA256.Create())
                    actual = ToHex(sha.ComputeHash(data));

                if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                {
                    error = "the downloaded Zox.exe does not match the SHA-256 in the release checksums. Try again.";
                    return false;
                }

                Directory.CreateDirectory(installDir);
                string target = Path.Combine(installDir, AppExeName);

                // Write under a temporary name, then swap. A half-written file
                // must never replace a working install.
                string staging = target + ".download";
                File.WriteAllBytes(staging, data);
                if (File.Exists(target))
                    File.Delete(target);
                File.Move(staging, target);

                CleanLegacyStaging();
                return true;
            }
        }
        catch (HttpRequestException ex)
        {
            error = $"could not download {AppExeName} from GitHub ({ex.Message}). " +
                    "Check your internet connection and try again.";
            return false;
        }
        catch (Exception ex)
        {
            error = $"could not download {AppExeName} from GitHub ({ex.Message}). " +
                    "Check your internet connection and try again.";
            return false;
        }
    }

    /// <summary>Hash listed for <paramref name="fileName"/> in SHA256SUMS.txt,
    /// or null when the file does not list it. Lines look like
    /// "&lt;hash&gt;  Zox.exe".</summary>
    private static string? FindChecksum(string sums, string fileName)
    {
        foreach (string raw in sums.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0)
                continue;

            int space = line.IndexOfAny(new[] { ' ', '\t' });
            if (space <= 0)
                continue;

            string hash = line.Substring(0, space);
            string name = line.Substring(space).Trim().TrimStart('*');
            if (string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase))
                return hash;
        }

        return null;
    }

    private static string ToHex(byte[] bytes)
    {
        const string hex = "0123456789abcdef";
        var chars = new char[bytes.Length * 2];
        for (int i = 0; i < bytes.Length; i++)
        {
            chars[i * 2] = hex[bytes[i] >> 4];
            chars[i * 2 + 1] = hex[bytes[i] & 0xF];
        }
        return new string(chars);
    }

    /// <summary>
    /// Remove the old %LOCALAPPDATA%\Zox-Setup folder that earlier installer
    /// versions unpacked the app into. Best effort: a copy in use is left
    /// alone, and nothing on this machine needs it any more.
    /// </summary>
    private static void CleanLegacyStaging()
    {
        try
        {
            string old = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Zox-Setup");
            if (Directory.Exists(old))
                Directory.Delete(old, recursive: true);
        }
        catch (Exception)
        {
            // In use, or already gone. Either way it costs one file.
        }
    }

    // ------------------------------------------------------------ net48 bits

    /// <summary>
    /// The folder this exe is in. net8's <c>AppContext.BaseDirectory</c> is
    /// fine for a framework-dependent app; the launcher-style
    /// <c>Environment.ProcessPath</c> does not exist on net48, so this is the
    /// one place that answers "where am I" for both callers.
    /// </summary>
    public static string BaseDirectory { get; } =
        AppDomain.CurrentDomain.BaseDirectory.TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    /// <summary>Full path of the running installer — what a shortcut and the
    /// ARP uninstall string have to point at.</summary>
    public static string ExecutablePath { get; } = ResolveExecutablePath();

    private static string ResolveExecutablePath()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            string? path = process.MainModule?.FileName;
            // Length-pattern, not IsNullOrEmpty: the net48 reference
            // assemblies carry no nullability annotations, so the compiler
            // cannot learn "not null" from that call any more.
            if (path is { Length: > 0 })
                return path;
        }
        catch (Exception)
        {
            // Fall through to the assembly location.
        }

        string? assembly = Assembly.GetEntryAssembly()?.Location;
        return assembly is { Length: > 0 }
            ? assembly
            : Path.Combine(BaseDirectory, "Zox.Setup.exe");
    }

    /// <summary>
    /// Load WPF-UI out of this exe when it is not beside it.
    ///
    /// The installer ships as ONE file, so the DLL it was compiled against is
    /// not on disk at all: the loader asks, finds nothing, and raises
    /// <see cref="AppDomain.AssemblyResolve"/>. Answering from the embedded
    /// copy is what makes the single file work. A DLL sitting next to the exe
    /// still wins — the loader never asks — which is why a dev build in bin/
    /// behaves exactly like before.
    /// </summary>
    public static Assembly? Resolve(string name)
    {
        string simple = new AssemblyName(name).Name ?? "";

        // Only Wpf.Ui is ever resolved here, and only from the embedded copy.
        // Loading a DLL from the installer's folder let anything dropped next
        // to the exe run inside the installer, so external files are ignored.
        if (!string.Equals(simple, "Wpf.Ui", StringComparison.OrdinalIgnoreCase))
            return null;

        using Stream? stream = Assembly.GetEntryAssembly()?
            .GetManifestResourceStream(WpfUiResourceName);
        if (stream is null)
            return null;

        var bytes = new byte[stream.Length];
        int read = 0;
        while (read < bytes.Length)
        {
            int n = stream.Read(bytes, read, bytes.Length - read);
            if (n <= 0)
                break;
            read += n;
        }

        // Load(byte[]) rather than LoadFrom: there is no file to point at.
        return Assembly.Load(bytes);
    }

    /// <summary>Wire the resolver up. Called from App's static constructor,
    /// before anything can touch a WPF-UI type.</summary>
    public static void InstallResolver() =>
        AppDomain.CurrentDomain.AssemblyResolve += (_, args) =>
            Resolve(args.Name);
}
