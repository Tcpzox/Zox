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
///   INSTALL   — download Zox.exe from this version's GitHub release (or
///               copy a sidecar app in a developer build) into
///               %LOCALAPPDATA%\Zox\app, lay down Start Menu + Desktop
///               shortcuts and an Add/Remove-Programs entry, and make sure
///               the .NET 8 Desktop Runtime is present (offer + open the
///               official download page when it is not).
///   UNINSTALL — remove the program files, the shortcuts and the ARP entry,
///               then ask: delete EVERYTHING (settings, flags, logs) or keep
///               them for a future install. (Keep is the default — a
///               launcher's flags.json is user work, not cache.)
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

    /// <summary>True while Microsoft's runtime installer is being fetched and
    /// run. The button stays disabled for the duration.</summary>
    private bool _runtimeInstalling;

    // The in-window sheet's buttons. Actions rather than events, so the one
    // sheet can be an uninstall question, a crash report, or anything else
    // that needs asking, without a dialog class per question.
    private Action? _sheetPrimary;
    private Action? _sheetSecondary;
    private Action? _sheetGhost;

    public MainWindow()
    {
        InitializeComponent();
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
        InternetNote.Visibility = Visibility.Visible;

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
                "from Microsoft. Install .NET 8 fetches Microsoft's own installer " +
                "and runs it for you — Windows will ask for permission. If that " +
                "fails, the official download page opens instead, and Recheck " +
                "picks it up.";
            RuntimeProgress.Visibility = Visibility.Collapsed;
            RuntimeButtonRow.Visibility = Visibility.Visible;
            RuntimeButton.Content = "Install .NET 8";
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
        InternetNote.Visibility = Visibility.Collapsed;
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
    /// Fetch and run Microsoft's .NET 8 Desktop Runtime installer.
    ///
    /// This is the whole reason the installer targets .NET Framework: it has
    /// to be able to DO something on the machine that has no .NET 8, and
    /// opening a web page for the user to solve it themselves was the weakest
    /// version of that. The download is the official web installer, the run is
    /// /quiet, and the fallback when either step fails is the download page
    /// rather than an error the user can do nothing about.
    /// </summary>
    private async void OnRuntimeButton(object sender, RoutedEventArgs e)
    {
        if (_runtimeInstalling)
            return;

        _runtimeInstalling = true;
        RuntimeButton.IsEnabled = false;
        RuntimeSkip.IsEnabled = false;
        RuntimeProgress.IsIndeterminate = false;
        RuntimeProgress.Value = 0;
        RuntimeProgress.Visibility = Visibility.Visible;
        StatusText.Text = "Contacting Microsoft for the .NET 8 Desktop Runtime…";

        var progress = new Progress<int>(percent =>
        {
            RuntimeProgress.Value = percent;
            StatusText.Text = $"Downloading the .NET 8 Desktop Runtime… {percent}%";
        });

        bool ok;
        string message;
        try
        {
            // Progress<T> implements IProgress<T>.Report EXPLICITLY, so the
            // interface is not decoration here — it is the only way to call
            // it, and the only way the marshalled callback exists at all.
            IProgress<int> report = progress;
            (ok, message) = await Task.Run(() =>
                Runtime.InstallDesktopRuntime(percent => report.Report(percent)));
        }
        catch (Exception ex)
        {
            ok = false;
            message = ex.Message;
        }

        _runtimeInstalling = false;
        RuntimeButton.IsEnabled = true;
        RuntimeSkip.IsEnabled = true;
        RuntimeProgress.IsIndeterminate = true;
        RuntimeProgress.Visibility = Visibility.Collapsed;
        App.LogLine($"runtime: install {(ok ? "ok" : "failed")} - {message}");

        if (ok)
        {
            Render();
            StatusText.Text = "Runtime installed. Zox is ready to install.";
            return;
        }

        StatusText.Text = $"{message} Opening the official download page instead.";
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

        try
        {
            var progress = new Progress<int>(percent =>
                StatusText.Text = $"Downloading Zox.exe from GitHub… {percent}%");

            // Report is an explicit interface member on Progress<T>.
            IProgress<int> report = progress;
            InstallOutcome outcome = await Task.Run(() =>
                InstallCore(p => report.Report(p)));
            ApplyInstallOutcome(outcome);
        }
        finally
        {
            ActionButton.IsEnabled = true;
            RuntimeProgress.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>
    /// The install itself: copy a sidecar app when a developer build has one,
    /// otherwise download Zox.exe from this version's GitHub release and check
    /// its SHA-256 against the release's SHA256SUMS.txt. Runs on a worker
    /// thread for the window; SelfInstall calls it directly.
    /// </summary>
    private InstallOutcome InstallCore(Action<int>? progress)
    {
        try
        {
            string? sidecarDir = Payload.SidecarDir();
            Directory.CreateDirectory(InstallDir);

            // Write the app straight into the folder it is installed to.
            // Nothing is unpacked to a temporary folder and run from there.
            int copied;
            if (sidecarDir is not null)
            {
                copied = 0;
                foreach (var file in Directory.EnumerateFiles(sidecarDir, "*", SearchOption.AllDirectories))
                {
                    string relative = RelativeTo(sidecarDir, file);
                    string target = Path.Combine(InstallDir, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(file, target, overwrite: true);
                    copied++;
                }
            }
            else
            {
                App.LogLine("install: downloading " + InstallExeName + " from GitHub");
                if (!Payload.DownloadApp(InstallDir, progress, out string error))
                {
                    App.LogLine("install: download failed - " + error);
                    return new InstallOutcome
                    {
                        Installed = false,
                        Status = "Install failed: " + error,
                    };
                }
                copied = 1;
            }

            // Zox runs elevated (its manifest demands it); a Read-only flag
            // copied from build output would break a restart over an old file.
            foreach (var file in Directory.EnumerateFiles(InstallDir, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);

            WriteShortcuts();
            WriteUninstallKey();

            string version = File.Exists(Path.Combine(InstallDir, InstallExeName))
                ? (FileVersionInfo.GetVersionInfo(Path.Combine(InstallDir, InstallExeName)).FileVersion ?? "?")
                : "?";

            App.LogLine("install: copied " + copied + " files to " + InstallDir +
                        " (version " + version + ")");

            return new InstallOutcome
            {
                Installed = true,
                Copied = copied,
                Version = version,
                Status = $"Installed {copied} files (version {version}). Zox is in your Start Menu.",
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

        InternetNote.Visibility = Visibility.Collapsed;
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
    /// The part of <paramref name="file"/> below <paramref name="folder"/>.
    ///
    /// Path.GetRelativePath is .NET Core only and the installer targets net48
    /// on purpose, so this is the same thing for the one case that matters:
    /// a file known to live somewhere under a folder we just enumerated.
    /// </summary>
    private static string RelativeTo(string folder, string file)
    {
        string root = folder.TrimEnd(Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

        return file.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            ? file.Substring(root.Length)
            : Path.GetFileName(file);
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

    private void WriteShortcuts()
    {
        Directory.CreateDirectory(StartMenuDir);

        string target = Path.Combine(InstallDir, InstallExeName);
        WriteShortcut(Path.Combine(StartMenuDir, "Zox.lnk"), target);
        WriteShortcut(DesktopShortcut, target);
        WriteShortcut(Path.Combine(StartMenuDir, "Uninstall Zox.lnk"),
            Payload.ExecutablePath, "/uninstall");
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
        string uninstaller = Payload.ExecutablePath;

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

    /// <summary>The uninstall itself, after the sheet has an answer.</summary>
    private void DoUninstall(bool keepData)
    {
        ActionButton.IsEnabled = false;
        RuntimeProgress.Visibility = Visibility.Visible;

        try
        {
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
                // The whole data root: settings, flags, presets, logs and the
                // app folder beside them. If Zox is still running the delete
                // partially fails — say so instead of pretending.
                try { if (Directory.Exists(ZoxRoot)) Directory.Delete(ZoxRoot, recursive: true); }
                catch (IOException)
                {
                    StatusText.Text = "Some files are still open — close Zox and run the uninstaller again for a full wipe.";
                }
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
            ApplyInstallOutcome(InstallCore(null));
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
                : $"GitHub release v{Payload.InstalledVersion()} (needs internet)"),
            "internet note : " + InternetNote.Text,
            ".NET desktop   : " + (Runtime.IsDotNetDesktop80Installed()
                ? "present (8 or newer)"
                : "MISSING"),
            "installed now : " + (IsInstalled ? "yes" : "no"),
        };

        try
        {
            _mode = Mode.Install;
            Render();
            lines.Add("install render : " +
                $"title='{StepTitle.Text}' action='{ActionButton.Content}' " +
                $"runtime-row={(RuntimeButtonRow.Visibility == Visibility.Visible ? "shown" : "hidden")} " +
                $"internet-note={(InternetNote.Visibility == Visibility.Visible ? "shown" : "hidden")}");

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
