using System.Diagnostics;
using System.IO;
using System.Net;
using Microsoft.Win32;

namespace Zox.Setup;

/// <summary>
/// .NET Desktop Runtime detection, and the install of it.
///
/// Two probes, either one suffices:
///
/// 1. REGISTRY — any 8.0+ entry under
///    HKLM\SOFTWARE\dotnet\Setup\InstalledVersions\x64. This is the key the
///    official dotnet-installer writes; it is instant and works for both the
///    Runtime and the SDK.
///
/// 2. `dotnet --list-runtimes` — parses "Microsoft.WindowsDesktop.App 8." and
///    up. Catches runtime-lays (zip installs, user-local installs that the
///    machine-wide registry key does not reflect) and is what `dotnet
///    doctor`-style tooling trusts. Costs a process spawn, so it only runs
///    when the registry check says NO — a false negative would otherwise gate
///    the whole install on a missing probe, and a false positive here is still
///    safe (the app itself fails loudly if the runtime really is absent).
///
/// 8 OR NEWER, not 8 exactly: Zox.App is published with RollForward=
/// LatestMajor, so .NET 9 or 10 runs it happily. Telling somebody with .NET 10
/// that the runtime is "missing" would be a lie with a download button.
///
/// A framework-dependent Zox.exe cannot start without this runtime, which is
/// why the check exists as its own class instead of a line in the window — and
/// why the window can now install it instead of pointing at a web page.
/// </summary>
internal static class Runtime
{
    private const string DownloadUrl =
        "https://dotnet.microsoft.com/en-us/download/dotnet/8.0";

    /// <summary>
    /// Microsoft's own short link to the current 8.0.x Desktop Runtime web
    /// installer. Verified live: it 301s to
    /// builds.dotnet.microsoft.com/dotnet/WindowsDesktop/8.0.31/windowsdesktop-runtime-8.0.31-win-x64.exe
    /// so a patch release never has to be hardcoded here.
    /// </summary>
    private const string WebInstallerUrl =
        "https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe";

    public static string DownloadPage => DownloadUrl;

    public static bool IsDotNetDesktop80Installed()
    {
        if (RegistrySaysInstalled())
            return true;

        return ListRuntimesSaysInstalled();
    }

    /// <summary>
    /// Download Microsoft's installer and run it, so a machine with no .NET 8
    /// is one click away from being able to run Zox instead of one browser
    /// tab, one download and one "come back here" away.
    ///
    /// Returns (ok, message). Never throws: every failure has words the window
    /// can show, and the caller falls back to the download page.
    /// </summary>
    public static (bool Ok, string Message) InstallDesktopRuntime(
        Action<int>? percent = null)
    {
        string file = Path.Combine(Path.GetTempPath(),
            "zox-dotnet8-desktop-runtime.exe");

        try
        {
            var report = percent;
            using var client = new WebClient();
            client.Headers["User-Agent"] = "Zox Setup";
            if (report is not null)
            {
                client.DownloadProgressChanged += (_, e) =>
                    report(e.ProgressPercentage);
            }
            client.DownloadFile(WebInstallerUrl, file);
        }
        catch (Exception ex)
        {
            return (false, $"Could not download the runtime ({ex.Message}).");
        }

        try
        {
            var psi = new ProcessStartInfo(file, "/install /quiet /norestart")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            using var process = Process.Start(psi);
            if (process is null)
                return (false, "Windows would not start Microsoft's runtime installer.");

            // /quiet means the installer says nothing, so this is the only
            // progress there is. Five minutes is generous for 59 MB already
            // on disk.
            process.WaitForExit(15 * 60 * 1000);

            if (process.HasExited && process.ExitCode is not (0 or 3010))
                return (false, $"Microsoft's runtime installer exited with code {process.ExitCode}.");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 740)
        {
            // ERROR_ELEVATION_REQUIRED: this installer is not elevated and the
            // runtime installer wants to be. Hand it to the shell so Windows
            // shows its own consent prompt, then watch for the runtime to
            // appear rather than pretending we can wait on it.
            try
            {
                Process.Start(new ProcessStartInfo(file, "/install /quiet /norestart")
                {
                    UseShellExecute = true,
                });
            }
            catch (Exception shellEx)
            {
                return (false, $"The runtime installer needs permission Windows would not grant ({shellEx.Message}).");
            }

            var deadline = DateTime.UtcNow.AddMinutes(10);
            while (DateTime.UtcNow < deadline)
            {
                if (IsDotNetDesktop80Installed())
                    return (true, "The .NET 8 Desktop Runtime is installed.");
                System.Threading.Thread.Sleep(2000);
            }

            return (false, "Timed out waiting for the runtime install to finish.");
        }
        catch (Exception ex)
        {
            return (false, $"Could not run Microsoft's runtime installer ({ex.Message}).");
        }
        finally
        {
            try { File.Delete(file); } catch { /* temp file, best effort */ }
        }

        return IsDotNetDesktop80Installed()
            ? (true, "The .NET 8 Desktop Runtime is installed.")
            : (false, "The runtime installer finished but the runtime is still not detected.");
    }

    private static bool RegistrySaysInstalled()
    {
        // x64 view explicitly: a 32-bit process would land in Wow6432Node and
        // miss the key. The installer is x64, but say it anyway so the check
        // stays correct if that ever changes.
        using var baseKey = RegistryKey.OpenBaseKey(
            RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = baseKey.OpenSubKey(
            @"SOFTWARE\dotnet\Setup\InstalledVersions\x64");
        if (key is null)
            return false;

        // The installer writes one value per installed major ("8.0", "9.0",
        // ...) set to 1, so any of them at or above 8 is a yes.
        foreach (string name in key.GetValueNames())
        {
            if (key.GetValue(name) is not int flag || flag != 1)
                continue;

            if (MajorOf(name) >= 8)
                return true;
        }

        return false;
    }

    /// <summary>Leading number of "8.0" / "9.0.1", or 0 when there is none.</summary>
    private static int MajorOf(string version)
    {
        int dot = version.IndexOf('.');
        string head = dot > 0 ? version.Substring(0, dot) : version;
        return int.TryParse(head, out int major) ? major : 0;
    }

    private static bool ListRuntimesSaysInstalled()
    {
        try
        {
            var psi = new ProcessStartInfo("dotnet", "--list-runtimes")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            };
            using var process = Process.Start(psi);
            if (process is null)
                return false;

            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(10_000);

            // Lines look like:
            //   Microsoft.WindowsDesktop.App 8.0.11 [C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App]
            const string prefix = "Microsoft.WindowsDesktop.App ";

            foreach (string line in output.Split('\n'))
            {
                string trimmed = line.Trim();
                if (!trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                // "8.0.11 [C:\..." — the version is the first token after the
                // runtime name, and the folder path after it is not part of it.
                string rest = trimmed.Substring(prefix.Length);
                int space = rest.IndexOf(' ');
                string version = space > 0 ? rest.Substring(0, space) : rest;

                if (MajorOf(version) >= 8)
                    return true;
            }

            return false;
        }
        catch
        {
            // dotnet not on PATH, spawn refused, timeout — the registry probe
            // already said no, so honour it.
            return false;
        }
    }
}
