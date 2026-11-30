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

    /// <summary>Strip the FFlag/FInt/... prefix (longest match wins).</summary>
    public static string CleanPrefix(string name)
    {
        foreach (string p in Prefixes)
        {
            if (name.StartsWith(p, StringComparison.Ordinal))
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
