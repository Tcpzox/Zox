namespace Zox.Core.Injection;

/// <summary>What a pre-inject preview would do with one flag.</summary>
public enum InjectionDiffKind
{
    Changed,       // resolved, guard passed, live bytes differ from the target
    Same,          // resolved, guard passed, live bytes already equal the target
    Unsafe,        // live bytes did not pass ValueBuffer's type guard
    NoOffset,      // no offset, stale offset, or out of module bounds
    Collision,     // two flags resolve to the same address with different bytes
    Blacklisted,   // skipped by the user's blacklist
    KnownBad,      // known to break the client if written
    Unavailable,   // Roblox is not running, so nothing could be resolved
}

/// <summary>One row of the read-only pre-inject diff.</summary>
public sealed record InjectionDiffRow(
    string Name,
    string Value,
    string Type,
    InjectionDiffKind Kind,
    string? Current,
    string? Proposed,
    string? Detail,
    ulong? Offset = null,
    nuint? Address = null,
    string? BeforeHex = null,
    string? AfterHex = null)
{
    public string KindLabel => Kind switch
    {
        InjectionDiffKind.Changed => "WRITE",
        InjectionDiffKind.Same => "SAME",
        InjectionDiffKind.Unsafe => "UNSAFE",
        InjectionDiffKind.NoOffset => "NO OFFSET",
        InjectionDiffKind.Collision => "COLLISION",
        InjectionDiffKind.Blacklisted => "BLACKLISTED",
        InjectionDiffKind.KnownBad => "KNOWN BAD",
        _ => "UNAVAILABLE",
    };

    public string CurrentLabel => Current ?? "-";
    public string ProposedLabel => Proposed ?? Value;
    public string OffsetLabel => Offset is { } o ? $"0x{o:x}" : "-";
    public string AddressLabel => Address is { } a ? $"0x{a:X}" : "-";
    public string ChangeLabel => Kind switch
    {
        InjectionDiffKind.Changed => $"{CurrentLabel} -> {ProposedLabel}",
        InjectionDiffKind.Same => $"{CurrentLabel} (already set)",
        _ => Detail ?? KindLabel,
    };
}

/// <summary>
/// Read-only preview of an injection run: per-flag classification, current
/// value, proposed value, and counts. Produced by
/// <see cref="InjectionService.InspectDiff"/> without writing a byte - the
/// same resolve + probe + ValueBuffer guard ladder the real run uses.
/// </summary>
public sealed record InjectionDiffReport(
    bool Attached,
    IReadOnlyList<InjectionDiffRow> Rows,
    string? Message = null)
{
    public int Total => Rows.Count;
    public int Changed => Rows.Count(r => r.Kind == InjectionDiffKind.Changed);
    public int Same => Rows.Count(r => r.Kind == InjectionDiffKind.Same);
    public int Unsafe => Rows.Count(r => r.Kind == InjectionDiffKind.Unsafe);
    public int NoOffset => Rows.Count(r => r.Kind == InjectionDiffKind.NoOffset);
    public int Collision => Rows.Count(r => r.Kind == InjectionDiffKind.Collision);
    public int Blacklisted => Rows.Count(r => r.Kind == InjectionDiffKind.Blacklisted);
    public int KnownBad => Rows.Count(r => r.Kind == InjectionDiffKind.KnownBad);
    public int Unavailable => Rows.Count(r => r.Kind == InjectionDiffKind.Unavailable);
    public int Ready => Changed + Same;
    public int Blocked => Total - Ready;

    /// <summary>One line the preview dialog and the page status line can share.</summary>
    public string Summary
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Message))
                return Message;

            var parts = new List<string>
            {
                $"{Total} flag(s): {Changed} to write, {Same} already set",
            };
            if (NoOffset > 0) parts.Add($"{NoOffset} no offset");
            if (Unsafe > 0) parts.Add($"{Unsafe} unsafe");
            if (Collision > 0) parts.Add($"{Collision} collision");
            if (KnownBad > 0) parts.Add($"{KnownBad} known bad");
            if (Blacklisted > 0) parts.Add($"{Blacklisted} blacklisted");
            return string.Join(", ", parts);
        }
    }
}
