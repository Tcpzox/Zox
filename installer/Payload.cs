using System.Diagnostics;
using System.IO;
using System.Reflection;

namespace Zox.Setup;

/// <summary>
/// Where this installer gets Zox.exe from, and the path plumbing the window
/// shares.
///
/// THE APP TRAVELS BESIDE THE INSTALLER. Zox-Setup.exe ships inside
/// Zox-Setup.zip together with the same Zox.exe the release publishes:
///   1. .\Zox.exe          - the release layout (sidecar in the same folder)
///   2. .\payload\Zox.exe  - the old release folder layout, still understood
///
/// The installer never downloads an executable and never carries one inside
/// its own resources. Both of those are dropper shapes:
///   - an exe embedded as a managed resource is what Defender flagged as
///     [MSILRES:Zox.payload.exe] in 0.1.9 and earlier;
///   - fetching Zox.exe from GitHub at install time is a download-and-execute
///     sequence that Defender and Chrome Safe Browsing treat as malware
///     (0.1.10).
/// A zip with both files side by side has neither shape.
/// </summary>
internal static class Payload
{
    /// <summary>The app image the installer lays down.</summary>
    public const string AppExeName = "Zox.exe";

    /// <summary>Shown when the sidecar app is missing from the extracted folder.</summary>
    public const string MissingAppMessage =
        "Zox.exe was not found next to this installer. Extract the whole " +
        "Zox-Setup.zip to one folder and run Zox-Setup.exe from there.";

    /// <summary>
    /// The folder holding Zox.exe beside the installer. Null when the zip was
    /// only partially extracted (or Zox.exe was deleted) - the installer then
    /// refuses to install and says which file is missing.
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
    /// Copy the sidecar Zox.exe into the install folder, leaving the source
    /// untouched. Only Zox.exe is copied - never the installer's own files,
    /// which now sit in the same extracted folder.
    /// </summary>
    public static void CopyApp(string sidecarDir, string installDir)
    {
        Directory.CreateDirectory(installDir);

        string source = Path.Combine(sidecarDir, AppExeName);
        string target = Path.Combine(installDir, AppExeName);

        // Write under a temporary name, then swap. A half-written file must
        // never replace a working install.
        string staging = target + ".install";
        File.Copy(source, staging, overwrite: true);
        if (File.Exists(target))
        {
            // Zox runs elevated (its manifest demands it); a Read-only flag
            // copied from build output would break a restart over an old file.
            File.SetAttributes(target, FileAttributes.Normal);
            File.Delete(target);
        }
        File.Move(staging, target);

        CleanLegacyStaging();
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

    /// <summary>Full path of the running installer - what a shortcut and the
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
            : Path.Combine(BaseDirectory, "Zox-Setup.exe");
    }
}
