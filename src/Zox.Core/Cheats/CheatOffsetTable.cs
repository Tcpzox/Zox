using System.Text.Json;
using System.Text.RegularExpressions;

namespace Zox.Core.Cheats;

/// <summary>
/// The struct offsets the memory features (aimbot, ESP, FOV) depend on:
/// where <c>DataModel</c> lives in the module, where an <c>Instance</c> keeps
/// its name and children, where a part's position is, where the camera's
/// rotation matrix is. All values are module-relative RVAs, or field offsets
/// inside a struct — never absolute addresses.
///
/// SHIPPED DEFAULTS ARE ONE BUILD'S LAYOUT. They are correct for the client
/// this table was taken from and are the fallback when no dump can be fetched;
/// every one of them must be re-derived when Roblox changes its layout. The
/// NAMES are stable even when the numbers are not, which is why the network
/// dump is merged in by name (see <see cref="CheatOffsetFetcher"/>).
///
/// Unlike the FFlag table, these keys are never prefix-stripped and never
/// aliased: <c>Camera.Rotation</c> is the only spelling.
/// </summary>
public sealed class CheatOffsetTable
{
    /// <summary>
    /// A real dump carries ~25 entries. Anything under this is a stray file,
    /// an error page or a truncated download, and merging half a layout is
    /// worse than keeping the previous one.
    /// </summary>
    public const int MinValidEntries = 16;

    private readonly Dictionary<string, ulong> _values;

    public CheatOffsetTable(IReadOnlyDictionary<string, ulong>? values = null)
    {
        _values = values is null
            ? new Dictionary<string, ulong>(StringComparer.Ordinal)
            : new Dictionary<string, ulong>(values, StringComparer.Ordinal);
    }

    /// <summary>The layout this build shipped against.</summary>
    public static IReadOnlyDictionary<string, ulong> ShippedDefaults { get; } =
        new Dictionary<string, ulong>(StringComparer.Ordinal)
        {
            ["FakeDataModel.Pointer"] = 146250584,
            ["FakeDataModel.RealDataModel"] = 472,

            ["Instance.ChildrenStart"] = 120,
            ["Instance.ChildrenEnd"] = 8,
            ["Instance.NameContainer"] = 112,
            ["Instance.Name"] = 8,
            ["Instance.Parent"] = 104,
            ["Instance.ClassDescriptor"] = 24,
            ["Instance.ClassName"] = 8,

            ["Player.LocalPlayer"] = 304,
            ["Player.ModelInstance"] = 664,

            ["Humanoid.Health"] = 400,
            ["Humanoid.MaxHealth"] = 424,
            ["Humanoid.HumanoidRootPart"] = 1144,

            // The movement fields. Both are named by the offset dump, so a
            // fetched table for another build corrects them by name; these are
            // the values for the build this table shipped against.
            ["Humanoid.Walkspeed"] = 456,
            ["Humanoid.JumpPower"] = 412,

            // THE ANTI-TAMPER COPY. The client keeps a second copy of the walk
            // speed and compares it against WalkSpeed; changing only the first
            // one is what produces a kick for "unexpected client behaviour".
            // Every external base that changes speed writes both.
            ["Humanoid.WalkspeedCheck"] = 924,

            ["BasePart.Primitive"] = 392,
        ["Primitive.Flags"] = 446,
            ["Primitive.Position"] = 236,
            ["Primitive.Rotation"] = 200,
            ["Primitive.Size"] = 444,
            ["Primitive.AssemblyLinearVelocity"] = 248,

            ["Workspace.CurrentCamera"] = 1176,
            ["Camera.Position"] = 252,
            ["Camera.Rotation"] = 216,
            ["Camera.FieldOfView"] = 320,

            ["VisualEngine.Pointer"] = 135488040,
            ["VisualEngine.Dimensions"] = 2784,
            ["VisualEngine.ViewMatrix"] = 384,

            // The engine's own DataModel link. The module global can name the
            // desktop app's LuaApp shell; this one names what is rendered.
            ["VisualEngine.FakeDataModel"] = 2800,
        };

    public static CheatOffsetTable Defaults => new(ShippedDefaults);

    public int Count => _values.Count;

    public IReadOnlyDictionary<string, ulong> Snapshot() => _values;

    public long Get(string key) =>
        _values.TryGetValue(key, out ulong v) ? (long)v : 0;

    public bool Has(string key) => Get(key) > 0;

