using System.Diagnostics;
using Zox.Core.Memory;

namespace Zox.Core.Launch;

/// <summary>What one pass of the Roblox housekeeping managed to do.</summary>
/// <param name="CrashHandlersKilled">RobloxCrashHandler.exe processes ended.</param>
/// <param name="BackgroundWindowsHidden">Hidden Roblox windows that were not
/// the game's own.</param>
public sealed record RobloxHousekeepingReport(int CrashHandlersKilled, int BackgroundWindowsHidden)
{
    public static readonly RobloxHousekeepingReport None = new(0, 0);

    public bool DidAnything =>
        CrashHandlersKilled > 0 || BackgroundWindowsHidden > 0;

    public string Summary =>
        (CrashHandlersKilled, BackgroundWindowsHidden) switch
        {
            (0, 0) => "Nothing to do.",
            var (c, b) when c > 0 && b > 0 =>
                $"Closed {c} crash handler(s), hid {b} background window(s).",
            (var c, 0) => $"Closed {c} crash handler(s).",
            (_, var b) => $"Hid {b} background window(s).",
        };
}

/// <summary>
/// Deals with the two extra Roblox processes that sit around the game and do
/// nothing useful, both of which the Settings page can switch off.
///
/// 1. <c>RobloxCrashHandler.exe</c> — Roblox starts this alongside the client
///    and it stays running, holding a reporting channel open. It is not the
///    game; it is the thing that phones home if the game ever falls over.
/// 2. The background window — Roblox opens an extra top-level window during
///    start-up that has no title and never shows anything. It costs a window
///    station slot and some work per frame for as long as it exists.
///
/// Both are deliberately best-effort and never throw. Roblox's process shape
/// changes between versions; a pass that cannot find a target is a pass that
/// did nothing, and that has to be a normal outcome rather than an error.
///
/// Zox already runs elevated, so nothing here asks for more privilege.
/// </summary>
public sealed class RobloxHousekeeper
{
    /// <summary>The crash reporter's image name.</summary>
    public const string CrashHandlerProcess = "RobloxCrashHandler";

    private readonly Func<string, IReadOnlyList<int>> _findPids;
    private readonly Func<int, bool> _kill;
    private readonly Func<int, int> _hideWindows;

    /// <param name="findPids">PIDs for an image name. Injected so this is
    /// unit-testable without spawning anything.</param>
    /// <param name="kill">End a process. Returns false if it could not be. Used
    /// for the crash handler ONLY.</param>
    /// <param name="hideWindows">Hide the untitled top-level windows a PID owns,
    /// returning how many were hidden.
    ///
    /// This used to be a <c>Func&lt;int, bool&gt;</c> "is a background window"
    /// predicate, and <see cref="HideBackgroundWindows"/> then called the KILL
    /// delegate with the answer. Pids there come from RobloxPlayerBeta itself,
    /// so the first switch-on would have ended the player's game — the exact
    /// process whose window it was trying to hide. Nothing caught it because
    /// the setting was never wired to a caller. Hiding is now its own action and
    /// killing is unreachable from this path.</param>
    public RobloxHousekeeper(
        Func<string, IReadOnlyList<int>>? findPids = null,
        Func<int, bool>? kill = null,
        Func<int, int>? hideWindows = null)
    {
        _findPids = findPids ?? FindPidsByName;
        _kill = kill ?? KillPid;
        _hideWindows = hideWindows ?? HideWindowsFor;
    }

    /// <summary>Apply whichever of the two are switched on.</summary>
    public RobloxHousekeepingReport Apply(bool disableCrashHandler, bool disableBackgroundWindow)
    {
        int killed = disableCrashHandler ? KillCrashHandlers() : 0;
        int hidden = disableBackgroundWindow ? HideBackgroundWindows() : 0;

        return new RobloxHousekeepingReport(killed, hidden);
    }

    /// <summary>
    /// End every RobloxCrashHandler.exe.
    ///
    /// Kill, not close: the process has no window and ignores a polite request,
    /// and a handler left running is the exact thing this is meant to stop.
    /// </summary>
    private int KillCrashHandlers()
    {
        int killed = 0;

        foreach (int pid in _findPids(CrashHandlerProcess))
        {
            if (_kill(pid))
                killed++;
        }

        return killed;
    }

    /// <summary>
    /// Hide the extra windows Roblox opens beside the game.
    ///
    /// Only windows belonging to RobloxPlayerBeta are touched, and only ones
    /// with no title and no visible size — the game's own window always has a
    /// title, which is what keeps this from hiding the thing you are playing.
    /// </summary>
    private int HideBackgroundWindows()
    {
        int hidden = 0;

        foreach (int pid in _findPids(ProcessLocator.RobloxProcessName))
            hidden += _hideWindows(pid);

        return hidden;
    }

    // ------------------------------------------------------------- natives

    private static IReadOnlyList<int> FindPidsByName(string imageName)
    {
        var pids = new List<int>();

        foreach (var proc in Process.GetProcessesByName(imageName))
        {
            using (proc)
                pids.Add(proc.Id);
        }

        return pids;
    }

    private static bool KillPid(int pid)
    {
        try
        {
            using Process proc = Process.GetProcessById(pid);
            proc.Kill(entireProcessTree: false);
            proc.WaitForExit(2000);
            return true;
        }
        catch (Exception)
        {
            // already gone, or we are not allowed to. Either way this pass did
            // not manage it, which the report says by not counting it.
            return false;
        }
    }

    /// <summary>
    /// Hide the untitled, currently shown top-level windows a PID owns, and say
    /// how many went away.
    ///
    /// The game's own window always has a title, so that test is what keeps
    /// this from touching the screen you are playing on. The window is hidden,
    /// never closed, and the process is not involved at all.
    /// </summary>
    private static int HideWindowsFor(int pid)
    {
        int hidden = 0;

        foreach (var info in WindowScanner.FindByProcess(pid))
        {
            if (string.IsNullOrWhiteSpace(info.Title) && info.Visible
                && WindowScanner.Hide(info.Handle))
                hidden++;
        }

        return hidden;
    }
}