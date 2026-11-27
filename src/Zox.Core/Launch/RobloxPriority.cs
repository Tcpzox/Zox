using System.Diagnostics;

namespace Zox.Core.Launch;

/// <summary>What <see cref="RobloxPriorityApplier"/> managed to do.</summary>
/// <param name="Changed">Processes whose priority was set.</param>
/// <param name="Refused">Processes Windows would not change — almost always
/// because the caller is not elevated, which cannot happen here but is still
/// reported rather than swallowed.</param>
public sealed record RobloxPriorityReport(int Changed, int Refused)
{
    public static readonly RobloxPriorityReport None = new(0, 0);

    public bool DidAnything => Changed > 0 || Refused > 0;

    public string Summary => (Changed, Refused) switch
    {
        (0, 0) => "Priority already set.",
        (var c, 0) => $"Set {c} Roblox process(es) to the chosen priority.",
        (0, var r) => $"Windows refused {r} Roblox process(es).",
        (var c, var r) => $"Set {c}, refused {r}.",
    };
}

/// <summary>
/// Applies the chosen Windows scheduling priority to the running Roblox.
///
/// This existed as a setting for a while with nothing reading it: the combo
/// saved a string to settings.json, the combo read it back, and the process
/// priority was never touched. A switch that looks like it does something and
/// does not is worse than no switch, so it is wired up here.
///
/// DELIBERATELY BEST EFFORT, and it re-applies rather than assuming. Roblox
/// spawns more than one process and restarts them during a session, so a
/// one-shot call at launch would leave the later ones at normal priority and
/// the setting would appear to work only sometimes.
///
/// Zox already runs elevated, so raising priority needs no extra elevation.
/// Lowering it always works, even without rights — which is why the refuse
/// path is reported per process instead of failing the whole call.
/// </summary>
public sealed class RobloxPriorityApplier
{
    /// <summary>PIDs of the running Roblox client.</summary>
    public delegate IReadOnlyList<int> FindRobloxPids();

    /// <summary>Set one process's priority. False if Windows refused.</summary>
    public delegate bool SetPriority(int pid, ProcessPriorityClass priority);

    private readonly FindRobloxPids _find;
    private readonly SetPriority _set;

    public RobloxPriorityApplier(
        FindRobloxPids? find = null, SetPriority? set = null)
    {
        _find = find ?? FindPids;
        _set = set ?? SetLive;
    }

    /// <summary>
    /// Set every running Roblox process to <paramref name="label"/>.
    ///
    /// "Normal" is honoured as a real value rather than treated as "off":
    /// someone who had it on High and set it back to Normal wants exactly
    /// that, and leaving it would mean the setting only ever ratchets up.
    /// </summary>
    public RobloxPriorityReport Apply(string? label)
    {
        ProcessPriorityClass? priority = ToPriorityClass(label);

        if (priority is null)
            return RobloxPriorityReport.None;

        int changed = 0;
        int refused = 0;

        foreach (int pid in _find())
        {
            try
            {
                if (_set(pid, priority.Value))
                    changed++;
                else
                    refused++;
            }
            catch (Exception)
            {
                // The process exited between being listed and being poked.
                // That is normal during a Roblox restart, not a failure.
                refused++;
            }
        }

        return new RobloxPriorityReport(changed, refused);
    }

    /// <summary>
    /// The label as a Windows priority class, or null when it is not a label
    /// this knows.
    ///
    /// Realtime is not in the mapping and cannot be reached from the combo. It
    /// is also the one value that starves the compositor and makes the whole
    /// desktop stutter, so an unrecognised string returning null — "change
    /// nothing" — is the safe reading.
    /// </summary>
    public static ProcessPriorityClass? ToPriorityClass(string? label) => label switch
    {
        "High" => ProcessPriorityClass.High,
        "Above normal" => ProcessPriorityClass.AboveNormal,
        "Normal" => ProcessPriorityClass.Normal,
        "Below normal" => ProcessPriorityClass.BelowNormal,
        "Low" => ProcessPriorityClass.Idle,
        _ => null,
    };

    private static IReadOnlyList<int> FindPids()
    {
        var pids = new List<int>();

        foreach (Process process in Process.GetProcessesByName("RobloxPlayerBeta"))
        {
            try
            {
                pids.Add(process.Id);
            }
            catch (Exception)
            {
                // Gone already. Skip it rather than abandoning the rest.
            }
            finally
            {
                process.Dispose();
            }
        }

        return pids;
    }

    private static bool SetLive(int pid, ProcessPriorityClass priority)
    {
        using Process process = Process.GetProcessById(pid);
        process.PriorityClass = priority;
        return true;
    }
}
