using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using Wpf.Ui.Controls;
// No System.Windows.MessageBox aliases here on purpose: this installer does
// not use a default dialog anywhere. Questions and failures are answered by
// the Sheet grid in MainWindow.xaml, in the same ink ladder as the window
// behind it, which is also why `using Wpf.Ui.Controls` no longer has to be
// disambiguated.

namespace Zox.Setup;

/// <summary>
/// Zox Setup. Two jobs, one window:
///
///   INSTALL   — copy the Zox.exe shipped next to this installer
///               (Zox-Setup.zip) into %LOCALAPPDATA%\Zox\app, copy this
///               installer's own files into %LOCALAPPDATA%\Zox\app\setup,
///               lay down Start Menu + Desktop shortcuts and an
///               Add/Remove-Programs entry pointing at that installed copy
///               (so deleting the extracted zip folder cannot break
///               uninstall), and make sure the .NET 8 Desktop Runtime is
///               present (open the official download page when it is not).
///               No network code, no embedded payload, no downloaded exe.
///   UNINSTALL — remove the program files, the shortcuts and the ARP entry,
///               then ask: delete EVERYTHING (settings, flags, logs) or keep
///               them for a future install. (Keep is the default — a
///               launcher's flags.json is user work, not cache.) When this
///               process is the installed copy inside app\setup, a detached
///               cmd removes the rest of the folder after the window closes,
///               because a running exe cannot delete itself.
///
/// Everything is %LOCALAPPDATA%\Zox, so the whole flow works without admin
/// and matches where the app itself already reads and writes.
/// </summary>
public partial class MainWindow : FluentWindow
{
    // Where Zox lives, and the values the ARP entry carries. The exe name is
    // Zox.exe because release.ps1 names the payload that.
    //
    // The app subfolder is LOAD-BEARING: Zox's own data root is
    // %LOCALAPPDATA%\Zox (AppPaths.Root — settings.json, flags.json, presets,
    // logs all sit directly in it). Installing the exe into that same folder
    // would make "keep my settings" mean "delete around the user's data" —
    // file-by-file triage that gets somebody's flags.json eventually. With the
    // exe in app\, uninstalling the program is deleting ONE subtree, and the
    // data root either survives whole or goes whole. Never a mix.
    private const string InstallExeName = "Zox.exe";
    private static readonly string ZoxRoot =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zox");
    private static readonly string InstallDir = Path.Combine(ZoxRoot, "app");
    private static readonly string StartMenuDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Microsoft", "Windows", "Start Menu", "Programs", "Zox");
    private static readonly string DesktopShortcut = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Zox.lnk");
    private const string UninstallKeyPath =
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Zox";

    private enum Mode { Install, Uninstall }
    private Mode _mode = Mode.Install;

    // The in-window sheet's buttons. Actions rather than events, so the one
    // sheet can be an uninstall question, a crash report, or anything else
    // that needs asking, without a dialog class per question.
    private Action? _sheetPrimary;
    private Action? _sheetSecondary;
    private Action? _sheetGhost;

    // Set by DoUninstall when this process is running from inside InstallDir
    // (the installed copy of Zox-Setup.exe in <install>\setup). The running
    // exe and its DLLs stay locked until the process exits, so the folder is
    // removed by a detached cmd after the window closes.
    private string? _pendingRemoval;

    public MainWindow()
    {
        InitializeComponent();
        Closed += (_, _) => SchedulePendingRemoval();
    }

    // ------------------------------------------------------------ lifecycle

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Title = "Zox Setup";

        // `Zox Setup /uninstall` (or uninstall.exe style "/x") enters uninstall
        // mode: this same window becomes the uninstaller, which is why there is
        // no second app to keep in step with this one.
        var args = Environment.GetCommandLineArgs().Skip(1)
            .Select(a => a.TrimStart('/', '-').ToLowerInvariant()).ToList();
        if (args.Contains("uninstall") || args.Contains("x"))
        {
            _mode = Mode.Uninstall;
        }
        else if (IsInstalled)
        {
            // Already installed? Offer removal first — reinstalling over an
            // existing install is still one click away as the secondary link.
            //
            // The test is the app (or its Add/Remove Programs entry), NOT the
            // data root: a first install creates the data folder before the
            // app is laid down, and "the folder exists" would then read a
            // first install as "already installed".
            _mode = Mode.Uninstall;
        }

