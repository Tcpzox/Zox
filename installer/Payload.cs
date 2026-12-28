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

    /// <summary>The installer exe name, both in the zip and in the installed copy.</summary>
    public const string SetupExeName = "Zox-Setup.exe";

    /// <summary>
    /// What Zox-Setup.zip puts beside Zox-Setup.exe. The installer copies these
    /// three into &lt;install&gt;\setup so the shortcuts and the Add/Remove
    /// Programs entry point at a copy that stays put even after the extracted
    /// zip folder is deleted.
    /// </summary>
    private static readonly string[] InstallerFiles =
    {
        SetupExeName,
        SetupExeName + ".config",
        "Wpf.Ui.dll",
    };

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

        // The installed copy of the installer lives in <install>\setup, one
        // level below <install>\Zox.exe. Reinstalling through the Start Menu
        // or Add/Remove Programs copy works without the original zip folder.
        string? parent = Path.GetDirectoryName(baseDir);
        if (parent is { Length: > 0 }
            && string.Equals(Path.GetFileName(baseDir), "setup", StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.Combine(parent, AppExeName)))
            return parent;

        return null;
    }

    /// <summary>The folder holding the installed copy of the installer.</summary>
    public static string InstalledSetupDir(string installDir) =>
        Path.Combine(installDir, "setup");

    /// <summary>The installed copy of Zox-Setup.exe that shortcuts and ARP point at.</summary>
    public static string InstalledSetupExe(string installDir) =>
        Path.Combine(InstalledSetupDir(installDir), SetupExeName);

    /// <summary>
    /// Copy the sidecar Zox.exe into the install folder, leaving the source
    /// untouched. Only Zox.exe is copied - never the installer's own files,
    /// which now sit in the same extracted folder.
    /// Returns false when the source and destination are the same file (the
    /// installed copy reinstalling over itself).
    /// </summary>
    public static bool CopyApp(string sidecarDir, string installDir)
    {
        Directory.CreateDirectory(installDir);

        string source = Path.Combine(sidecarDir, AppExeName);
        string target = Path.Combine(installDir, AppExeName);

        if (SamePath(source, target))
        {
            CleanLegacyStaging();
            return false;
        }

        CopyReplacing(source, target);
        CleanLegacyStaging();
        return true;
    }

    /// <summary>
    /// Copy this installer's own files into &lt;install&gt;\setup. Returns how
    /// many files were written (0 when the running copy is already the
    /// installed copy). Missing optional files (the .config, the DLL) are
    /// skipped rather than failing the install; Zox-Setup.exe itself is
    /// always present because it is the running process.
    /// </summary>
    public static int CopyInstaller(string installDir)
    {
        string targetDir = InstalledSetupDir(installDir);
        Directory.CreateDirectory(targetDir);

        int copied = 0;
        foreach (string name in InstallerFiles)
        {
            string source = Path.Combine(BaseDirectory, name);
            string target = Path.Combine(targetDir, name);
            if (!File.Exists(source) || SamePath(source, target))
                continue;

            CopyReplacing(source, target);
            copied++;
        }

        return copied;
    }

    /// <summary>
    /// Write under a temporary name, then swap. A half-written file must never
    /// replace a working install.
    /// </summary>
    private static void CopyReplacing(string source, string target)
    {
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
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b),
            StringComparison.OrdinalIgnoreCase);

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
