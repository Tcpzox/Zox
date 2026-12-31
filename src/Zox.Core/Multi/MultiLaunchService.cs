using System.Diagnostics;

namespace Zox.Core.Multi;

public sealed record LaunchOutcome(bool Ok, string Message, int ProcessId = 0);

/// <summary>
/// One account → ticket → deep-link → RobloxPlayerBeta.exe. The process
/// starter is injectable so the sequence is unit-tested without launching
/// a game client.
/// </summary>
public sealed class MultiLaunchService
{
    private readonly RobloxTicketClient _tickets;
    private readonly Func<string, string, Process?> _start;

    public MultiLaunchService(
        RobloxTicketClient? tickets = null,
        Func<string, string, Process?>? start = null)
    {
        _tickets = tickets ?? new RobloxTicketClient();
        _start = start ?? StartProcess;
    }

    public async Task<LaunchOutcome> LaunchAsync(
        MultiAccount account, JoinTarget target, string robloxExePath, CancellationToken ct = default)
    {
        if (account is null)
            return new LaunchOutcome(false, "No account selected.");
        if (string.IsNullOrWhiteSpace(robloxExePath) || !File.Exists(robloxExePath))
            return new LaunchOutcome(false, "RobloxPlayerBeta.exe was not found. Pick an install in Settings.");

        TicketResult ticket;
        try
        {
            ticket = await _tickets.GetTicketAsync(account.Cookie, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new LaunchOutcome(false, "Cancelled.");
        }

        if (!ticket.Ok)
            return new LaunchOutcome(false, ticket.Error);

        string url = LaunchLink.BuildLaunchUrl(
            ticket.Ticket, target, LaunchLink.NewBrowserTrackerId(), DateTimeOffset.UtcNow);

        try
        {
            Process? process = _start(robloxExePath, url);
            if (process is null)
                return new LaunchOutcome(false, "Roblox did not start.");
            int pid = 0;
            try { pid = process.Id; } catch { /* process may already have handed off */ }
            return new LaunchOutcome(true, "Launched", pid);
        }
        catch (Exception ex)
        {
            return new LaunchOutcome(false, $"Could not start Roblox: {ex.Message}");
        }
    }

    private static Process? StartProcess(string exePath, string url)
    {
        var psi = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? "",
        };
        psi.ArgumentList.Add(url);
        return Process.Start(psi);
    }
}
