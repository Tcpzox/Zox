using System.Diagnostics;

namespace Zox.App;

/// <summary>
/// The lag switch: block the running client's outbound traffic while it is on.
///
/// WHY A FIREWALL RULE. Zox is external and injects nothing, so it cannot drop
/// the game's packets from the inside. A per-program outbound block is the one
/// mechanism that covers every transport Roblox uses (UDP, TCP, a fresh port per
/// session) and needs nothing but the elevation Zox already has. No hosts file,
/// no driver, no proxy — the same reasoning as the flag proxy rewrite.
///
/// THE RULE MUST NEVER OUTLIVE THE SWITCH. A block left behind reads exactly
/// like "Roblox cannot connect any more", so every path that can end it removes
/// it: the toggle going off, the client exiting, app start (which clears a
/// crashed session's leftover), and app exit. It is ONE rule with a fixed,
/// space-free name, never one per launch, so removal is always possible.
/// </summary>
internal static class LagSwitch
{
    /// <summary>No spaces: netsh parses the argument stream, and a quoted name
    /// with a space is one more thing that can silently fail.</summary>
    private const string RuleName = "ZoxLagSwitch";

    private static readonly object Sync = new();
    private static bool _on;

    /// <summary>True only while a block this process added is believed present.</summary>
    public static bool IsOn
    {
        get
        {
            lock (Sync)
                return _on;
        }
    }

    /// <summary>
    /// Turn the block on or off and return a line for the page to show. Never
    /// throws: a refused netsh is a status, not a crash.
    /// </summary>
    public static string Apply(bool wanted)
    {
        lock (Sync)
        {
            if (!wanted)
            {
                Remove();
                _on = false;
                return "Off — the client's traffic is normal.";
            }

            string[] clients = ClientPaths();
            if (clients.Length == 0)
            {
                Remove();
                _on = false;
                return "No Roblox client is running — nothing is blocked yet.";
            }

            // A block rule is only a rule: with the firewall off for every
            // profile Windows honours nothing, and the switch would look broken
            // while doing exactly what it was told. Say which it is.
            if (FirewallOff())
            {
                Remove();
                _on = false;
                App.Log.Warn("lagswitch: Windows Firewall is off for every profile — " +
                             "a block rule cannot do anything");
                return "Windows Firewall is off. The lag switch IS a firewall rule, " +
                       "so turn the firewall on first (Settings → Privacy & security → " +
                       "Windows Security → Firewall & network protection).";
            }

            // Replace rather than stack: the old rule may name a previous
            // version's executable, and two blocks are not "more blocked".
            Remove();

            bool ok = true;
            foreach (string client in clients)
            {
                // One token per setting: ArgumentList quotes an argument that
                // contains a space (a user folder can), and netsh parses that
                // back into a single `program=<path>` value. Verified against
                // Windows Firewall on this machine.
                // "add rule", not "add". netsh's grammar is
                // `advfirewall firewall <add|delete|show> RULE <key=values>` and
                // without the word it answers "The following command was not
                // found" — which the old code discarded, so the switch added no
                // rule at all while reporting nothing useful.
                ok &= Run("advfirewall", "firewall", "add", "rule", $"name={RuleName}",
                    "dir=out", "action=block", $"program={client}", "enable=yes",
                    "profile=any");
            }

            // "netsh exited 0" and "there is a rule" were not the same thing:
            // a misquoted program= path is accepted and silently matches nothing.
            if (ok && !RuleExists())
            {
                App.Log.Warn("lagswitch: netsh accepted the rule but no ZoxLagSwitch " +
                             "rule is present — the block is not in place");
                ok = false;
            }

            _on = ok;
            App.Log.Info(ok
                ? $"lagswitch: outbound blocked for {clients.Length} client(s): " +
                  string.Join(", ", clients)
                : "lagswitch: Windows Firewall refused the rule");

            return ok
                ? "On — the client's outbound traffic is blocked."
                : "Windows Firewall refused the rule. Run Zox as administrator.";
        }
    }

