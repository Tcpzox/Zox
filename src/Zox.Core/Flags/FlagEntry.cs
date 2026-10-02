using System.Text.Json.Serialization;

namespace Zox.Core.Flags;

/// <summary>Per-flag outcome of an injection attempt. Mirrors the STATUS_TEXT
/// map in v3.1 so the UI vocabulary matches the proven injector.</summary>
public enum FlagStatus
{
    /// <summary>Not injected yet.</summary>
    Pending,
    /// <summary>Written and read back verified.</summary>
    Ok,
    /// <summary>Write (and VPEX fallback) refused — rights or protection.</summary>
    Rejected,
    /// <summary>Wrote fine, but the game changed it back.</summary>
    Reverted,
    /// <summary>Live bytes at the address didn't look like that type.</summary>
    Unsafe,
    /// <summary>No offset for this flag — stale or missing offset table.</summary>
    NoOffset,
}

/// <summary>Short label shown in the table's status column.</summary>
public static class FlagStatusText
{
    public static string Label(FlagStatus s) => s switch
    {
        FlagStatus.Ok => "OK",
        FlagStatus.Rejected => "REJECTED",
        FlagStatus.Reverted => "REVERTED",
        FlagStatus.Unsafe => "UNSAFE",
        FlagStatus.NoOffset => "NO OFFSET",
        _ => "—",
    };
}

/// <summary>
/// One flag in the user's list: the name, the value they want written, and
/// the most recent outcome. Port of the v3.1 flag dict
/// ({"name", "value", "type"}).
/// </summary>
public sealed class FlagEntry
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    /// <summary>Raw text as typed/imported. Interpreted by the type below.</summary>
    [JsonPropertyName("value")]
    public string Value { get; set; } = "";

    /// <summary>"bool" / "int" / "float" / "string".</summary>
    [JsonPropertyName("type")]
    public string Type { get; set; } = "bool";

    /// <summary>Transient — not persisted.</summary>
    [JsonIgnore]
    public FlagStatus Status { get; set; } = FlagStatus.Pending;

    /// <summary>Transient explanation for UNSAFE / REJECTED, shown as a tooltip.</summary>
    [JsonIgnore]
    public string? Detail { get; set; }

    /// <summary>Transient resolved offset, filled during injection.</summary>
    [JsonIgnore]
    public ulong? Offset { get; set; }

    public FlagEntry() { }

    public FlagEntry(string name, string value, string? type = null)
    {
        Name = name;
        Value = value;
        Type = type ?? FlagTypes.InferType(value);
    }

    /// <summary>Newline-separated status line for the UI's Detail column.</summary>
    public override string ToString() => $"{Name} = {Value}";
}