using System.Text.Json;

namespace Zox.Core.Flags;

/// <summary>
/// Parses flag lists in the shapes people actually paste: the object form
/// Roblox trackers publish, our own saved list, and plain text.
/// Port of the import/merge half of v3.1.
///
/// Accepted shapes:
///   {"FFlagFoo": "true", "DFIntBar": "60"}          <- object, name -> value
///   [{"name":"FFlagFoo","value":"true","type":"bool"}] <- our own list format
///   FFlagFoo=true                                   <- plain text, one per line
///   DFIntBar 60                                     <- space or tab separator
///   FFlagFoo                                        <- bare name means true
///
/// Plain text is tried only when the input is not JSON, and only lines whose
/// name carries a real Roblox prefix are taken — that is what keeps a random
/// text file from importing as forty flags with made-up names.
/// </summary>
public static class FlagsImporter
{
    /// <summary>What a parse produced, plus the repairs that were needed.
    /// <see cref="Fixes"/> is empty when the input was already valid.</summary>
    public sealed record ParseReport(List<FlagEntry> Entries, IReadOnlyList<string> Fixes)
    {
        public static readonly ParseReport Empty =
            new([], Array.Empty<string>());
    }

    /// <summary>Parse a flag list. Returns an empty list for unusable input.</summary>
    public static List<FlagEntry> Parse(string? json) =>
        ParseWithReport(json).Entries;

    /// <summary>
    /// Parse a flag list the way the Community post dialog accepts it:
    /// <paramref name="allowBareNames"/> also reads plain-text lines whose name
    /// has no Roblox prefix ("RenderTextureTotalBudgetCount=0"). The caller
    /// adds the prefix from the value type before sending. Other import paths
    /// keep the strict rule so a random text file does not become flags.
    /// </summary>
    public static ParseReport ParseLenient(string? text) =>
        ParseWithReport(text, allowBareNames: true);

    /// <summary>
    /// Parse a flag list, healing the half-JSON shapes people actually paste
    /// (see <see cref="FlagJsonSanitizer"/>). Strict JSON parses as-is; anything
    /// else is repaired first and every repair is reported so the UI can say
    /// what it did instead of answering "0 flags".
    /// </summary>
    public static ParseReport ParseWithReport(string? json, bool allowBareNames = false)
    {
        if (string.IsNullOrWhiteSpace(json))
            return ParseReport.Empty;

        JsonDocument? doc = TryParse(json);
        IReadOnlyList<string> fixes = Array.Empty<string>();

        if (doc is null)
        {
            // Plain text before the JSON sanitizer: a list of
            // "FFlagFoo=true" lines has no JSON in it to repair, and the
            // sanitizer would only mangle it.
            var plain = ParsePlainText(json, allowBareNames);
            if (plain.Count > 0)
            {
                return new ParseReport(plain,
                    [$"read {plain.Count} line(s) as plain text"]);
            }

            var repair = FlagJsonSanitizer.Sanitize(json);
            if (repair.Changed)
            {
                doc = TryParse(repair.Text);
                if (doc is not null)
                    fixes = repair.Fixes;
            }
        }

        if (doc is null)
            return ParseReport.Empty;      // unrepairable — same answer as before

        using (doc)
        {
            var result = new List<FlagEntry>();
            switch (doc.RootElement.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var prop in doc.RootElement.EnumerateObject())
                        result.Add(new FlagEntry(prop.Name, AsText(prop.Value)));
                    break;

                case JsonValueKind.Array:
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        if (FromArrayItem(item) is { } parsed)
                            result.Add(parsed);
                    }
                    break;
            }