    /// <summary>
    /// Merge a freshly dumped table over this one. Returns how many values
    /// actually changed; zero means the dump agreed with what we had.
    ///
    /// The merge is per key and additive: a dump that only carries half the
    /// layout still improves the half it carries, and a key it does not name
    /// keeps its previous value.
    /// </summary>
    public int Merge(IReadOnlyDictionary<string, ulong> loaded)
    {
        int changed = 0;
        foreach (var (key, value) in loaded)
        {
            // ZERO IS A REAL OFFSET HERE. `Instance.Name = 0x0` means the name
            // starts at the container itself; dropping zeros (as the flag table
            // can, where 0 means "no address") kept a wrong default for a build
            // whose dump legitimately said 0, and every name read came out
            // "unknown". The keys whose zero would be meaningless are guarded
            // by IsUsable instead.
            if (_values.TryGetValue(key, out ulong old) && old == value)
                continue;
            _values[key] = value;
            changed++;
        }
        return changed;
    }

    /// <summary>
    /// Add the keys of <paramref name="other"/> that THIS table does not name
    /// at all; a key both tables carry keeps this table's value. Returns the
    /// number of keys added.
    ///
    /// WHY ADDITIVE-ONLY. The fetch merges a second source (the per-build
    /// zox-offsets struct dump, ~8000 keys) under the first table that passed
    /// the live check (getvexor, ~500 keys). The first table is the one the
    /// live client just accepted, so a disagreement on a key it names is not
    /// resolved against it; the dump only fills the holes it alone knows —
    /// <c>Primitive.CanCollide</c> (0x1be), <c>Primitive.Anchored</c>,
    /// <c>Lighting.*</c>, <c>Humanoid.*</c> — which is what the world features
    /// and noclip read by name.
    /// </summary>
    public int MergeMissing(IReadOnlyDictionary<string, ulong> other)
    {
        int added = 0;
        foreach (var (key, value) in other)
        {
            if (_values.ContainsKey(key))
                continue;
            _values[key] = value;
            added++;
        }
        return added;
    }

    /// <summary>
    /// The minimum set a session cannot run without. A table missing any of
    /// these would attach and then silently do nothing, which is the failure
    /// mode this repo keeps paying for.
    ///
    /// THE CAMERA'S CFrame IS NOT ONE OF THEM. Real dumps report 0 for
    /// <c>Camera.Rotation</c> on builds whose field moved (this one included,
    /// where the object holds it at +192/+228), and
    /// <see cref="GameSession.ResolveCameraFrame"/> finds it per camera object
    /// by the block's geometry instead. Requiring the dump's number here made a
    /// perfectly good table "unusable", so EVERY attach failed before a handle
    /// was even opened — aimbot, ESP, FOV and movement all dead with nothing in
    /// the log but `win32 0`. Zero is a legitimate value for this key.
    /// </summary>
    public bool IsUsable =>
        Has("FakeDataModel.Pointer") && Has("FakeDataModel.RealDataModel") &&
        Has("Instance.ChildrenStart") &&
        Has("Primitive.Position") && Has("VisualEngine.ViewMatrix") &&
        Has("Workspace.CurrentCamera");

    // ------------------------------------------------------------- typed view

    public long FakeDataModelPointer => Get("FakeDataModel.Pointer");
    public long RealDataModel => Get("FakeDataModel.RealDataModel");

    public long InstanceChildrenStart => Get("Instance.ChildrenStart");
    public long InstanceChildrenEnd => Get("Instance.ChildrenEnd");
    public long InstanceNameContainer => Get("Instance.NameContainer");
    public long InstanceName => Get("Instance.Name");
    public long InstanceParent => Get("Instance.Parent");
    public long InstanceClassDescriptor => Get("Instance.ClassDescriptor");
    public long InstanceClassName => Get("Instance.ClassName");

    public long PlayerLocalPlayer => Get("Player.LocalPlayer");
    public long PlayerModelInstance => Get("Player.ModelInstance");

    /// <summary>The byte inside a Primitive that holds its flags. Noclip clears
    /// one bit of it; the offset itself comes from the fetched dump.</summary>
    /// <remarks>
    /// The per-build dump names that byte through the fields sharing it
    /// (<c>Primitive.CanCollide</c>, <c>Primitive.CanTouch</c>,
    /// <c>Primitive.Anchored</c> — all 0x1be in the c1f9 table); older tables
    /// call it <c>Primitive.Flags</c>. A value that lands inside the Instance
    /// header is rejected outright: the community 501-entry table carries
    /// <c>"Primitive.Flags": 81</c>, and writing a "flag byte" at +0x51 hits a
    /// pointer in the object header — that is a client crash, not a feature.
    /// </remarks>
    public long PrimitiveFlags
    {
        get
        {
            long offset = Get("Primitive.CanCollide");
            if (offset <= 0) offset = Get("Primitive.CanTouch");
            if (offset <= 0) offset = Get("Primitive.Anchored");
            if (offset <= 0) offset = Get("Primitive.Flags");
            return offset is > 0x100 and < 0x1000 ? offset : 0;
        }
    }