        Render();
    }

    // ------------------------------------------------------------- rendering

    private void Render()
    {
        // Normalise the big button's handlers. Each step swaps them
        // ad-hoc (install → "Launch", uninstall → "Close"), and without
        // this reset a finished uninstall left the Close handler attached
        // to a button that RenderInstall then renamed to "Install Zox" —
        // clicking Install closed the installer instead. Render() is the
        // one funnel every mode change goes through, so it is where the
        // button goes back to "run this step".
        ActionButton.Click -= OnAction;
        ActionButton.Click -= OnLaunchZox;
        ActionButton.Click -= OnCloseSetup;
        ActionButton.Click += OnAction;

        if (_mode == Mode.Install)
            RenderInstall();
        else
            RenderUninstall();
    }

    private void OnCloseSetup(object sender, RoutedEventArgs e) => Close();

    private void RenderInstall()
    {
        UninstallLink.Visibility = Visibility.Collapsed;

        if (Runtime.IsDotNetDesktop80Installed())
        {
            RuntimeIcon.Symbol = Wpf.Ui.Controls.SymbolRegular.ShieldCheckmark20;
            RuntimeTitle.Text = ".NET Desktop Runtime";
            RuntimeDesc.Text =
                ".NET Desktop Runtime 8 or newer is installed. Zox is ready to install.";
            RuntimeProgress.Visibility = Visibility.Collapsed;
            RuntimeButtonRow.Visibility = Visibility.Collapsed;

            StepTitle.Text = "Install Zox";
            StepDetail.Text = "A launcher and FastFlag manager for Roblox.";
            ActionButton.Content = "Install Zox";
            ActionButton.Visibility = Visibility.Visible;
            StatusText.Text = $"Installs to {InstallDir}. No administrator rights needed.";
        }
        else
        {
            RuntimeIcon.Symbol = Wpf.Ui.Controls.SymbolRegular.Warning20;
            RuntimeTitle.Text = ".NET Desktop Runtime is missing";
            RuntimeDesc.Text =
                "Zox needs the free .NET Desktop Runtime (x64, version 8 or newer) " +
                "from Microsoft. Get .NET 8 opens the official download page in " +
                "your browser. After it installs, press Recheck. Or use the " +
                "Standalone build, which needs no runtime at all.";
            RuntimeProgress.Visibility = Visibility.Collapsed;
            RuntimeButtonRow.Visibility = Visibility.Visible;
            RuntimeButton.Content = "Get .NET 8";
            RuntimeSkip.Content = "Recheck";

            // The primary action is the runtime fix until it is resolved: the
            // install cannot succeed without it, so offering Install as the
            // big button would just move the failure to after the copy.
            ActionButton.Content = "Install anyway";
            ActionButton.Visibility = Visibility.Visible;
            StepTitle.Text = "One thing is missing";
            StepDetail.Text = "Zox needs the .NET 8 Desktop Runtime before it can run.";
            StatusText.Text = "The runtime is free, straight from Microsoft (dotnet.microsoft.com).";
        }
    }

    private void RenderUninstall()
    {
        RuntimeButtonRow.Visibility = Visibility.Collapsed;
        RuntimeProgress.Visibility = Visibility.Collapsed;
        UninstallLink.Visibility = Visibility.Visible;
        UninstallLink.Content = "Reinstall / update instead";
        ActionButton.Visibility = Visibility.Visible;
        ActionButton.Content = "Uninstall Zox";
        ActionButton.IsEnabled = true;

        RuntimeIcon.Symbol = Wpf.Ui.Controls.SymbolRegular.Delete20;
        RuntimeTitle.Text = "Zox is installed";
        RuntimeDesc.Text =
            "Uninstalling removes the program, shortcuts and the entry in " +
            "Add/Remove Programs. Your flags and settings can be kept for next time.";
        StepTitle.Text = "Uninstall Zox";
        StepDetail.Text = "Keep your flags, or remove everything.";

        // An honest status line beats a fake "not installed": if the folder
        // exists the uninstaller still has work to do (orphaned data, ARP key).
        StatusText.Text = File.Exists(Path.Combine(InstallDir, InstallExeName))
            ? $"Found: {InstallDir}"
            : Directory.Exists(ZoxRoot)
                ? $"No app found, but data remains at {ZoxRoot}."
                : "No installation found.";
    }

    // ------------------------------------------------------------- actions

    private void OnAction(object sender, RoutedEventArgs e)
    {
        if (_mode == Mode.Install)
            _ = RunInstallAsync();
        else
            RunUninstall();
    }

    private void OnUninstallLink(object sender, RoutedEventArgs e)
    {
        _mode = Mode.Install;
        Render();
    }

    /// <summary>
    /// Open Microsoft's official .NET 8 Desktop Runtime page in the user's
    /// browser and let Recheck pick the install up afterwards.
    ///
    /// The installer used to download Microsoft's runtime exe and run it
    /// /quiet. That is a download-and-execute sequence coming from an unsigned
    /// installer, which is exactly the behaviour antivirus heuristics flag -
    /// so the download and the silent run are gone. The browser the user
    /// already trusts does the download.
    /// </summary>
    private void OnRuntimeButton(object sender, RoutedEventArgs e)
    {
        App.LogLine("runtime: opening the official download page");
        StatusText.Text = "Opening the official .NET 8 download page in your browser. Press Recheck after it installs.";
        OpenDownloadPage();
    }

    private void OpenDownloadPage()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Runtime.DownloadPage)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Could not open the browser: {ex.Message}";
        }
    }

    private void OnRuntimeSkip(object sender, RoutedEventArgs e)
    {
        // The ghost button is Recheck during a missing-runtime install step.
        if (Runtime.IsDotNetDesktop80Installed())
        {
            _mode = Mode.Install;
            Render();
            StatusText.Text = "Runtime found. Ready to install.";
        }
        else
        {
            StatusText.Text = "Still missing. Install the runtime, then Recheck.";
        }
    }

    // ------------------------------------------------------------- install

    private sealed class InstallOutcome
    {
        public bool Installed;
        public string Status = "";
        public int Copied;
        public string Version = "?";
    }

    private async Task RunInstallAsync()
    {
        ActionButton.IsEnabled = false;
        RuntimeProgress.Visibility = Visibility.Visible;
        StatusText.Text = "Installing Zox…";

        try
        {
            InstallOutcome outcome = await Task.Run(InstallCore);
            ApplyInstallOutcome(outcome);
        }
        finally
        {
            ActionButton.IsEnabled = true;
            RuntimeProgress.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>
    /// The install itself: copy the Zox.exe that ships beside this installer
    /// (Zox-Setup.zip, or a dev build's payload folder) into the install
    /// folder. Runs on a worker thread for the window; SelfInstall calls it
    /// directly. No network access, no embedded payload - the app is already
    /// on disk next to Zox-Setup.exe.
    /// </summary>
    private InstallOutcome InstallCore()
    {
        try
        {
            string? sidecarDir = Payload.SidecarDir();
            if (sidecarDir is null)
            {
                App.LogLine("install: " + Payload.MissingAppMessage);
                return new InstallOutcome
                {
                    Installed = false,
                    Status = "Install failed: " + Payload.MissingAppMessage,
                };
            }

            // Copy the sidecar app straight into the folder it is installed to.
            // Nothing is unpacked to a temporary folder and run from there.
            // Also copy this installer into <install>\setup, so uninstall and
            // repair keep working after the extracted zip folder is deleted.
            bool appCopied = Payload.CopyApp(sidecarDir, InstallDir);
            int copied = (appCopied ? 1 : 0) + Payload.CopyInstaller(InstallDir);

            WriteShortcuts();
            WriteUninstallKey();

            string version = File.Exists(Path.Combine(InstallDir, InstallExeName))
                ? (FileVersionInfo.GetVersionInfo(Path.Combine(InstallDir, InstallExeName)).FileVersion ?? "?")
                : "?";

            App.LogLine("install: copied " + copied + " file(s) from " + sidecarDir + " to " +
                        InstallDir + " (version " + version + ")");

            return new InstallOutcome
            {
                Installed = true,
                Copied = copied,
                Version = version,
                Status = copied > 0
                    ? $"Installed {copied} files (version {version}). Zox is in your Start Menu."
                    : $"Zox {version} is already installed. Shortcuts refreshed.",
            };
        }
        catch (Exception ex)
        {
            App.LogLine("install: FAILED - " + ex);
            return new InstallOutcome
            {
                Installed = false,
                Status = $"Install failed: {ex.Message}",
            };
        }
    }

    private void ApplyInstallOutcome(InstallOutcome outcome)
    {
        StatusText.Text = outcome.Status;
        if (!outcome.Installed)
            return;

        StepTitle.Text = "Installed";
        StepDetail.Text = "Zox is in your Start Menu and on your Desktop.";
        ActionButton.Content = "Launch Zox";
        ActionButton.Click -= OnAction;
        ActionButton.Click -= OnLaunchZox;
        ActionButton.Click += OnLaunchZox;
    }

    private void OnLaunchZox(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Path.Combine(InstallDir, InstallExeName))
            {
                UseShellExecute = true,
                WorkingDirectory = InstallDir,
            });
            Close();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Could not start Zox: {ex.Message}";
        }
    }

    /// <summary>
    /// Installed means the app is there — or that an Add/Remove Programs entry
    /// says it was. Deliberately not "%LOCALAPPDATA%\Zox exists": a leftover
    /// data folder is not an install and must not turn the first run into an
    /// uninstall screen.
    /// </summary>
    private static bool IsInstalled =>
        File.Exists(Path.Combine(InstallDir, InstallExeName)) || UninstallKeyExists();

    private static bool UninstallKeyExists()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallKeyPath);
            return key is not null;
        }
        catch (Exception)
        {
            return false;   // unreadable hive is not evidence of an install
        }
    }

    /// <summary>
    /// Where the installed uninstaller lives. Shortcuts and the Add/Remove
    /// Programs entry point at this copy, not at wherever Zox-Setup.zip was
    /// extracted to: deleting the extracted folder used to leave an uninstall
    /// entry that pointed at nothing.
    /// </summary>
    private static string UninstallerPath()
    {
        string installed = Payload.InstalledSetupExe(InstallDir);
        return File.Exists(installed) ? installed : Payload.ExecutablePath;
    }

    private void WriteShortcuts()
    {
        Directory.CreateDirectory(StartMenuDir);

        string target = Path.Combine(InstallDir, InstallExeName);
        WriteShortcut(Path.Combine(StartMenuDir, "Zox.lnk"), target);
        WriteShortcut(DesktopShortcut, target);
        WriteShortcut(Path.Combine(StartMenuDir, "Uninstall Zox.lnk"),
            UninstallerPath(), "/uninstall");
    }

    /// <summary>
    /// Write a .lnk via the shell COM object. Late-bound on purpose: the
    /// alternative is referencing Windows Script Host Object Model, and
    /// IWshRuntimeLibrary adds an interop assembly for six lines of work.
    /// </summary>
    private static void WriteShortcut(string path, string target, string? arguments = null)
    {
        // `dynamic`, not `object`: the whole point is late binding, and an
        // object-typed receiver makes `shell.CreateShortcut(...)` a compile
        // error (CS1061) because there is no such member on System.Object.
        dynamic shell = Activator.CreateInstance(
            Type.GetTypeFromProgID("WScript.Shell")!)!;
        try
        {
            dynamic link = shell.CreateShortcut(path);
            link.TargetPath = target;
            if (!string.IsNullOrEmpty(arguments))
                link.Arguments = arguments;
            link.WorkingDirectory = Path.GetDirectoryName(target)!;
            link.IconLocation = target + ",0";
            link.Save();
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
    }

    private void WriteUninstallKey()
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKeyPath);
        string uninstaller = UninstallerPath();

        key.SetValue("DisplayName", "Zox");
        key.SetValue("DisplayVersion", File.Exists(Path.Combine(InstallDir, InstallExeName))
            ? FileVersionInfo.GetVersionInfo(Path.Combine(InstallDir, InstallExeName)).ProductVersion ?? "0.1.1"
            : "0.1.1");
        key.SetValue("Publisher", "Zox");
        key.SetValue("InstallLocation", InstallDir);
        key.SetValue("DisplayIcon", Path.Combine(InstallDir, InstallExeName));
        key.SetValue("UninstallString", $"\"{uninstaller}\" /uninstall");
        key.SetValue("QuietUninstallString", $"\"{uninstaller}\" /uninstall");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    // ----------------------------------------------------------- uninstall

    /// <summary>
    /// Ask the one question an uninstaller has, in-window.
    ///
    /// This was a stock Windows MessageBox — grey system chrome over a black
    /// Fluent window — and it was the single most "default" thing in the app.
    /// The question and both answers now use the same card, pill and ink as
    /// the rest of the flow, and the destructive answer is the quiet one.
    /// </summary>
    private void RunUninstall()
    {
        ShowSheet(
            "Uninstall Zox",
            "Your flags, presets and settings can stay for a future install. " +
            "The program, its shortcuts and the Add/Remove Programs entry are " +
            "removed either way.",
            primary: "Keep my flags and settings",
            onPrimary: () => DoUninstall(keepData: true),
            secondary: "Delete everything as well",
            onSecondary: () => DoUninstall(keepData: false),
            ghost: "Cancel");
    }

    /// <summary>True when this process is the installed copy under InstallDir.</summary>
    private static bool RunningFromInstallDir()
    {
        try
        {
            string exe = Path.GetFullPath(Payload.ExecutablePath);
            string dir = Path.GetFullPath(InstallDir)
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return exe.StartsWith(dir, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Remove _pendingRemoval once this process has exited and let go of its
    /// own exe/DLLs. Called from the window's Closed handler, or right away
    /// for headless --uninstall (that process exits immediately afterwards).
    /// A detached cmd waits two seconds, deletes the tree quietly, and exits.
    /// </summary>
    private void SchedulePendingRemoval()
    {
        string? path = _pendingRemoval;
        _pendingRemoval = null;
        if (path is null || !Directory.Exists(path))
            return;

        try
        {
            string script = $"ping -n 3 127.0.0.1 >nul & rd /s /q \"{path}\"";
            Process.Start(new ProcessStartInfo("cmd.exe", "/d /s /c \"" + script + "\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            App.LogLine("uninstall: scheduled removal of " + path + " after exit");
        }
        catch (Exception ex)
        {
            App.LogLine("uninstall: could not schedule removal of " + path + " - " + ex.Message);
        }
    }

    /// <summary>The uninstall itself, after the sheet has an answer.</summary>
    private void DoUninstall(bool keepData)
    {
        ActionButton.IsEnabled = false;
        RuntimeProgress.Visibility = Visibility.Visible;

        try
        {
            bool fromInstall = RunningFromInstallDir();
            int removed = 0;
            if (Directory.Exists(InstallDir))
            {
                foreach (var file in Directory.EnumerateFiles(InstallDir, "*", SearchOption.AllDirectories))
                {
                    try { File.Delete(file); removed++; }
                    catch (IOException) { /* locked file: reported below */ }
                    catch (UnauthorizedAccessException) { }
                }

                // Try the directories too, but a non-empty folder is not fatal:
                // if Zox.exe is still running something is holding it open.
                TryDeleteTree(InstallDir);
            }

            try { if (File.Exists(DesktopShortcut)) File.Delete(DesktopShortcut); } catch { }
            try { if (Directory.Exists(StartMenuDir)) Directory.Delete(StartMenuDir, recursive: true); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKeyPath); } catch { }

            if (!keepData)
            {
                if (fromInstall)
                {
                    // Running from <install>\setup: the app folder cannot go
                    // until this process exits. Delete every other data-root
                    // entry now; the delayed removal takes what is left.
                    try
                    {
                        foreach (string entry in Directory.EnumerateFileSystemEntries(ZoxRoot))
                        {
                            if (string.Equals(Path.GetFullPath(entry),
                                    Path.GetFullPath(InstallDir),
                                    StringComparison.OrdinalIgnoreCase))
                                continue;
                            try
                            {
                                if (Directory.Exists(entry))
                                    Directory.Delete(entry, recursive: true);
                                else
                                    File.Delete(entry);
                            }
                            catch (IOException) { }
                            catch (UnauthorizedAccessException) { }
                        }
                    }
                    catch (Exception) { }
                }
                else
                {
                    // The whole data root: settings, flags, presets, logs and the
                    // app folder beside them. If Zox is still running the delete
                    // partially fails — say so instead of pretending.
                    try { if (Directory.Exists(ZoxRoot)) Directory.Delete(ZoxRoot, recursive: true); }
                    catch (IOException)
                    {
                        StatusText.Text = "Some files are still open — close Zox and run the uninstaller again for a full wipe.";
                    }
                }
            }

            if (fromInstall)
            {
                // The running exe and Wpf.Ui.dll are locked until close.
                _pendingRemoval = keepData ? InstallDir : ZoxRoot;
            }

            StepTitle.Text = "Uninstalled";
            StepDetail.Text = keepData
                ? "Zox was removed. Your flags and settings were kept."
                : "Zox and its data were removed.";

            // The card behind the finished screen still described the
            // INSTALL we started from ("Zox is installed / Uninstalling
            // removes…"). Say what actually happened instead.
            RuntimeIcon.Symbol = Wpf.Ui.Controls.SymbolRegular.Checkmark20;
            RuntimeTitle.Text = "Zox was removed";
            RuntimeDesc.Text = keepData
                ? "The program, shortcuts and the Add/Remove Programs entry are " +
                  "gone. Your flags and settings were kept for a future install."
                : "The program, shortcuts, the Add/Remove Programs entry and all " +
                  "of its data were removed.";

            ActionButton.Content = "Close";
            ActionButton.Click -= OnAction;
            ActionButton.Click -= OnCloseSetup;
            ActionButton.Click += OnCloseSetup;
            StatusText.Text = $"Removed {removed} files.";

            App.LogLine("uninstall: removed " + removed + " files, keepData=" + keepData);
        }
        finally
        {
            // The button was disabled for the run and NEVER re-enabled — the
            // finished screen's Close button was dead (and looked dead: dim).
            ActionButton.IsEnabled = true;
            RuntimeProgress.Visibility = Visibility.Collapsed;
        }
    }

    // --------------------------------------------------------- the sheet

    /// <summary>Ask something in-window. One sheet, any question: the buttons
    /// carry the answers and each can be left out.</summary>
    private void ShowSheet(string title, string body,
        string? primary, Action? onPrimary,
        string? secondary = null, Action? onSecondary = null,
        string? ghost = null, Action? onGhost = null)
    {
        SheetTitle.Text = title;
        SheetBody.Text = body;

        // A labelled button with no action is "dismiss": Cancel and Close are
        // the same answer, and neither should need its own method to say it.
        SetSheetButton(SheetPrimary, primary, ref _sheetPrimary, onPrimary ?? HideSheet);
        SetSheetButton(SheetSecondary, secondary, ref _sheetSecondary, onSecondary ?? HideSheet);
        SetSheetButton(SheetGhost, ghost, ref _sheetGhost, onGhost ?? HideSheet);

        Sheet.Visibility = Visibility.Visible;
        SheetPrimary.Focus();
    }

    private void HideSheet()
    {
        Sheet.Visibility = Visibility.Collapsed;
        _sheetPrimary = null;
        _sheetSecondary = null;
        _sheetGhost = null;
    }

    private static void SetSheetButton(Button button, string? label,
        ref Action? slot, Action? action)
    {
        slot = action;

        if (string.IsNullOrEmpty(label) || action is null)
        {
            button.Visibility = Visibility.Collapsed;
            return;
        }

        button.Content = label;
        button.Visibility = Visibility.Visible;
    }

    private void OnSheetPrimary(object sender, RoutedEventArgs e) => RunSheetAction(_sheetPrimary);

    private void OnSheetSecondary(object sender, RoutedEventArgs e) => RunSheetAction(_sheetSecondary);

    private void OnSheetGhost(object sender, RoutedEventArgs e) => RunSheetAction(_sheetGhost);

    private void RunSheetAction(Action? action)
    {
        // Close first: an answer that opens another sheet must not be hidden
        // by the one it came from. (The crash sheet's answer is Close, and
        // Close while a sheet is up is exactly this case.)
        HideSheet();
        action?.Invoke();
    }

    /// <summary>
    /// Say that something broke, inside the window. Called by the host's
    /// unhandled-exception handler — the installer never pops a MessageBox,
    /// and an installer that vanishes mid-run without saying why is worse
    /// than one that never started.
    /// </summary>
    public void ShowFailure(Exception exception)
    {
        try
        {
            ShowSheet(
                "Zox Setup hit a problem",
                $"{exception.GetType().Name}: {exception.Message}\n\n" +
                "The full detail was written to setup.log next to Zox-Setup.exe.",
                primary: "Close", onPrimary: Close);
        }
        catch (Exception)
        {
            // Nothing left to say it with. The log is the record.
        }
    }

    private static void TryDeleteTree(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch { /* best effort; individual failures already counted */ }
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    // ------------------------------------------------------------- selftest

    /// <summary>
    /// Install without showing the window — `Zox-Setup.exe --install`.
    ///
    /// Calls the SAME <see cref="RunInstall"/> the button calls, so a headless
    /// run cannot drift from a click. The returned line is what the window's
    /// own status line says, which is what makes it worth asserting on: an
    /// installer that reports "Installed 1 files (version 0.1.0)" has really
    /// copied the app, and one that reports the missing-payload sentence has
    /// not.
    /// </summary>
    public string SelfInstall()
    {
        try
        {
            _mode = Mode.Install;
            Render();
            ApplyInstallOutcome(InstallCore());
            return $"{StepTitle.Text} — {StatusText.Text}";
        }
        catch (Exception ex)
        {
            App.LogLine("headless install: FAILED - " + ex);
            return $"FAILED — {ex.GetType().Name}: {ex.Message}";
        }
    }

    /// <summary>
    /// Uninstall without showing the window — `Zox-Setup.exe --uninstall`.
    /// Answers the sheet's question with <paramref name="keepData"/>, which is
    /// the same choice the primary button makes.
    /// </summary>
    public string SelfUninstall(bool keepData)
    {
        try
        {
            _mode = Mode.Uninstall;
            Render();
            DoUninstall(keepData);
            // Headless mode exits right after the result file is written, so
            // schedule the cleanup now instead of waiting for a window Closed
            // event that an unshown window never raises.
            SchedulePendingRemoval();
            return $"{StepTitle.Text} — {StatusText.Text}";
        }
        catch (Exception ex)
        {
            App.LogLine("headless uninstall: FAILED - " + ex);
            return $"FAILED — {ex.GetType().Name}: {ex.Message}";
        }
    }

    /// <summary>
    /// Off-screen verification for `Zox.Setup --selftest` (App.OnStartup
    /// calls this instead of showing the window). Exercises the runtime
    /// probe and BOTH render paths and reports what a human would read off
    /// the screen, so the shipped exe can be checked on any machine without
    /// clicking through it.
    /// </summary>
    public string SelfTest()
    {
        var lines = new List<string>
        {
            "app source    : " + (Payload.SidecarDir() is { } p
                ? Path.Combine(p, InstallExeName)
                : "MISSING - " + Payload.MissingAppMessage),
            "runtime helper: opens the .NET 8 download page (no download/run)",
            ".NET desktop   : " + (Runtime.IsDotNetDesktop80Installed()
                ? "present (8 or newer)"
                : "MISSING"),
            "installed now : " + (IsInstalled ? "yes" : "no"),
            "uninstaller   : " + (File.Exists(Payload.InstalledSetupExe(InstallDir))
                ? Payload.InstalledSetupExe(InstallDir)
                : "not installed yet (install copies it to " +
                  Payload.InstalledSetupDir(InstallDir) + ")"),
        };

        try
        {
            _mode = Mode.Install;
            Render();
            lines.Add("install render : " +
                $"title='{StepTitle.Text}' action='{ActionButton.Content}' " +
                $"runtime-row={(RuntimeButtonRow.Visibility == Visibility.Visible ? "shown" : "hidden")}");

            _mode = Mode.Uninstall;
            Render();
            lines.Add("uninstall render: " +
                $"title='{StepTitle.Text}' action='{ActionButton.Content}' " +
                $"link={(UninstallLink.Visibility == Visibility.Visible ? "shown" : "hidden")}");

            // The uninstall question is the in-window sheet now. Prove it has
            // words and three answers without ever showing a window: a XAML
            // name that does not exist, or a handler that does, would
            // otherwise only surface on a machine that uninstalls.
            RunUninstall();
            lines.Add("uninstall sheet: " +
                $"visible={(Sheet.Visibility == Visibility.Visible ? "yes" : "no")} " +
                $"primary='{SheetPrimary.Content}' " +
                $"secondary='{SheetSecondary.Content}' " +
                $"ghost='{SheetGhost.Content}'");
            HideSheet();

            lines.Add("RESULT: PASS");
        }
        catch (Exception ex)
        {
            lines.Add("RESULT: FAIL - " + ex.GetType().Name + ": " + ex.Message);
        }

        return string.Join(Environment.NewLine, lines);
    }
}
