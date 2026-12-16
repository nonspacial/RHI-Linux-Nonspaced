using RHI.Core.Models;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// Sol r2 S11/S12 (upstream <c>GetInstalledExtras</c>): the extras of the conflict table found in a game folder where they
/// load from, and only there — so a backup copy elsewhere in the game never blocks an install. For the game's bitness:
/// MFG Unlock and HSF as ReShade add-ons in the active add-on folder (reshade.ini's <c>AddonPath</c>, else beside the exe);
/// OptiScaler, RTX Encore and 20/30 FG Unlock under their DLL names beside the exe, OptiScaler and RTX Encore by their
/// version resource; RTX Encore also as its .asi in an ASI loader's plugins/ or scripts/ folder (Sol r3 S14). Each found extra comes with the file that shows it, so a refusal can name it. DLSS Enabler and
/// Universal MFG Unlocker installed by hand have no detection. Reads the game folder: never on the UI thread.
/// </summary>
public static class ExtrasConflictProbe
{
    public static IReadOnlyDictionary<ManagedComponentKind, string> Detect(DetectedGame game)
    {
        var found = new Dictionary<ManagedComponentKind, string>();
        if (string.IsNullOrWhiteSpace(game.BinaryDirectory) || !Directory.Exists(game.BinaryDirectory)) return found;
        var binaryDir = game.BinaryDirectory;
        var architecture = GameArchitecture.Of(game);
        if (architecture is not (PeArchitecture.X64 or PeArchitecture.X86)) return found;
        var is32 = architecture == PeArchitecture.X86;
        var addonExtension = is32 ? ".addon32" : ".addon64";

        var addonDir = AddonPathFolder.Resolve(binaryDir, game.PrefixPath).Folder;
        foreach (var file in Files(addonDir))
        {
            var name = Path.GetFileName(file);
            if (!name.EndsWith(addonExtension, StringComparison.OrdinalIgnoreCase)) continue; // the other bitness isn't loaded
            if (name.Contains("mfgunlock", StringComparison.OrdinalIgnoreCase) || name.Contains("mfg_unlock", StringComparison.OrdinalIgnoreCase))
                found.TryAdd(ManagedComponentKind.MfgAdaUnlock, file);
            else if (name.Equals(HsfPackage.AddonFor(is32), StringComparison.OrdinalIgnoreCase))
                found.TryAdd(ManagedComponentKind.Hsf, file);
        }

        var besideExe = Files(binaryDir).ToArray();
        string? dlssgIni = null;
        foreach (var file in besideExe)
        {
            var name = Path.GetFileName(file);
            if (name.Equals("dlssg_sm86.ini", StringComparison.OrdinalIgnoreCase)) { dlssgIni = file; continue; }
            if (!name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".asi", StringComparison.OrdinalIgnoreCase)) continue;
            if (PeArchitectureDetector.Detect(file) != architecture) continue; // a DLL of the other bitness doesn't load
            if ((name.Equals("OptiScaler.dll", StringComparison.OrdinalIgnoreCase) || OptiScalerDeploymentService.ProxyNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                && BinarySignatureInspector.LooksLikeOptiScaler(file))
                found.TryAdd(ManagedComponentKind.OptiScaler, file);
            else if (RtxEncoreNames.Canonical(name) is not null && BinarySignatureInspector.LooksLikeRtxEncore(file))
                found.TryAdd(ManagedComponentKind.RtxEncore, file);
        }
        // Sol r3 S14: RTX Encore as rtx-encore.asi in an ASI loader's folders (plugins/, scripts/), where the loader loads it;
        // the only extra of the table that loads as an ASI there. No other subfolder is looked at.
        if (!found.ContainsKey(ManagedComponentKind.RtxEncore))
            foreach (var folder in RtxEncoreNames.AsiFolders)
                foreach (var file in Files(Path.Combine(binaryDir, folder)))
                    if (RtxEncoreNames.IsAsi(Path.GetFileName(file)) && PeArchitectureDetector.Detect(file) == architecture
                        && BinarySignatureInspector.LooksLikeRtxEncore(file))
                    {
                        found.TryAdd(ManagedComponentKind.RtxEncore, file);
                        break;
                    }
        // 20/30 FG Unlock: its ini beside one of its proxy names that is none of the others (ReShade, OptiScaler, RTX Encore).
        if (dlssgIni is not null && besideExe.Any(file => Dlssg2030ProxyNames.Detected.Contains(Path.GetFileName(file), StringComparer.OrdinalIgnoreCase)
                && PeArchitectureDetector.Detect(file) == architecture && !ProxyDllNames.IsReShadeOnDisk(file)
                && !BinarySignatureInspector.LooksLikeOptiScaler(file) && !BinarySignatureInspector.LooksLikeRtxEncore(file)))
            found.TryAdd(ManagedComponentKind.Dlssg2030Unlock, dlssgIni);
        return found;
    }

    private static IEnumerable<string> Files(string folder)
    {
        try { return Directory.Exists(folder) ? Directory.EnumerateFiles(folder).ToArray() : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