    /// <summary>
    /// Which bit of Primitive.Flags means CanCollide, straight from the same
    /// dump. It is a BIT VALUE, not an offset — 8 in the current dump. A dump
    /// that leaves it out is unsafe to guess against only if Primitive.Flags is
    /// also missing; the byte is always whole, so 8 is the documented bit.
    /// </summary>
    public byte PrimitiveCanCollideBit
    {
        get
        {
            long bit = Get("PrimitiveFlags.CanCollide");
            return bit is > 0 and <= 0xFF ? (byte)bit : (byte)8;
        }
    }

    public long HumanoidHealth => Get("Humanoid.Health");
    public long HumanoidMaxHealth => Get("Humanoid.MaxHealth");
    public long HumanoidRootPart => Get("Humanoid.HumanoidRootPart");

    /// <summary>Spelled exactly as the dump names it (lower-case 's').</summary>
    public long HumanoidWalkSpeed => Get("Humanoid.Walkspeed");
    public long HumanoidJumpPower => Get("Humanoid.JumpPower");

    /// <summary>The client-side copy of WalkSpeed that must be written with it.</summary>
    public long HumanoidWalkSpeedCheck => Get("Humanoid.WalkspeedCheck");

    /// <summary>The jump-request byte on a Humanoid. Infinite jump sets it to 1
    /// on a loop; the fetched table names it, no build constant lives here.</summary>
    public long HumanoidJump => Get("Humanoid.Jump");

    /// <summary>Lighting service fields used by Fullbright. Every one of these
    /// comes from the fetched table by name; a table without them leaves the
    /// feature unavailable instead of guessing an offset.</summary>
    public long LightingBrightness => Get("Lighting.Brightness");
    public long LightingAmbient => Get("Lighting.Ambient");
    public long LightingOutdoorAmbient => Get("Lighting.OutdoorAmbient");
    public long LightingFogEnd => Get("Lighting.FogEnd");
    public long LightingGlobalShadows => Get("Lighting.GlobalShadows");
    public long LightingFogStart => Get("Lighting.FogStart");
    public long LightingColorShiftTop => Get("Lighting.ColorShift_Top");
    public long LightingColorShiftBottom => Get("Lighting.ColorShift_Bottom");
    public long LightingGradientTop => Get("Lighting.GradientTop");
    public long LightingGradientBottom => Get("Lighting.GradientBottom");

    public long BasePartPrimitive => Get("BasePart.Primitive");
    public long PrimitivePosition => Get("Primitive.Position");
    public long PrimitiveRotation => Get("Primitive.Rotation");
    public long PrimitiveSize => Get("Primitive.Size");
    public long PrimitiveVelocity => Get("Primitive.AssemblyLinearVelocity");

    public long WorkspaceCurrentCamera => Get("Workspace.CurrentCamera");
    public long CameraPosition => Get("Camera.Position");
    public long CameraRotation => Get("Camera.Rotation");
    public long CameraFieldOfView => Get("Camera.FieldOfView");

    /// <summary>The camera's subject (the local Humanoid). Used to identify the
    /// local player without trusting <see cref="PlayerLocalPlayer"/>, which is
    /// read once per root refresh and goes stale when the DataModel swaps.</summary>
    public long CameraCameraSubject => Get("Camera.CameraSubject");

    public long VisualEnginePointer => Get("VisualEngine.Pointer");
    public long VisualEngineDimensions => Get("VisualEngine.Dimensions");
    public long VisualEngineViewMatrix => Get("VisualEngine.ViewMatrix");
    public long VisualEngineFakeDataModel => Get("VisualEngine.FakeDataModel");
}