            result.RemoveAll(f => string.IsNullOrWhiteSpace(f.Name));
            return new ParseReport(result, fixes);
        }
    }

    private static JsonDocument? TryParse(string text)
    {
        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static FlagEntry? FromArrayItem(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
            return null;

        string name = Str(item, "name");
        if (string.IsNullOrWhiteSpace(name))
            return null;

        string value = Str(item, "value");
        string type = Str(item, "type");

        return new FlagEntry(name, value,
            string.IsNullOrWhiteSpace(type)
                ? FlagTypes.InferTypeForName(name, value)
                : type);
    }

    /// <summary>
    /// One flag per line: <c>name=value</c>, <c>name: value</c> or
    /// <c>name value</c>. Comments start with #, ; or // — whole-line or after
    /// whitespace. A bare name with a known prefix means "true", which is how
    /// people paste "turn these on" lists.
    ///
    /// Lines whose name has no known prefix are skipped, not guessed at.
    /// </summary>
    internal static List<FlagEntry> ParsePlainText(string text, bool allowBareNames = false)
    {
        var result = new List<FlagEntry>();

        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim().TrimEnd('\r').Trim();
            if (line.Length == 0)
                continue;
            if (line.StartsWith('#') || line.StartsWith(';')
                || line.StartsWith("//", StringComparison.Ordinal))
                continue;

            line = StripInlineComment(line).Trim();
            if (line.Length == 0)
                continue;

            string name;
            string value;

            int eq = line.IndexOf('=');
            int colon = line.IndexOf(':');
            if (eq > 0)
            {
                name = line[..eq].Trim();
                value = line[(eq + 1)..].Trim();
            }
            else if (colon > 0)
            {
                name = line[..colon].Trim();
                value = line[(colon + 1)..].Trim();
            }
            else
            {
                // whitespace separator, first run
                int split = -1;
                for (int i = 0; i < line.Length; i++)
                {
                    if (!char.IsWhiteSpace(line[i]))
                        continue;
                    split = i;
                    break;
                }

                if (split < 0)
                {
                    name = line;
                    value = "";
                }
                else
                {
                    name = line[..split].Trim();
                    value = line[(split + 1)..].Trim();
                }
            }

            if (allowBareNames)
            {
                // Lines copied out of a JSON object without its braces:
                //   "FFlagFoo": "true",
                name = Unquote(name.Trim().TrimEnd(',')).Trim();
                value = Unquote(value.Trim().TrimEnd(',')).Trim();
            }

            bool known = FlagTypes.IsKnownFlagName(name);
            if (!known && !allowBareNames)
                continue;

            if (!allowBareNames)
                value = Unquote(value);
            string? declared = FlagTypes.TypeForName(name);

            if (value.Length == 0)
            {
                // A bool's only sensible empty form is "on"; int and float
                // have no default worth inventing, and an empty string is a
                // real value for the string families. A bare name stands for
                // an on switch.
                if (declared == "bool" || (!known && allowBareNames))
                {
                    value = "true";
                    declared ??= "bool";
                }
                else if (declared != "string")
                    continue;
            }

            result.Add(new FlagEntry(name, value, declared));
        }

        return result;
    }

    /// <summary>Cut a trailing comment, but only when it is preceded by
    /// whitespace — a value like <c>https://x</c> keeps its slashes.</summary>
    private static string StripInlineComment(string line)
    {
        for (int i = 1; i < line.Length; i++)
        {
            if (!char.IsWhiteSpace(line[i - 1]))
                continue;
            if (line[i] is '#' or ';')
                return line[..i];
            if (line[i] == '/' && i + 1 < line.Length && line[i + 1] == '/')
                return line[..i];
        }
        return line;
    }

    /// <summary>Drop one matching pair of surrounding quotes, if present.</summary>
    private static string Unquote(string value)
    {
        if (value.Length >= 2
            && ((value[0] == '"' && value[^1] == '"')
                || (value[0] == '\'' && value[^1] == '\'')))
            return value[1..^1];
        return value;
    }

    /// <summary>JSON values are stored as text; booleans and numbers stringify.</summary>
    private static string AsText(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString() ?? "",
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null => "",
        _ => el.GetRawText(),
    };

    private static string Str(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? ""
            : "";
}

