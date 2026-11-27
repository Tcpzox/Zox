using System.Diagnostics;
using System.IO;
using System.Reflection;

namespace Zox.Setup;

/// <summary>
/// Where this installer's working files come from, and the small net48 bits
/// the app needs that net8 handed over for free.
///
/// THE PAYLOAD. The installer used to require Zox.exe beside it — or in a
/// .\payload\ subfolder — and the owner's friend proved what that is worth:
/// a downloaded, double-clicked Zox-Setup.exe did nothing at all, with a red
/// status line nobody reads. Now release.ps1 hands the published app to the
/// compiler as <c>Zox.payload.exe</c> and this class unpacks it. A fresh
/// installer exe is therefore sufficient on its own, from anywhere, on any
/// machine.
///
/// The sidecar layouts still work, in this order:
///   1. the embedded copy          — the shipped installer
///   2. .\payload\Zox.exe          — the release folder layout
///   3. .\Zox.exe                  — a Zox.exe you dropped next to it
/// which keeps a developer build and the old hand-assembled folder working.
/// </summary>
internal static class Payload
{
    /// <summary>The app image the installer lays down.</summary>
    public const string AppExeName = "Zox.exe";

    /// <summary>Logical name given to the payload in the csproj.</summary>
    private const string AppResourceName = "Zox.payload.exe";

    /// <summary>Logical name of the embedded WPF-UI copy.</summary>
    private const string WpfUiResourceName = "Wpf.Ui.dll";

    private static string? _resolvedDir;

    /// <summary>True once the app has been taken from the EMBEDDED copy this
    /// run — whether it was unpacked now or was already sitting in the staging
    /// folder from an earlier run. Only then is there something to clean up:
    /// a sidecar payload is the user's own file and is never touched.</summary>
    private static bool _usedExtractedApp;

    /// <summary>
    /// The folder holding Zox.exe, unpacking the embedded copy first. Null
    /// when there is nothing to install — which is the only case where the
    /// window still has to say "the app is missing".
    /// </summary>
    public static string? AppDir()
    {
        if (_resolvedDir is not null)
            return _resolvedDir;

        string baseDir = BaseDirectory;

        if (ExtractEmbedded(out string extracted))
        {
            _resolvedDir = extracted;
            return _resolvedDir;
        }

        string payloadDir = Path.Combine(baseDir, "payload");
        if (File.Exists(Path.Combine(payloadDir, AppExeName)))
        {
            _resolvedDir = payloadDir;
            return _resolvedDir;
        }

        if (File.Exists(Path.Combine(baseDir, AppExeName)))
        {
            _resolvedDir = baseDir;
            return _resolvedDir;
        }

        return null;
    }

    /// <summary>True when the shipped exe carries its own payload.</summary>
    public static bool HasEmbeddedApp => Assembly.GetEntryAssembly()?
        .GetManifestResourceInfo(AppResourceName) is not null;

    /// <summary>
    /// Write the embedded app to a staging folder and hand back the folder.
    ///
    /// %LOCALAPPDATA%\Zox-Setup, NOT %TEMP% and NOT %LOCALAPPDATA%\Zox: a
    /// locked-down machine can clear TEMP mid-install, and the app's own data
    /// root has to mean "the app's data" — a 7 MB unpacked copy of the exe
    /// sitting in it would make a first install look like a broken one. The
    /// folder is removed after a successful install.
    /// </summary>
    private static bool ExtractEmbedded(out string dir)
    {
        dir = "";

        var entry = Assembly.GetEntryAssembly();
        using Stream? source = entry?.GetManifestResourceStream(AppResourceName);
        if (source is null)
            return false;

        string root = StagingRoot;

        try
        {
            Directory.CreateDirectory(root);
            string target = Path.Combine(root, AppExeName);

            // Unpack once per payload SIZE. The size changes whenever the app
            // does, so a stale percentage of the old exe can never be mistaken
            // for the new one, and an unchanged payload is not rewritten.
            long size = source.Length;
            var existing = File.Exists(target) ? new FileInfo(target) : null;
            if (existing is not null && existing.Length == size)
            {
                // Already unpacked (this machine installed or verified Zox
                // before). Still "using the extracted app" — the flag says
                // what was USED, not what was written, or a second run leaves
                // the staging copy behind forever.
                _usedExtractedApp = true;
                dir = root;
                return true;
            }

            string staging = target + ".new";
            using (var file = new FileStream(staging, FileMode.Create,
                       FileAccess.Write, FileShare.None))
            {
                source.CopyTo(file);
            }

            if (File.Exists(target))
                File.Delete(target);
            File.Move(staging, target);

            dir = root;
            _usedExtractedApp = true;
            return true;
        }
        catch (Exception ex)
        {
            App.LogLine("payload: unpack failed - " + ex.Message);
            return false;
        }
    }

    /// <summary>The staging folder for the embedded app copy.</summary>
    private static string StagingRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Zox-Setup");

    /// <summary>
    /// Drop the unpacked app copy once it has been installed. The 7 MB
    /// duplicate is not a parting gift to leave in %LOCALAPPDATA% forever.
    /// </summary>
    public static void CleanExtractedApp()
    {
        if (!_usedExtractedApp)
            return;

        try
        {
            string root = StagingRoot;
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
            _resolvedDir = null;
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

        // Sidecar first, so a mismatched embedded copy can be overridden by
        // dropping the right DLL beside the exe.
        string sidecar = Path.Combine(BaseDirectory, simple + ".dll");
        if (File.Exists(sidecar))
            return Assembly.LoadFrom(sidecar);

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
