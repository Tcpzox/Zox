using System.Diagnostics;
using Microsoft.Win32;

namespace Zox.Core.Tweaks;

/// <summary>Outcome of applying or reverting one tweak.</summary>
/// <param name="Ok">True when the change landed.</param>
/// <param name="Message">What happened, for the page's status line. Never
/// empty — a tweak that says nothing is the worst outcome.</param>
public sealed record TweakResult(bool Ok, string Message)
{
    public static TweakResult Fail(string message) => new(false, message);
}

/// <summary>Whether one tweak is currently on, and what Windows says about it.</summary>
/// <param name="Enabled">The switch position.</param>
/// <param name="Detail">The evidence behind it, shown under the row.</param>
/// <param name="Partial">True when some values match and others do not — a
/// half-applied tweak, which is worse than either state because the switch
/// would otherwise lie.</param>
public sealed record TweakState(bool Enabled, string Detail, bool Partial = false)
{
    public static readonly TweakState Unknown = new(false, "");
}

/// <summary>
/// Turns a tweak's on/off state into an actual change, and reads the current
/// state back so the page's switches start out truthful.
///
/// THE RULE THAT MATTERS: state is read from Windows, never remembered. A
/// tweak you enabled by hand, or that another tool enabled, reads as ON — and
/// switching it OFF restores how Windows ships, which for most of these means
/// DELETING the value rather than writing the number some document calls
/// "the default". Writing a made-up default is how a cleaner leaves a machine
/// in a state it was never in.
///
/// Registry access and process launching are injected, so every path here is
/// unit-testable without touching the machine: the tests pass fakes and assert
/// on what WOULD have happened.
/// </summary>
public sealed class TweakApplier
{
    /// <summary>Reads a registry value; null when it does not exist.</summary>
    public delegate object? ReadValue(bool machineWide, string path, string name);

    /// <summary>Writes a registry value. False on failure.</summary>
    public delegate bool WriteValue(
        bool machineWide, string path, string name, object value, RegistryValueKind kind);

    /// <summary>Deletes a registry value. False on failure.</summary>
    public delegate bool DeleteValue(bool machineWide, string path, string name);

    /// <summary>Runs a command line. Returns the exit code.</summary>
    public delegate int RunCommand(string command);

    /// <summary>Opens a Windows settings page. False on failure.</summary>
    public delegate bool OpenPage(string uri);

    private readonly ReadValue _read;
    private readonly WriteValue _write;
    private readonly DeleteValue _delete;
    private readonly RunCommand _run;
    private readonly OpenPage _open;

    public TweakApplier(
        ReadValue read,
        WriteValue write,
        DeleteValue delete,
        RunCommand run,
        OpenPage? open = null)
    {
        _read = read;
        _write = write;
        _delete = delete;
        _run = run;
        _open = open ?? (_ => false);
    }

    /// <summary>
    /// The real applier. Zox already runs elevated, so HKLM writes need no
    /// extra elevation dance — which is exactly why the one machine-wide tweak
    /// in the set is safe to ship.
    /// </summary>
    public static TweakApplier CreateDefault() => new(
        ReadLive,
        WriteLive,
        DeleteLive,
        RunShell,
        OpenSettingsPage);

    // -------------------------------------------------------------- state

    /// <summary>
    /// Ask Windows whether this tweak is on.
    ///
    /// A tweak with several values can be HALF applied — the first value wrote,
    /// the second failed. That is reported as partial rather than rolled into a
    /// yes or no, because a switch that says "off" for something that is
    /// actually half on is the exact failure this read-back exists to prevent.
    /// </summary>
    public TweakState ReadState(TweakDefinition tweak)
    {
        if (!tweak.IsRegistry)
        {
            return new TweakState(false,
                tweak.OpensPageOnly
                    ? "Windows decides this one — Zox opens the page."
                    : "Done when you do it; there is no on or off.");
        }

        int matching = 0;
        var mismatched = new List<string>();

        try
        {
            foreach (var value in tweak.Values)
            {
                object? current = _read(value.IsMachineWide, value.Path, value.Name);

                if (current is not null && Matches(current, value.On))
                    matching++;
                else
                    mismatched.Add($"{value.Name} is {Describe(current)}");
            }
        }
        catch (Exception ex)
        {
            return new TweakState(false, $"Could not read the registry: {ex.Message}");
        }

        if (matching == tweak.Values.Count)
            return new TweakState(true, DescribeApplied(tweak));

        if (matching > 0)
            return new TweakState(false,
                "Half applied — " + string.Join("; ", mismatched), Partial: true);

        return new TweakState(false, "Off.");
    }

    private static string DescribeApplied(TweakDefinition tweak) =>
        tweak.Values.Count == 1
            ? $"{tweak.Values[0].Path}\\{tweak.Values[0].Name} = {tweak.Values[0].On}"
            : $"{tweak.Values.Count} values set.";

    private static string Describe(object? current) =>
        current is null ? "not set" : current.ToString() ?? "unreadable";

    /// <summary>Compare by text, because the registry hands back int/long/string
    /// depending on how the value was written and "1" must match 1 and "1".</summary>
    private static bool Matches(object current, string expected) =>
        current switch
        {
            int i => i.ToString() == expected,
            long l => l.ToString() == expected,
            string s => s == expected,
            _ => current.ToString() == expected,
        };

    // -------------------------------------------------------------- apply