/// <summary>
/// The user's flag list, held in memory and persisted to flags.json.
/// Mutable by design: the UI edits entries in place, so change tracking is
/// handled by explicit Save() rather than per-property events.
/// </summary>
public sealed class FlagStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
    };

    // Process-wide: pages and background owners each build their own FlagStore,
    // and a per-instance lock let two of them write `flags.json.tmp` at once —
    // one of the two saves then fails and the edit is lost.
    private static readonly object _ioLock = new();

    /// <summary>
    /// Created OUTSIDE the type initializer, on purpose.
    ///
    /// It used to be <c>public static FlagStore Shared { get; } = new();</c>
    /// declared above <see cref="_ioLock"/>. Static field initializers run in
    /// declaration order, so constructing the shared store ran its constructor
    /// (and Load) while <c>_ioLock</c> was still null: <c>lock(_ioLock)</c>
    /// threw "Value cannot be null", <c>Load</c>'s catch turned that into an
    /// EMPTY list, and the whole app — auto-inject, every page, Save — behaved
    /// as if flags.json were empty. Saving from that state overwrote the real
    /// file with <c>[]</c>. A Lazy defers the construction past the type
    /// initializer, so the lock always exists first.
    /// </summary>
    private static readonly Lazy<FlagStore> Instance = new(() => new FlagStore());

    /// <summary>
    /// The one flag list the whole UI shares.
    ///
    /// This was not shared before, and the pages each built their own: the Flag
    /// Editor page and the Add-flag page then held INDEPENDENT in-memory lists.
    /// A flag added on one was written to disk but never appeared on the other,
    /// and the bottom bar's Save re-read the file into a third copy and wrote
    /// that back — so it silently discarded whatever the user had just edited
    /// on screen. Three copies of one list is a data-loss bug wearing a
    /// "looks saved" hat.
    ///
    /// One instance, loaded once. Every mutation saves immediately, so
    /// AutoInjectAsync still reads the same list from disk and sees them.
    /// Tests construct their own store with an explicit path and never touch
    /// this.
    /// </summary>
    public static FlagStore Shared => Instance.Value;

    private readonly string _path;

    /// <summary>The file this store reads and writes.</summary>
    public string Path => _path;

    public FlagStore(string path)
    {
        _path = path;
        Load();
    }

    public FlagStore() : this(Storage.AppPaths.Instance.FlagsFile)
    {
    }

    public List<FlagEntry> Flags { get; private set; } = [];

    /// <summary>
    /// Why the last <see cref="Load"/> produced an empty list, or null when it
    /// read the file. A missing file is not an error (first run) and says so;
    /// anything else is the reason, because "my flags are gone" and "the file
    /// could not be read" look identical in every page.
    /// </summary>
    public string? LoadError { get; private set; }

    /// <summary>
    /// True when flags.json exists but could not be read or parsed. An empty
    /// list in that state is NOT the user's list, so <see cref="Save"/> refuses
    /// to overwrite the file with it — that is how a transient read failure
    /// turned into "all my flags are gone".
    /// </summary>
    public bool LoadFailed { get; private set; }

    /// <summary>Load from disk. Missing or corrupt file yields an empty list.</summary>
    public void Load()
    {
        LoadError = null;
        LoadFailed = false;

        try
        {
            string json;
            lock (_ioLock)
            {
                if (!File.Exists(_path))
                {
                    Flags = [];
                    LoadError = "no file";
                    return;
                }
                json = File.ReadAllText(_path);
            }

            // our own saved format is the array form
            var loaded = FlagsImporter.Parse(json);
            Flags = loaded;

            // A non-empty file that parses to nothing is a bug or a foreign
            // format, not an empty list — never report it as one silently.
            if (loaded.Count == 0 && json.Trim().Length > 2)
            {
                LoadFailed = true;
                LoadError = $"unreadable ({json.Length:N0} bytes)";
            }
        }
        catch (Exception ex)
        {
            Flags = [];
            LoadFailed = true;
            LoadError = $"{ex.GetType().Name}: {ex.Message}";
        }
    }

    /// <summary>Persist atomically. False on failure.</summary>
    public bool Save()
    {
        // Never write an empty list over a file this store could not read:
        // that empty list is a failed load, not a deliberate clear.
        if (LoadFailed && Flags.Count == 0)
            return false;

        try
        {
            string dir = System.IO.Path.GetDirectoryName(_path) ?? ".";
            Directory.CreateDirectory(dir);
            string json = JsonSerializer.Serialize(Flags, JsonOpts);
            lock (_ioLock)
            {
                string tmp = _path + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, _path, overwrite: true);
            }
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Replace the whole list (an "import"). Returns the count added.</summary>
    public int Import(IEnumerable<FlagEntry> incoming)
    {
        Flags = incoming.ToList();
        return Flags.Count;
    }

    /// <summary>Add or update by name, keeping the existing order.
    /// Returns the number actually changed or added.
    /// <paramref name="overwriteExisting"/> false keeps the value already in the
    /// list when a name collides; new flags are added either way.</summary>
    public int Merge(IEnumerable<FlagEntry> incoming, bool overwriteExisting = true)
    {
        int changed = 0;
        foreach (var entry in incoming)
        {
            var existing = Flags.FirstOrDefault(
                f => string.Equals(f.Name, entry.Name, StringComparison.OrdinalIgnoreCase));

            if (existing is null)
            {
                Flags.Add(entry);
                changed++;
                continue;
            }

            if (existing.Value != entry.Value || existing.Type != entry.Type)
            {
                if (!overwriteExisting)
                    continue;

                existing.Value = entry.Value;
                existing.Type = entry.Type;
                existing.Status = FlagStatus.Pending;   // needs re-injecting
                changed++;
            }
        }
        return changed;
    }

    /// <summary>
    /// The incoming entries that would CHANGE an existing flag: same name, but a
    /// different value or type. Empty when the merge collides with nothing, which
    /// is what makes "overwrite the values you already have?" worth asking only
    /// when it actually matters.
    /// </summary>
    public List<FlagEntry> MergeConflicts(IEnumerable<FlagEntry> incoming)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var conflicts = new List<FlagEntry>();

        foreach (var entry in incoming)
        {
            // One question per name: a duplicate inside the incoming list is
            // one conflict, not two.
            if (!seen.Add(entry.Name))
                continue;

            var existing = Flags.FirstOrDefault(
                f => string.Equals(f.Name, entry.Name, StringComparison.OrdinalIgnoreCase));

            if (existing is not null
                && (existing.Value != entry.Value || existing.Type != entry.Type))
            {
                conflicts.Add(entry);
            }
        }

        return conflicts;
    }

    public void Clear() => Flags = [];

    /// <summary>Remove every entry with this name (case-insensitive). True when
    /// something was actually removed.</summary>
    public bool Remove(string name)
    {
        int before = Flags.Count;
        Flags.RemoveAll(f =>
            string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
        return Flags.Count < before;
    }
}