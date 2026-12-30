using Microsoft.Win32;

namespace Zox.Core.Deployment;

/// <summary>
/// Makes an extracted version the machine's active Roblox Player: protocol
/// handlers, the Environments block, and the Apps &amp; Features entry.
///
/// The official bootstrapper writes these at the end of an install. Zox used
/// to leave them pointing at whatever version it had just deleted, so
/// roblox.com launch links did nothing and Windows still listed the old
/// (gone) folder — the "Roblox looks not installed" half of the reinstall
/// bug. Injectable so tests never touch the live registry.
/// </summary>
public interface IRobloxRegistration
{
    /// <param name="versionGuid">The version folder name, e.g. version-52ce6b53b208434f.</param>
    /// <param name="versionDirectory">Full path of the extracted version folder.</param>
    void Register(string versionGuid, string versionDirectory);
}

/// <summary>
/// The per-user registration the official Roblox installer produces under
/// HKCU for a %LOCALAPPDATA% install. Values mirror the layout observed on a
/// real install (2026-12-28): roblox-player and roblox both register a
/// command/version/icon, the Environments key carries clientExe/version plus
/// the Capabilities block RegisteredApplications names, and the uninstall
/// key is HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\roblox-player.
/// </summary>
public sealed class WindowsRobloxRegistration : IRobloxRegistration
{
    private static readonly string[] ProtocolNames = ["roblox-player", "roblox"];

    private const string EnvironmentKey =
        @"Software\ROBLOX Corporation\Environments\roblox-player";

    private const string CapabilitiesKey = EnvironmentKey + @"\Capabilities";

    private const string UninstallKey =
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\roblox-player";

    public void Register(string versionGuid, string versionDirectory)
    {
        string clientExe = Path.Combine(versionDirectory, "RobloxPlayerBeta.exe");
        // Roblox's own layout expects the updater/uninstaller beside the
        // client. Zox deliberately does not extract it (see PackageMap), so
        // the path matches where the official installer puts it rather than a
        // file that exists — the launcher only needs the protocol handler to
        // point at the real RobloxPlayerBeta.exe.
        string installerExe = Path.Combine(versionDirectory, "RobloxPlayerInstaller.exe");

        foreach (string protocol in ProtocolNames)
        {
            using (var root = Registry.CurrentUser.CreateSubKey(
                       $@"Software\Classes\{protocol}"))
            {
                root.SetValue(null, "URL: Roblox Protocol");
                root.SetValue("URL Protocol", "");
            }

            using (var command = Registry.CurrentUser.CreateSubKey(
                       $@"Software\Classes\{protocol}\shell\open\command"))
            {
                command.SetValue(null, $"\"{clientExe}\" %1");
                command.SetValue("version", versionGuid);
            }

            using (var icon = Registry.CurrentUser.CreateSubKey(
                       $@"Software\Classes\{protocol}\DefaultIcon"))
            {
                icon.SetValue(null, clientExe);
            }
        }

        using (var environment = Registry.CurrentUser.CreateSubKey(EnvironmentKey))
        {
            environment.SetValue(null, installerExe);
            environment.SetValue("baseHost", "www.roblox.com");
            environment.SetValue("version", versionGuid);
            environment.SetValue("clientExe", clientExe);
        }

        using (var capabilities = Registry.CurrentUser.CreateSubKey(CapabilitiesKey))
        {
            capabilities.SetValue("ApplicationDescription", "Roblox");
            capabilities.SetValue("ApplicationIcon", $"\"{clientExe}\",0",
                RegistryValueKind.ExpandString);
            capabilities.SetValue("ApplicationName", "Roblox Player");
        }

        using (var associations = Registry.CurrentUser.CreateSubKey(
                   CapabilitiesKey + @"\UrlAssociations"))
        {
            foreach (string protocol in ProtocolNames)
                associations.SetValue(protocol, protocol);
        }

        using (var registered = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
        {
            registered.SetValue("roblox-player",
                @"SOFTWARE\ROBLOX Corporation\Environments\roblox-player\Capabilities");
        }

        using (var uninstall = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            uninstall.SetValue("DisplayName", $"Roblox Player for {Environment.UserName}");
            uninstall.SetValue("Publisher", "Roblox Corporation");
            uninstall.SetValue("URLInfoAbout", "http://www.roblox.com");
            uninstall.SetValue("Comments", versionGuid);
            uninstall.SetValue("InstallLocation", versionDirectory);
            uninstall.SetValue("UninstallString", $"\"{installerExe}\" -uninstall",
                RegistryValueKind.ExpandString);
            uninstall.SetValue("DisplayIcon", $"{installerExe},0");
            uninstall.SetValue("InstallDate", DateTime.Now.ToString("yyyy-MM-dd"));
            uninstall.SetValue("NoModify", 1, RegistryValueKind.DWord);
            uninstall.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
    }
}
