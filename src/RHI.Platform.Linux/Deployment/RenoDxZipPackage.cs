using System.IO.Compression;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Deployment;

/// <summary>One file of a RenoDX zip package, extracted to staging: where it goes (relative to the add-on folder).</summary>
internal sealed record RenoDxPackageFile(string RelativePath, string StagedPath);

/// <summary>A RenoDX zip package read into staging: its add-on and the runtime files beside it.</summary>
internal sealed record RenoDxPackage(string AddonName, string AddonStaged, IReadOnlyList<RenoDxPackageFile> Extras);

/// <summary>
/// #357 (upstream 2.9.5 <c>77fba310</c>, <c>RenoDxZipPackage</c>): a RenoDX mod whose snapshot link is a <c>.zip</c> instead of
/// a bare add-on (boostedwarr's Batman: Arkham City: <c>renodx-batmanac.zip</c> = <c>renodx-batmanac.addon32</c>, a 64-bit
/// helper and its PhysX shader cache). The add-on and every runtime file the zip ships go to the add-on folder (paths
/// inside the zip kept), documents are left out. RHI Linux records each file on RenoDX's record, so removal takes exactly
/// them (upstream keeps a <c>.rhi-package.txt</c> list beside the add-on).
/// </summary>
internal static class RenoDxZipPackage
{
    /// <summary>The add-on inside a known zip, when it is not the zip's name with <c>.addon64</c> (upstream's table).</summary>
    private static readonly Dictionary<string, string> KnownAddons = new(StringComparer.OrdinalIgnoreCase)
    {
        ["renodx-batmanac.zip"] = BatmanArkhamCitySetup.AddonName, // Batman: Arkham City is 32-bit
    };

    /// <summary>
    /// Files a package may ship that RHI places (upstream's list). Linux addition: <c>.cache</c>, because Arkham City's mod
    /// ships <c>renodx-batmanac-physx-host64.cache</c>, which its README says goes beside the helper (upstream leaves it out).
    /// </summary>
    private static readonly HashSet<string> RuntimeExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".addon64", ".addon32", ".exe", ".dll", ".json", ".ini", ".fx", ".fxh", ".cache" };

    public const int MaxEntries = 64;

    public static bool IsZip(string? urlOrName)
        => !string.IsNullOrEmpty(urlOrName) && Path.GetExtension(StripQuery(urlOrName)).Equals(".zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>The add-on a zip package installs ("renodx-batmanac.zip" → "renodx-batmanac.addon32").</summary>
    public static string AddonNameFor(string zipFileName)
    {
        var name = Path.GetFileName(StripQuery(zipFileName));
        return KnownAddons.TryGetValue(name, out var addon) ? addon : Path.ChangeExtension(name, ".addon64");
    }

    /// <summary>
    /// Extracts the package into <paramref name="stagingRoot"/> and checks it: exactly one add-on, named as
    /// <see cref="AddonNameFor"/> says and a PE of the game's bitness; every other runtime file inside the add-on folder
    /// once placed (no rooted or <c>..</c> paths), each capped. Throws <see cref="InvalidDataException"/> otherwise.
    /// </summary>
    public static async Task<RenoDxPackage> ExtractAsync(string zipPath, string zipFileName, string stagingRoot, PeArchitecture architecture,
        CancellationToken cancellationToken)
    {
        var expected = AddonNameFor(zipFileName);
        ZipArchive zip;
        try { zip = ZipFile.OpenRead(zipPath); }
        catch (InvalidDataException ex) { throw new InvalidDataException(NotAZipPrefix + zipFileName, ex); }
        using (zip)
        {
            var files = zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name) && RuntimeExtensions.Contains(Path.GetExtension(e.Name))).ToList();
            if (files.Count > MaxEntries) throw new InvalidDataException(TooManyFilesPrefix + zipFileName);
            var addons = files.Where(e => e.Name.EndsWith(".addon64", StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(".addon32", StringComparison.OrdinalIgnoreCase)).ToList();
            if (addons.Count != 1 || !addons[0].Name.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(NoAddonPrefix + zipFileName);
            var addon = addons[0];

            Directory.CreateDirectory(stagingRoot);
            var addonStaged = Path.Combine(stagingRoot, "addon", addon.Name);
            Directory.CreateDirectory(Path.GetDirectoryName(addonStaged)!);
            await ReShadeArchiveExtractor.ExtractEntryOrThrowAsync(addon, addonStaged, TrustedDownloadPolicy.AddonMaxBytes, cancellationToken).ConfigureAwait(false);
            var addonArchitecture = PeArchitectureDetector.Detect(addonStaged);
            if (addonArchitecture != architecture) throw new InvalidDataException(WrongBitnessPrefix + addon.Name);

            var extras = new List<RenoDxPackageFile>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { addon.Name };
            foreach (var entry in files.Where(e => e != addon))
            {
                var relative = SafeRelative(entry.FullName) ?? throw new InvalidDataException(UnsafePathPrefix + entry.FullName);
                if (!seen.Add(relative)) throw new InvalidDataException(UnsafePathPrefix + entry.FullName);
                var staged = Path.Combine(stagingRoot, "files", relative);
                Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
                await ReShadeArchiveExtractor.ExtractEntryOrThrowAsync(entry, staged, TrustedDownloadPolicy.AddonMaxBytes, cancellationToken).ConfigureAwait(false);
                extras.Add(new RenoDxPackageFile(relative, staged));
            }
            return new RenoDxPackage(addon.Name, addonStaged, extras);
        }
    }

    // Fixed messages, values last (PT-BR presentation pairs in UiLocalizationService).
    public const string NotAZipPrefix = "This RenoDX package is not a valid zip: ";
    public const string TooManyFilesPrefix = "This RenoDX package has more files than RHI places: ";
    public const string NoAddonPrefix = "This RenoDX package does not hold the one add-on RHI expects: ";
    public const string WrongBitnessPrefix = "The add-on in this RenoDX package does not match the game's bitness: ";
    public const string UnsafePathPrefix = "This RenoDX package has a file path RHI does not place: ";

    /// <summary>A zip path as a relative path under the add-on folder, or null (rooted, <c>..</c>, a drive, empty).</summary>
    internal static string? SafeRelative(string entryPath)
    {
        var parts = entryPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || entryPath.StartsWith('/') || entryPath.StartsWith('\\')) return null;
        if (parts.Any(part => part is "." or ".." || part.Contains(':'))) return null;
        return Path.Combine(parts);
    }

    private static string StripQuery(string value)
    {
        var at = value.IndexOfAny(['?', '#']);
        return at >= 0 ? value[..at] : value;
    }
}
