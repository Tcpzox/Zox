using System.Text.Json;
using Zox.Core.Storage;

namespace Zox.Core.Flags;

/// <summary>What one import step did, so the UI can report honestly instead of
/// saying "done" when half of it silently did nothing.</summary>
public sealed record ImportStep(string Label, bool Ok, string Detail);

/// <summary>All the steps of a migration, in the order they ran.</summary>
public sealed class ImportReport
{
    public List<ImportStep> Steps { get; } = [];

    public bool AnythingImported => Steps.Any(s => s.Ok);

    public bool AllOk => Steps.All(s => s.Ok);

    public int FlagsImported => FlagCount;

    public int FlagCount { get; internal set; }

    public int PresetCount { get; internal set; }

    /// <summary>One-line summary for a status bar.</summary>
    public string Summary
    {
        get
        {
            if (Steps.Count == 0)
                return "Nothing to import.";

            var failed = Steps.Where(s => !s.Ok).ToList();

            return failed.Count == 0
                ? $"Imported {FlagCount:N0} flags and {PresetCount} preset(s)."
                : $"Imported {FlagCount:N0} flags and {PresetCount} preset(s); " +
                  $"{failed.Count} step(s) did not apply: " +
                  // include WHY, not just which — "Settings" on its own tells
                  // the user nothing about what went wrong.
                  string.Join("; ", failed.Select(f => $"{f.Label} ({f.Detail})"));
        }
    }
}

/// <summary>
/// One-time migration from the Python injector (<c>%LOCALAPPDATA%\Vanta</c>).
///
/// Everything is discovered from the source folder rather than hard-coded
/// beyond the filenames, and every step is optional — a partial Vanta install
/// should still give you whatever it does have, with the rest reported as
/// skipped instead of failing the whole import.
///
/// The file shapes were read off a real install, not guessed:
///   flags.json / overrides.json / presets/*.json → <c>{"Name": "value"}</c>
///   official_flags.json                          → <c>{"ts":…, "flags":{…}}</c>
///   offset_cache.json                            → already our lowercase schema
///   settings.json                                → snake_case keys
/// </summary>
public sealed class VantaImporter
{
    private readonly string _source;

    public VantaImporter(string? sourceRoot = null)
    {
        _source = sourceRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Vanta");
    }

    /// <summary>The folder being read from, for display.</summary>
    public string SourceRoot => _source;

    public bool SourceExists => Directory.Exists(_source);

    /// <summary>
    /// Import everything that is present. <paramref name="replaceFlags"/> false
    /// merges into the existing list instead of replacing it.
    /// </summary>
    public ImportReport ImportAll(
        FlagStore flags,
        PresetStore presets,
        ZoxSettings settings,
        bool replaceFlags = true,
        string? offsetCacheDestination = null,
        string? officialFlagsDestination = null)
    {
        ArgumentNullException.ThrowIfNull(flags);
        ArgumentNullException.ThrowIfNull(presets);
        ArgumentNullException.ThrowIfNull(settings);

        var report = new ImportReport();

        if (!SourceExists)
        {
            report.Steps.Add(new ImportStep("Source", false,
                $"No Vanta data folder at {_source}."));
            return report;
        }

        ImportFlags(flags, report, replaceFlags);
        ImportPresets(presets, report);
        ImportOffsetCache(report, offsetCacheDestination);
        ImportOfficialFlags(report, officialFlagsDestination);
        ImportSettings(settings, report);

        return report;
    }

    // ------------------------------------------------------------- flags

    private void ImportFlags(FlagStore target, ImportReport report, bool replace)
    {
        var step = Step.Create("Flags", Path.Combine(_source, "flags.json"), report);

        var parsed = FlagsImporter.Parse(ReadText(step.Path));
        if (parsed.Count == 0)
        {
            step.Done(false, "no flags found");
            return;
        }

        int count = replace ? target.Import(parsed) : target.Merge(parsed);
        report.FlagCount = count;
        step.Done(true, $"{count:N0} flag(s) {(replace ? "imported" : "merged")}");
    }

    // ------------------------------------------------------------- presets

    private void ImportPresets(PresetStore target, ImportReport report)
    {
        var step = Step.Create("Presets", Path.Combine(_source, "presets"), report);

        string dir = step.Path;
        if (!Directory.Exists(dir))
        {
            step.Done(false, "no presets folder");
            return;
        }

        int copied = 0;
        var problems = new List<string>();

        foreach (string file in Directory.EnumerateFiles(dir, "*.json"))
        {
            string name = Path.GetFileNameWithoutExtension(file);

            if (!PresetStore.IsValidName(name))
            {
                problems.Add($"{name} (bad name)");
                continue;
            }

            var entries = FlagsImporter.Parse(ReadText(file));
            if (entries.Count == 0)
            {
                problems.Add($"{name} (unreadable)");
                continue;
            }

            if (target.Save(name, entries))
                copied++;
            else
                problems.Add($"{name} (write failed)");
        }

        report.PresetCount = copied;
        step.Done(copied > 0,
            copied > 0
                ? $"{copied} preset(s) copied" +
                  (problems.Count > 0 ? $", skipped {problems.Count}" : "")
                : $"nothing copied ({string.Join(", ", problems)})");
    }

    // ------------------------------------------------------------- caches