    /// <summary>
    /// Switch a tweak on or off.
    ///
    /// Turning OFF deletes any value whose undo is null and writes the rest
    /// back. That distinction is the whole point: see the type remarks.
    /// </summary>
    public TweakResult Apply(TweakDefinition tweak, bool enabled)
    {
        if (tweak.OpensPageOnly)
            return OpenSettings(tweak);

        if (tweak.Command.Length > 0)
        {
            // Copy-only commands are declared copy-only at the source: the UI
            // never offers to run them, and the applier refuses even if asked
            // directly. Two layers, because "the button doesn't do it" and
            // "it cannot be made to do it" are different guarantees.
            if (tweak.CopyCommandOnly)
                return TweakResult.Fail(
                    $"This command is copy-only. Open a terminal as administrator " +
                    $"and run it yourself: {tweak.Command}");

            return RunCommandFor(tweak, enabled);
        }

        if (!enabled && !tweak.CanBeTurnedOff)
            return TweakResult.Fail("That one cannot be turned off from here.");

        return ApplyValues(tweak, enabled);
    }

    private TweakResult ApplyValues(TweakDefinition tweak, bool enabled)
    {
        var done = new List<string>();
        var failed = new List<string>();

        foreach (var value in tweak.Values)
        {
            try
            {
                if (enabled)
                {
                    if (_write(value.IsMachineWide, value.Path, value.Name,
                            Coerce(value.On, value.Kind), value.Kind))
                        done.Add(value.Name);
                    else
                        failed.Add(value.Name);
                }
                else if (value.Off is { } off)
                {
                    if (_write(value.IsMachineWide, value.Path, value.Name,
                            Coerce(off, value.Kind), value.Kind))
                        done.Add(value.Name);
                    else
                        failed.Add(value.Name);
                }
                else
                {
                    // No recorded undo: the value only exists because this
                    // tweak put it there, so removing it IS the undo.
                    if (_delete(value.IsMachineWide, value.Path, value.Name))
                        done.Add(value.Name);
                    else
                        failed.Add(value.Name);
                }
            }
            catch (UnauthorizedAccessException)
            {
                failed.Add(value.Name);
            }
        }

        if (failed.Count > 0)
        {
            return TweakResult.Fail(
                $"Windows refused {string.Join(", ", failed)}."
                + (done.Count > 0 ? $" {done.Count} of {tweak.Values.Count} did apply." : ""));
        }

        return new TweakResult(true, enabled
            ? $"{tweak.Title} is on."
            : $"{tweak.Title} is back to how Windows ships it.");
    }

    private TweakResult RunCommandFor(TweakDefinition tweak, bool enabled)
    {
        if (!enabled && string.IsNullOrWhiteSpace(tweak.CommandRevert))
        {
            return TweakResult.Fail(
                $"{tweak.Title} is one-way — there is nothing to put back.");
        }

        string command = enabled ? tweak.Command : tweak.CommandRevert!;
        int exit = _run(command);

        return exit == 0
            ? new TweakResult(true, $"Ran: {command}")
            : TweakResult.Fail($"That command exited with {exit}.");
    }

    private TweakResult OpenSettings(TweakDefinition tweak)
    {
        if (tweak.OpensSettingsPage is not { Length: > 0 } uri)
            return TweakResult.Fail("That tweak has no settings page.");

        return _open(uri)
            ? new TweakResult(true, "Opened Windows Settings.")
            : TweakResult.Fail($"Windows would not open {uri}.");
    }

    /// <summary>Turn the stored string into the type the registry wants.</summary>
    private static object Coerce(string value, RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.DWord => int.TryParse(value, out int i) ? i : 0,
        RegistryValueKind.QWord => long.TryParse(value, out long l) ? l : 0L,
        RegistryValueKind.Binary => Convert.FromBase64String(value),
        _ => value,
    };

    // ------------------------------------------------------------- natives

    private static RegistryKey? Open(bool machineWide, string path, bool writable)
    {
        RegistryKey hive = machineWide ? Registry.LocalMachine : Registry.CurrentUser;
        return hive.OpenSubKey(path, writable);
    }

    private static object? ReadLive(bool machineWide, string path, string name)
    {
        using RegistryKey? key = Open(machineWide, path, writable: false);
        return key?.GetValue(name);
    }

    private static bool WriteLive(
        bool machineWide, string path, string name, object value, RegistryValueKind kind)
    {
        RegistryKey hive = machineWide ? Registry.LocalMachine : Registry.CurrentUser;
        using RegistryKey? key = hive.CreateSubKey(path, writable: true);
        if (key is null)
            return false;

        key.SetValue(name, value, kind);
        return true;
    }

    private static bool DeleteLive(bool machineWide, string path, string name)
    {
        using RegistryKey? key = Open(machineWide, path, writable: true);
        if (key is null)
            return false;

        key.DeleteValue(name, throwOnMissingValue: false);

        // Re-read rather than trusting the call: "was not there" counts as
        // success, because the state we wanted is reached either way.
        return key.GetValue(name) is null;
    }

    private static bool OpenSettingsPage(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Run a command line and wait for it.
    ///
    /// Zox is already elevated, so there is no runas dance: the child inherits
    /// the same token. Both pipes are drained because a command that writes
    /// more than a pipe buffer's worth would otherwise block forever waiting
    /// for a reader.
    /// </summary>
    private static int RunShell(string command)
    {
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", $"/c {command}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            using Process? proc = Process.Start(psi);
            if (proc is null)
                return -1;

            // Drain BOTH pipes concurrently. Reading stdout to completion and
            // only then reading stderr deadlocks the moment the child fills
            // its stderr buffer: it blocks writing while we block reading.
            Task<string> stdout = proc.StandardOutput.ReadToEndAsync();
            Task<string> stderr = proc.StandardError.ReadToEndAsync();

            if (!proc.WaitForExit(60_000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return -1;
            }

            Task.WaitAll(stdout, stderr);
            return proc.ExitCode;
        }
        catch (Exception)
        {
            return -1;
        }
    }
}