using System.Text;
using System.Text.Json;

namespace Zox.Core.Flags;

/// <summary>How an export is written.</summary>
public enum FlagExportFormat
{
    /// <summary>
    /// The array shape (<c>[{"name","value","type"}]</c>) that
    /// <see cref="FlagsImporter"/> reads and that Import, Merge and Paste accept.
    /// Carries the type, so a re-import writes exactly the same bytes.
    /// </summary>
    TypedList,

    /// <summary>
    /// The terse object shape (<c>{"FFlagFoo":"true"}</c>) Roblox's own
    /// ClientSettings file and most trackers use. It cannot carry a type, so an
    /// import re-infers one from the flag name — which is the same rule the
    /// editor already applies.
    /// </summary>
    NameValue,
}

/// <summary>Which part of the list an export covers.</summary>
public enum FlagExportKind
{
    /// <summary>Everything on the list, regardless of status — the whole list
    /// as it stands, ready to re-import elsewhere.</summary>
    Full,

    /// <summary>Flags whose last injection attempt succeeded.</summary>
    Working,

    /// <summary>
    /// Everything else: pending, rejected, reverted, unsafe, or missing an
    /// offset. The useful half for debugging — "what did Zox NOT manage to
    /// write", which is the question you actually ask when something misbehaves.
    /// </summary>
    NotInjected,
}

/// <summary>
/// Writes a flag list back out as JSON, split by whether it actually made it
/// into the process.
///
/// The split is on <see cref="FlagEntry.Status"/>, which is deliberately
/// transient (<c>[JsonIgnore]</c>) and therefore only ever populated by an
/// injection run inside this session. Exporting before injecting therefore puts
/// everything in <see cref="FlagExportKind.NotInjected"/> — which is the honest
/// answer, not a bug: "working" can only mean "we wrote it and read it back".
///
/// Output uses the array shape (<c>[{"name","value","type"}]</c>) that
/// <see cref="FlagsImporter"/> already reads, so an exported file can be fed
/// straight back in through Import, Merge or Paste. The object shape
/// (<c>{"FFlagFoo":"true"}</c>) would be terser, but it cannot carry the type —
/// and type is what decides how the bytes get written.
/// </summary>
public static class FlagExporter
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
    };

    /// <summary>
    /// The entries belonging to one part of the list, in the order they appear.
    /// Order is preserved so an export diffs cleanly against the table.
    /// </summary>
    public static List<FlagEntry> Select(
        IEnumerable<FlagEntry> entries, FlagExportKind kind) =>
        entries.Where(e => BelongsTo(e, kind)).ToList();

    /// <summary>True when this entry belongs in the given export.</summary>
    public static bool BelongsTo(FlagEntry entry, FlagExportKind kind) =>
        kind switch
        {
            // Full list: everything, by definition.
            FlagExportKind.Full => true,
            FlagExportKind.Working => entry.Status == FlagStatus.Ok,
            // Everything that is not a confirmed success. Anything narrower —
            // listing the failure statuses explicitly — would silently drop
            // flags that have simply not been injected yet, which is precisely
            // the set the user is trying to look at.
            _ => entry.Status != FlagStatus.Ok,
        };

    /// <summary>Count for one half, without materializing the list.</summary>
    public static int Count(IEnumerable<FlagEntry> entries, FlagExportKind kind) =>
        entries.Count(e => BelongsTo(e, kind));

    /// <summary>
    /// Serialize to the importable array shape. A type that disagrees with the
    /// value is re-inferred first, so the export round-trips: importing it back
    /// gives the same types, not the stale ones a hand-edit left behind.
    /// </summary>
    public static string ToJson(IEnumerable<FlagEntry> entries) =>
        ToJson(entries, FlagExportFormat.TypedList);

    /// <summary>
    /// Serialize in the chosen shape. Both shapes are read by
    /// <see cref="FlagsImporter"/>, so an export can always be fed back in — the
    /// difference is whether the file carries the type or leaves it to be
    /// re-inferred on import.
    /// </summary>
    public static string ToJson(
        IEnumerable<FlagEntry> entries, FlagExportFormat format) =>
        format == FlagExportFormat.NameValue
            ? ToNameValueJson(entries)
            : ToTypedListJson(entries);

    private static string ToTypedListJson(IEnumerable<FlagEntry> entries)
    {
        var payload = entries.Select(e => new FlagEntry
        {
            Name = e.Name,
            Value = e.Value,
            // Re-inferred rather than copied: SetValue is the same rule the
            // editor's in-place value column applies, and an export that
            // disagreed with its own values would be worse than no export.
            // Name first — an FFlag whose value reads "1" is a bool.
            Type = FlagTypes.InferTypeForName(e.Name, e.Value),
        });

        return JsonSerializer.Serialize(payload, JsonOpts);
    }

    /// <summary>
    /// One object, name → value. Values stay JSON strings on purpose: that is
    /// the shape ClientAppSettings.json uses, and it is the only form that
    /// cannot turn a string flag into a number or a bool (the type is inferred
    /// from the name on import either way).
    ///
    /// A repeated name is written once, keeping the first occurrence — the same
    /// rule Copy follows, so the file and the clipboard agree.
    /// </summary>
    private static string ToNameValueJson(IEnumerable<FlagEntry> entries)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
               {
                   Indented = true,
               }))
        {
            writer.WriteStartObject();
            foreach (var entry in entries)
            {
                if (!seen.Add(entry.Name))
                    continue;
                writer.WriteString(entry.Name, entry.Value);
            }
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// Default file name for one part, e.g. <c>zox-flags-working.json</c>.
    /// All parts share a stem so the set sorts together in a file picker, and
    /// the name→value shape gets its own <c>-simple</c> suffix so exporting one
    /// format never offers to overwrite the other.
    /// </summary>
    public static string SuggestFileName(FlagExportKind kind) =>
        SuggestFileName(kind, FlagExportFormat.TypedList);

    /// <summary>File name for one part in one format.</summary>
    public static string SuggestFileName(FlagExportKind kind, FlagExportFormat format)
    {
        string stem = kind switch
        {
            FlagExportKind.Full => "zox-flags-full",
            FlagExportKind.Working => "zox-flags-working",
            _ => "zox-flags-not-injected",
        };

        return format == FlagExportFormat.NameValue
            ? $"{stem}-simple.json"
            : $"{stem}.json";
    }

    /// <summary>Short human label for the format, used in the dialog and status line.</summary>
    public static string FormatLabel(FlagExportFormat format) =>
        format == FlagExportFormat.NameValue
            ? "name → value"
            : "typed JSON";

    /// <summary>Human label for the status line.</summary>
    public static string Label(FlagExportKind kind) =>
        kind switch
        {
            FlagExportKind.Full => "full list",
            FlagExportKind.Working => "working",
            _ => "not injected",
        };

    /// <summary>Filter for the save dialog this export opens.</summary>
    public const string FileDialogFilter = "JSON flag lists (*.json)|*.json|All files (*.*)|*.*";

}