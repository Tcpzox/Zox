namespace Zox.Core.Offsets;

/// <summary>
/// One offset entry from a remote table, showing a flag name and its RVA address.
/// Used by the Offset Table tab to display available flags that can be added.
/// </summary>
public sealed record OffsetEntry
{
    public required string Name { get; init; }
    public required ulong Rva { get; init; }
    public required string Prefix { get; init; }
    public string Suffix => Name.StartsWith(Prefix) ? Name[Prefix.Length..] : Name;
    public required string TypeStr { get; init; }
    public required int Type { get; init; } // 0=bool, 1=int, 2=float, 3=string

    public string OffsetLabel => $"0x{Rva:X}";

    /// <summary>Create an OffsetEntry from a name, inferring prefix and type.</summary>
    public static OffsetEntry Create(string name, ulong rva)
    {
        var (prefix, suffix) = SplitPrefix(name);
        int type = InferType(prefix, suffix);
        return new OffsetEntry
        {
            Name = name,
            Rva = rva,
            Prefix = prefix,
            Type = type,
            TypeStr = TypeLabel(type)
        };
    }

    public static (string prefix, string suffix) SplitPrefix(string name)
    {
        if (name.Length < 4)
        {
            return ("FFlag", name);
        }

        string upperPrefix = name[..4].ToUpperInvariant();
        if (upperPrefix == "FFLG" || upperPrefix == "DFLG" ||
            upperPrefix == "FINT" || upperPrefix == "DFLT" ||
            upperPrefix == "FFLT" || upperPrefix == "DFLT" ||
            upperPrefix == "FSTR" || upperPrefix == "DFLG")
        {
            // Try to find the full prefix
            string prefix = FindPrefix(name);
            return (prefix, name[prefix.Length..]);
        }
        return ("FFlag", name);
    }

    private static string FindPrefix(string name)
    {
        var prefixes = new[] { "FFlag", "DFFlag", "FInt", "DFInt", "FFloat", "DFFloat", "FString", "DFString", "FLog", "DFLog" };
        foreach (var p in prefixes)
        {
            if (name.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                return p;
        }
        return "FFlag";
    }

    public static int InferType(string prefix, string suffix)
    {
        string lower = prefix?.ToLowerInvariant() ?? "";
        if (lower.Contains("flag") || lower.Contains("log")) return 0;  // bool
        if (lower.Contains("int")) return 1;  // int
        if (lower.Contains("float")) return 2;  // float
        return 3;  // string (default)
    }

    public static string TypeLabel(int type) => type switch
    {
        0 => "Bool",
        1 => "Int",
        2 => "Float",
        _ => "String"
    };

    public static string DefaultForType(int type) => type switch
    {
        0 => "false",
        1 => "0",
        2 => "0.0",
        _ => ""
    };

    public static string DefaultForTypeLabel(int type) => type switch
    {
        0 => "false",
        1 => "0",
        2 => "0.0",
        _ => ""
    };
}