    private void ImportOffsetCache(ImportReport report, string? destination)
    {
        string target = destination ?? AppPaths.Instance.OffsetCacheFile;
        var step = Step.Create("Offset cache", Path.Combine(_source, "offset_cache.json"), report);

        string text = ReadText(step.Path);
        if (text.Length == 0)
        {
            step.Done(false, "not found");
            return;
        }

        // Validate before overwriting a good cache with a broken one.
        try
        {
            using var probe = JsonDocument.Parse(text);
            if (probe.RootElement.ValueKind != JsonValueKind.Object)
            {
                step.Done(false, "not a JSON object");
                return;
            }
        }
        catch (JsonException ex)
        {
            step.Done(false, $"corrupt JSON ({ex.Message})");
            return;
        }

        try
        {
            string? dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(target, text);
            step.Done(true, $"{new FileInfo(target).Length / 1024:N0} KB");
        }
        catch (Exception ex)
        {
            step.Done(false, ex.Message);
        }
    }

    private void ImportOfficialFlags(ImportReport report, string? destination)
    {
        var step = Step.Create("Official flags",
            Path.Combine(_source, "official_flags.json"), report);

        string text = ReadText(step.Path);
        if (text.Length == 0)
        {
            step.Done(false, "not found");
            return;
        }

        var (flags, ts) = OfficialFlagStore.Parse(text);
        if (flags.Count == 0)
        {
            step.Done(false, "unusable");
            return;
        }

        try
        {
            // NB: destination is injectable on purpose. Hard-coding
            // AppPaths.Instance here once let a UNIT TEST write a fake
            // one-flag cache into the developer's real %LOCALAPPDATA%\Zox.
            string target = destination ?? AppPaths.Instance.OfficialFlagsFile;
            string? dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(target, text);
            string when = ts > 0
                ? DateTimeOffset.FromUnixTimeSeconds((long)ts).ToLocalTime()
                     .ToString("yyyy-MM-dd")
                : "unknown date";
            step.Done(true, $"{flags.Count:N0} flags · {when}");
        }
        catch (Exception ex)
        {
            step.Done(false, ex.Message);
        }
    }

    // ------------------------------------------------------------- settings

    private void ImportSettings(ZoxSettings target, ImportReport report)
    {
        var step = Step.Create("Settings", Path.Combine(_source, "settings.json"), report);

        string text = ReadText(step.Path);
        if (text.Length == 0)
        {
            step.Done(false, "not found");
            return;
        }

        JsonDocument doc;
        try { doc = JsonDocument.Parse(text); }
        catch (JsonException ex)
        {
            step.Done(false, $"corrupt JSON ({ex.Message})");
            return;
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                step.Done(false, "not a JSON object");
                return;
            }

            int applied = 0;
            applied += MapInt(doc.RootElement, "proxy_delay", v => target.ProxyDelayMs = v);
            applied += MapInt(doc.RootElement, "write_delay", v => target.WriteDelayMs = v);
            applied += MapInt(doc.RootElement, "batch_size", v => target.BatchSize = v);
            // bool_size is deliberately not imported: Zox always writes
            // 4-byte bools, and an old Vanta setting must not undo that.
            applied += MapInt(doc.RootElement, "reassert_interval",
                              v => target.ReassertIntervalMs = v);
            applied += MapBool(doc.RootElement, "verify", v => target.VerifyWrites = v);
            applied += MapBool(doc.RootElement, "vpex", v => target.VpexBypass = v);
            applied += MapBool(doc.RootElement, "fuzzy", v => target.FuzzyOffsets = v);
            applied += MapBool(doc.RootElement, "auto_inject", v => target.AutoInject = v);
            applied += MapBool(doc.RootElement, "reassert", v => target.ReassertEnabled = v);
            applied += MapBool(doc.RootElement, "reassert_forever",
                               v => target.ReassertForever = v);

            target.Normalize();
            step.Done(applied > 0, $"{applied} value(s) applied");
        }
    }

    private static int MapInt(JsonElement root, string key, Action<int> set)
    {
        if (!root.TryGetProperty(key, out var el) || el.ValueKind != JsonValueKind.Number)
            return 0;
        if (!el.TryGetInt32(out int value))
            return 0;

        set(value);
        return 1;
    }

    private static int MapBool(JsonElement root, string key, Action<bool> set)
    {
        if (!root.TryGetProperty(key, out var el))
            return 0;

        switch (el.ValueKind)
        {
            case JsonValueKind.True:  set(true);  return 1;
            case JsonValueKind.False: set(false); return 1;
            // Python wrote 0/1 for these in some versions
            case JsonValueKind.Number when el.TryGetInt32(out int n):
                set(n != 0);
                return 1;
            default:
                return 0;
        }
    }

    // ------------------------------------------------------------- helpers

    private string ReadText(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : "";
        }
        catch
        {
            return "";
        }
    }

    /// <summary>A step that knows its own path, so Done can report it. Named
    /// <c>Step</c>, so the factory below is <c>NewStep</c> — a method and a
    /// nested type of the same name is a compile error in C#.</summary>
    private sealed class Step
    {
        public Step(string label, string path, ImportReport report)
        {
            Label = label;
            Path = path;
            _report = report;
        }

        /// <summary>Factory. Cannot also be called <c>Step</c> — a method and a
        /// nested type sharing a name is a compile error.</summary>
        public static Step Create(string label, string path, ImportReport report) =>
            new(label, path, report);

        private readonly ImportReport _report;

        public string Label { get; }

        public string Path { get; }

        public void Done(bool ok, string detail) =>
            _report.Steps.Add(new ImportStep(Label, ok, detail));
    }
}