    public static void Disable() => Apply(false);

    /// <summary>True when every firewall profile is switched off, in which case a
    /// block rule is decorative. Unreadable state is treated as "not off": the
    /// rule is harmless, and a false alarm would hide the real answer.</summary>
    private static bool FirewallOff()
    {
        // NOT under `firewall`: the profile state lives at
        // `advfirewall show allprofiles state`, and the extra word makes netsh
        // answer "command not found" — which read as "firewall is fine".
        var (ok, output) = RunCapture(quiet: true, "advfirewall", "show",
            "allprofiles", "state");
        if (!ok)
            return false;

        bool anyOn = false;
        foreach (string line in output.Split('\n'))
        {
            string trimmed = line.Trim();
            if (!trimmed.StartsWith("State", StringComparison.OrdinalIgnoreCase))
                continue;

            if (trimmed.EndsWith("ON", StringComparison.OrdinalIgnoreCase))
                anyOn = true;
        }

        return !anyOn;
    }

    /// <summary>Does the rule actually exist right now?</summary>
    private static bool RuleExists()
    {
        var (ok, output) = RunCapture(quiet: true, "advfirewall", "firewall", "show",
            "rule", $"name={RuleName}");
        return ok && output.Contains(RuleName, StringComparison.Ordinal);
    }

    /// <summary>Remove any rule this switch could have added, ours or a leftover.</summary>
    public static void Remove()
    {
        // Quiet: "no rule to delete" is the normal state on every launch, and a
        // warning for it would train the log reader to ignore the real ones.
        RunCapture(quiet: true, "advfirewall", "firewall", "delete", "rule",
            $"name={RuleName}");
    }

    /// <summary>Every running client's executable. Deleting a version during a
    /// Roblox update leaves the process pointing at a path that no longer
    /// exists, so the list is read from the processes rather than from the
    /// installed-versions folder.</summary>
    private static string[] ClientPaths()
    {
        var paths = new List<string>();

        foreach (var process in Process.GetProcessesByName("RobloxPlayerBeta"))
        {
            try
            {
                string? path = process.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(path) &&
                    !paths.Contains(path, StringComparer.OrdinalIgnoreCase))
                    paths.Add(path);
            }
            catch (Exception)
            {
                // Exited mid-enumeration, or the module is protected. The next
                // process is still worth trying, and "none" is honest.
            }
            finally
            {
                process.Dispose();
            }
        }

        return [.. paths];
    }

    /// <summary>Run one netsh command. Exit code 0 is success; a delete of a rule
    /// that is not there returns non-zero and is not an error.</summary>
    private static bool Run(params string[] args) => RunCapture(quiet: false, args).Ok;

    /// <summary>The same, keeping what netsh said: a refused rule explains itself
    /// in that text, and dropping it is how "it does nothing" stayed a mystery.</summary>
    private static (bool Ok, string Output) RunCapture(bool quiet, params string[] args)
    {
        try
        {
            var info = new ProcessStartInfo("netsh")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            // The callers spell the whole command out: `advfirewall firewall
            // add rule …` and `advfirewall show allprofiles state` do not share
            // a prefix, and assuming they did is what made the state check fail.
            foreach (string arg in args)
                info.ArgumentList.Add(arg);

            using var process = Process.Start(info);
            if (process is null)
                return (false, "");

            // Read both pipes before waiting: a full buffer would deadlock.
            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();

            bool exited = process.WaitForExit(5000);
            string output = (stdout + stderr).Trim();

            if (!quiet && (!exited || process.ExitCode != 0))
            {
                App.Log.Warn($"lagswitch: netsh {string.Join(' ', args)} -> " +
                             $"{(exited ? process.ExitCode.ToString() : "timed out")}" +
                             (output.Length > 0 ? $": {output}" : ""));
            }

            return (exited && process.ExitCode == 0, output);
        }
        catch (Exception ex)
        {
            App.Log.Warn($"lagswitch: netsh failed — {ex.Message}");
            return (false, "");
        }
    }
}
