namespace Zox.Core.Flags;

/// <summary>Flag naming helpers — port of PREFIXES/clean_prefix/infer_type from v3.1.</summary>
public static class FlagTypes
{
    public static readonly string[] Prefixes =
    [
        "FFlag", "DFFlag", "SFFlag",
        "FInt", "DFInt", "SFInt",
        "FFloat", "DFFloat", "SFFloat",
        "FString", "DFString", "SFString",
        "FLog", "DFLog", "SFLog",
    ];

    /// <summary>
    /// True when the name starts with the prefix as a real prefix: the next
    /// character is absent or not a lowercase letter. Without this boundary
    /// "DFInterpolationMaxDelayMSec" was read as DFInt + "erpolation…"
    /// because "DFInterpolation" starts with the letters "DFInt".
    /// </summary>
    private static bool MatchesPrefix(string name, string prefix)
    {
        if (!name.StartsWith(prefix, StringComparison.Ordinal))
            return false;
        return name.Length == prefix.Length || !char.IsLower(name[prefix.Length]);
    }

    /// <summary>Strip the FFlag/FInt/... prefix (longest match wins).</summary>
    public static string CleanPrefix(string name)
    {
        foreach (string p in Prefixes)
        {
            if (MatchesPrefix(name, p))
                return name[p.Length..];
        }
        return name;
    }

    /// <summary>
    /// The type a flag NAME declares, or null when it carries no known prefix.
    ///
    /// The prefix is the authoritative type, not the value: Roblox's own
    /// ClientAppSettings.json carries <c>"FFlagFoo": 1</c> and
    /// <c>"DFIntMinimized": 1.0</c>, and a value-only guess reads those as int
    /// and float — writing four bytes where the engine expects a byte, or vice
    /// versa. FFlag/DFFlag/SFFlag and FLog/DFLog/SFLog are bool (logs are
    /// on/off switches, not text), FInt/DFInt/SFInt are int,
    /// FFloat/DFFloat/SFFloat are float, and FString/DFString/SFString are text.
    /// </summary>
    public static string? TypeForName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        foreach (string p in Prefixes)
        {
            // TypeForName deliberately accepts any case/continuing letter: a
            // lowercase spelling like "FFlaglower" must still be a bool flag.
            if (!name.StartsWith(p, StringComparison.Ordinal))
                continue;

            if (p.EndsWith("Flag", StringComparison.Ordinal)
                || p.EndsWith("Log", StringComparison.Ordinal))
                return "bool";
            if (p.EndsWith("Int", StringComparison.Ordinal))
                return "int";
            if (p.EndsWith("Float", StringComparison.Ordinal))
                return "float";
            return "string";                 // FString / DFString / SFString
        }

        return null;
    }

    /// <summary>
    /// Type inference that trusts the name first and the value second.
    /// Use this anywhere a flag is built from user input; use
    /// <see cref="InferType"/> only for anonymous values.
    /// </summary>
    public static string InferTypeForName(string? name, string? value) =>
        TypeForName(name) ?? InferType(value);

    /// <summary>True when the name carries a prefix Roblox actually reads.</summary>
    public static bool IsKnownFlagName(string? name) => TypeForName(name) is not null;

    /// <summary>
    /// The neutral prefix for a value type, used when a flag name has no
    /// prefix: FFlag for bool, FInt for int, FFloat for float, FString for text.
    /// </summary>
    public static string PrefixForType(string? type, string? value)
    {
        string t = (type ?? "").Trim().ToLowerInvariant();
        if (t is not ("bool" or "int" or "float" or "string"))
            t = InferType(value);
        return t switch
        {
            "bool" => "FFlag",
            "int" => "FInt",
            "float" => "FFloat",
            _ => "FString",
        };
    }

    /// <summary>
    /// Give a flag name a real Roblox prefix when it has none, so a person can
    /// paste or post a bare name like <c>RenderTextureTotalBudgetCount</c>
    /// without knowing which prefix to use. Spaces inside the name are dropped.
    /// A name that already has a prefix keeps it (a lowercase prefix is
    /// corrected to its canonical spelling). A bare prefix alone ("FFlag") is
    /// left as-is so validation can still reject it.
    /// </summary>
    public static string EnsurePrefix(string? name, string? type, string? value)
    {
        string trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0)
            return "";

        string compact = new string(trimmed.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (compact.Length == 0)
            return "";

        foreach (string p in Prefixes)
        {
            if (MatchesPrefix(compact, p))
                return compact;
        }

        foreach (string p in Prefixes)
        {
            if (string.Equals(compact, p, StringComparison.OrdinalIgnoreCase))
                return compact;
            if (!compact.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                continue;
            // A wrong-case spelling like "fflaglower" is still a prefix and is
            // corrected to FFlaglower. A canonical-case prefix whose next
            // letter is lowercase (DFInterpolation...) is part of the word.
            bool canonical = compact.StartsWith(p, StringComparison.Ordinal);
            if (!canonical || compact.Length == p.Length || !char.IsLower(compact[p.Length]))
                return p + compact[p.Length..];
        }

        return PrefixForType(type, value) + compact;
    }

    /// <summary>Guess "bool" / "int" / "float" / "string" from a value string.</summary>
    public static string InferType(string? value)
    {
        string s = (value ?? "").Trim();
        if (bool.TryParse(s, out _))
            return "bool";
        if (int.TryParse(s, out _))
            return "int";
        // hex form like 0x10
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && long.TryParse(s[2..], System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out _))
            return "int";
        if (double.TryParse(s, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double d)
            && !double.IsNaN(d) && !double.IsInfinity(d))
            return "float";
        return "string";
    }
}
