namespace Zox.Core.Deployment;

/// <summary>One downloadable package from rbxPkgManifest.txt.</summary>
public sealed record RobloxPackage(
    string Name,
    string Signature,   // MD5 of the .zip, and also the cache filename
    long PackedSize,
    long Size)
{
    /// <summary>Filename the .zip is cached under on disk (Bloxstrap uses the
    /// signature, so two packages with identical content share one file).</summary>
    public string CacheFileName => Signature;
}

/// <summary>
/// Parser for rbxPkgManifest.txt — port of Bloxstrap's
/// Models/Manifest/PackageManifest.cs (MIT, Copyright MaximumADHD).
///
/// VERIFIED AGAINST THE LIVE CDN 2026-10-02 — it is PLAIN TEXT, not binary:
///   v0
///   RobloxApp.zip
///   ee01379730057fe6c967687ebef5c0e3     <- signature (MD5) comes SECOND
///   135315213                             <- packed (compressed) bytes
///   172418603                             <- uncompressed bytes
///   ... repeated ...
/// Note PLAN.md previously documented the field order as name/compressed/
/// uncompressed/MD5, which is wrong — MD5 is the second line. Trust this
/// comment over the plan.
/// </summary>
public static class PackageManifest
{
    public const string SupportedVersion = "v0";

    /// <summary>Package that ends the manifest when encountered.</summary>
    private const string LauncherSentinel = "RobloxPlayerLauncher.exe";

    public static List<RobloxPackage> Parse(string? data)
    {
        var packages = new List<RobloxPackage>();
        if (string.IsNullOrWhiteSpace(data))
            return packages;

        using var reader = new StringReader(data);

        string? version = reader.ReadLine();
        if (version != SupportedVersion)
            throw new NotSupportedException(
                $"Unexpected package manifest version: {version} "
                + $"(expected {SupportedVersion}!)");

        // A record is four lines; any blank line ends the manifest. This is
        // verbatim Bloxstrap behaviour and it tolerates trailing newlines.
        while (true)
        {
            string? name = reader.ReadLine();
            string? signature = reader.ReadLine();
            string? rawPacked = reader.ReadLine();
            string? rawSize = reader.ReadLine();

            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(signature)
                || string.IsNullOrEmpty(rawPacked) || string.IsNullOrEmpty(rawSize))
                break;

            if (name == LauncherSentinel)
                break;

            // Bloxstrap uses int.Parse here; long.Parse is strictly more
            // tolerant and RobloxApp is already >100 MB and growing.
            if (!long.TryParse(rawPacked, out long packed)
                || !long.TryParse(rawSize, out long size))
                continue;               // malformed record: skip, keep parsing

            packages.Add(new RobloxPackage(name, signature, packed, size));
        }

        return packages;
    }

    /// <summary>Total packed bytes — the number a progress bar is scaled against.</summary>
    public static long TotalPackedSize(IEnumerable<RobloxPackage> packages)
    {
        long total = 0;
        foreach (var p in packages)
            total += p.PackedSize;
        return total;
    }

    /// <summary>Find one package by exact name.</summary>
    public static RobloxPackage? Find(
        IEnumerable<RobloxPackage> packages, string name) =>
        packages.FirstOrDefault(p =>
            string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
}