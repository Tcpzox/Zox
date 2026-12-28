using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Zox.Setup;

/// <summary>
/// .NET Desktop Runtime detection, and the address of Microsoft's official
/// download page.
///
/// THE INSTALLER ONLY DETECTS; IT DOES NOT DOWNLOAD OR RUN ANOTHER EXE.
/// An earlier build fetched Microsoft's runtime installer with WebClient and
/// ran it /quiet. Even though the URL was Microsoft's, an unsigned installer
/// that downloads an executable and runs it silently is the download-and-execute
/// shape antivirus heuristics flag, so that path is gone. The missing-runtime
/// screen opens this page in the browser and Recheck probes again afterwards.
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
/// </summary>
internal static class Runtime
{
    private const string DownloadUrl =
        "https://dotnet.microsoft.com/en-us/download/dotnet/8.0";

    public static string DownloadPage => DownloadUrl;

    public static bool IsDotNetDesktop80Installed()
    {
        if (RegistrySaysInstalled())
            return true;

        return ListRuntimesSaysInstalled();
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
