using Zox.Core.Memory;

namespace Zox.Core.Injection;

/// <summary>
/// Read-only diagnosis of one flag: where it resolves, what guards say, what
/// the page protection is, whether the table matches the client, and which
/// write method is selected. Built by <see cref="InjectionService.Diagnose"/>.
/// </summary>
public sealed record InjectionDiagnosis(
    bool Attached,
    string FlagName,
    string RequestedValue,
    string Type,
    bool Blacklisted,
    bool KnownBad,
    string? KnownBadReason,
    ulong? Offset,
    nuint? Address,
    nuint ModuleBase,
    uint ModuleSize,
    string TableVersion,
    string ClientVersion,
    bool? TableMatchesClient,
    ProcessMemory.PageProtectionInfo? Page,
    string? CurrentValue,
    string? ProposedValue,
    string? BeforeHex,
    string? AfterHex,
    string? GuardIssue,
    bool UndoBaselineHeld,
    bool WouldWrite,
    InjectionMethod Method,
    bool DirectSyscallAvailable,
    bool IndirectSyscallAvailable,
    string LastWritePath,
    string Text)
{
    /// <summary>Plain-text form for the Test page's doctor box and the log.</summary>
    public static string Format(
        bool attached, string name, string value, string type,
        bool blacklisted, bool knownBad, string? knownBadReason,
        ulong? offset, nuint? address, nuint moduleBase, uint moduleSize,
        string tableVersion, string clientVersion, bool? tableMatches,
        ProcessMemory.PageProtectionInfo? page,
        string? currentValue, string? proposedValue,
        string? beforeHex, string? afterHex, string? guardIssue,
        bool undoBaseline, bool wouldWrite, InjectionMethod method,
        bool directAvailable, bool indirectAvailable, string lastWritePath)
    {
        var lines = new List<string>
        {
            "Injection doctor",
            $"Flag: {name} = {value} ({type})",
            $"Client: {ValueOrUnknown(clientVersion)} | flag table: {ValueOrUnknown(tableVersion)}"
                + (tableMatches is null
                    ? " (match unknown)"
                    : tableMatches.Value ? " (matches)" : " (stale or different build)"),
            attached
                ? $"Roblox: attached | base 0x{moduleBase:X} | module 0x{moduleSize:X} bytes"
                : "Roblox: not attached - the diagnosis below has no live target",
        };

        if (offset is { } o)
            lines.Add(address is { } a
                ? $"Resolve: offset 0x{o:x} -> address 0x{a:X}"
                : $"Resolve: offset 0x{o:x} (no address)");
        else
            lines.Add("Resolve: no offset");

        lines.Add(page is { } p
            ? $"Page: {p.ProtectionName} | region 0x{p.BaseAddress:X} + 0x{p.RegionSize:X}"
                + (p.Committed ? "" : " (not committed)")
            : "Page: protection unknown (not queried)");

        if (blacklisted)
            lines.Add("Blacklist: this flag is blacklisted - Zox will not write it");
        else if (knownBad)
            lines.Add($"Known bad: {knownBadReason ?? "skipped by the engine"}");
        lines.Add(guardIssue is null
            ? "Guard: passed"
            : $"Guard: {guardIssue}");

        if (currentValue is not null || proposedValue is not null)
            lines.Add($"Value: current {currentValue ?? "unreadable"} -> proposed {proposedValue ?? "?"}");
        if (beforeHex is not null || afterHex is not null)
            lines.Add($"Bytes: {beforeHex ?? "?"} -> {afterHex ?? "?"}");

        lines.Add($"Undo baseline: {(undoBaseline ? "captured this session" : "none captured yet")}");
        lines.Add(wouldWrite
            ? $"Plan: would write ({InjectionMethods.LabelOf(method)})"
            : "Plan: nothing would be written");
        lines.Add($"Method: {InjectionMethods.LabelOf(method)}"
            + $" | direct syscall {(directAvailable ? "available" : "unavailable")}"
            + $" | indirect syscall {(indirectAvailable ? "available" : "unavailable")}");
        lines.Add($"Last write path on this handle: {(lastWritePath.Length > 0 ? lastWritePath : "(no write yet)")}");

        return string.Join(Environment.NewLine, lines);
    }

    private static string ValueOrUnknown(string? text) =>
        string.IsNullOrWhiteSpace(text) ? "unknown" : text.Trim();
}
