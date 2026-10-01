namespace Zox.Core.Flags;

/// <summary>Flag naming helpers — port of PREFIXES/clean_prefix/infer_type from v3.1.</summary>
public static class FlagTypes
{
    public static readonly string[] Prefixes =
    [
        "FFlag", "DFFlag", "SFFlag",
        "FInt", "DFInt", "SFInt",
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