/// <summary>
/// Parses the two dump shapes in use: the <c>offsets.hpp</c> namespace form and
/// the <c>cheats version-….json</c> map. Both are name → hex RVA.
/// </summary>
public static class CheatOffsetParser
{
    /// <summary><c>[inline|constexpr] uintptr_t Name = 0xHEX;</c></summary>
    private static readonly Regex Declaration = new(
        @"(?:(?:inline|constexpr)\s+)*uintptr_t\s+(\w+)\s*=\s*(0x[0-9A-Fa-f]+)\s*;",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex NamespaceLine = new(
        @"^namespace\s+([A-Za-z_]\w*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex VersionHeader = new(
        @"Roblox\s*Version\s*[:=]\s*""?(version-[0-9A-Za-z]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>
    /// Parse <c>namespace Offsets { namespace Camera { … } }</c> into
    /// <c>Camera.Rotation</c>. The OUTERMOST namespace is dropped: the wrapper
    /// is named "Offsets" in some dumps and something else in others, and the
    /// code asks for <c>Camera.Rotation</c>, not <c>Offsets.Camera.Rotation</c>.
    /// </summary>
    public static Dictionary<string, ulong> ParseHpp(string text)
    {
        var map = new Dictionary<string, ulong>(StringComparer.Ordinal);
        var stack = new List<string>();

        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0)
                continue;

            var ns = NamespaceLine.Match(line);
            if (ns.Success)
            {
                stack.Add(ns.Groups[1].Value);
                continue;
            }

            if (line.StartsWith('}'))
            {
                if (stack.Count > 0)
                    stack.RemoveAt(stack.Count - 1);
                continue;
            }

            var m = Declaration.Match(line);
            if (!m.Success)
                continue;

            string name = m.Groups[1].Value;
            ulong value = Convert.ToUInt64(m.Groups[2].Value, 16);

            // stack[0] is the wrapper; everything after it is the real path.
            var path = stack.Skip(1).ToList();
            path.Add(name);
            map[string.Join(".", path)] = value;
        }

        return map;
    }

    /// <summary>
    /// Parse both JSON shapes in use:
    /// <c>{ "Camera.Rotation": 123 }</c> and the NAMESPACED getvexor shape,
    /// <c>{ "Offsets": { "Camera": { "Rotation": 123 } } }</c>, which becomes
    /// <c>Camera.Rotation</c>. Numbers are decimal RVAs; a string value may be
    /// hex ("0x1C") and is read that way. Metadata scalars at the root ("Dumped
    /// By", "Roblox Version") are not offsets and stay out of the map.
    /// </summary>
    public static Dictionary<string, ulong> ParseJson(string text)
    {
        var map = new Dictionary<string, ulong>(StringComparer.Ordinal);

        try
        {
            // Trailing commas are common in the published per-build dumps
            // ({"metadata": {...},}). Strict JsonDocument.Parse rejects the
            // whole file, which read as "0 entries, not a layout" for the one
            // source that carried the missing keys.
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return map;

            JsonElement table = root;
            // The optional wrapper is one level, and its case varies between
            // dumps ("offsets" here, "Offsets" from getvexor).
            foreach (string wrapper in new[] { "offsets", "Offsets" })
            {
                if (root.TryGetProperty(wrapper, out var nested) &&
                    nested.ValueKind == JsonValueKind.Object)
                {
                    table = nested;
                    break;
                }
            }

            Flatten(table, "", map);
        }
        catch (JsonException)
        {
            map.Clear();                       // an error page is not a table
        }

        return map;
    }

    /// <summary>Walk namespace objects into dotted keys. A nested object is
    /// always a namespace (`Camera` → `Camera.Rotation`), never a value.</summary>
    private static void Flatten(JsonElement element, string prefix,
        Dictionary<string, ulong> into)
    {
        foreach (var prop in element.EnumerateObject())
        {
            string key = prefix.Length == 0 ? prop.Name : prefix + "." + prop.Name;

            if (prop.Value.ValueKind == JsonValueKind.Object)
            {
                Flatten(prop.Value, key, into);
                continue;
            }

            if (TryReadUInt64(prop.Value, out ulong value))
                into[key] = value;
        }
    }

    private static bool TryReadUInt64(JsonElement element, out ulong value)
    {
        value = 0;
        if (element.ValueKind == JsonValueKind.Number &&
            element.TryGetUInt64(out value))
            return true;

        if (element.ValueKind == JsonValueKind.String)
        {
            string s = element.GetString() ?? "";
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return ulong.TryParse(s[2..], System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out value);
            return ulong.TryParse(s, out value);
        }

        return false;
    }

    /// <summary>Parse whichever shape the text is, HPP first.</summary>
    public static Dictionary<string, ulong> Parse(string text)
    {
        var map = ParseHpp(text);
        return map.Count > 0 ? map : ParseJson(text);
    }

    /// <summary>The build a dump claims to be for, when its header says so.</summary>
    public static string? FindVersion(string text)
    {
        var m = VersionHeader.Match(text);
        return m.Success ? m.Groups[1].Value : null;
    }
}
