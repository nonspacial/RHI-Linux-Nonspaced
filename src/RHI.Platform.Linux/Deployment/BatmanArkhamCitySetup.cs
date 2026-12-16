using System.Text;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Paths;

namespace RHI.Platform.Linux.Deployment;

/// <summary>One file of AMD's FidelityFX SDK as RHI places it for Batman: Arkham City's mod: SDK path, size, pinned SHA-256.</summary>
public sealed record AmdFidelityFxFile(string Name, string RepoPath, long Size, string Sha256)
{
    public string Url => BatmanArkhamCitySetup.AmdBase + RepoPath;
    public bool IsDll => Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
}

/// <summary>What the Arkham City steps place beside the mod's helper, prepared before any game file changes.</summary>
internal sealed record BatmanArkhamCitySources(
    (string Path, string Version)? Dlss,
    IReadOnlyDictionary<AmdFidelityFxFile, string> Amd,
    IReadOnlyList<string> Notes,
    IReadOnlyDictionary<AmdFidelityFxFile, VerifiedDownload>? AmdDownloads = null);

/// <summary>
/// #357 (upstream 2.9.5 <c>77fba310</c>, <c>BatmanAcSetup</c>): boostedwarr's RenoDX mod for Batman: Arkham City
/// (<c>renodx-batmanac.zip</c>: the 32-bit add-on, a 64-bit helper that runs DLAA / FSR, and its PhysX shader cache).
/// The helper needs, in its own folder (the add-on folder, <c>Binaries/Win32</c>): the newest <c>nvngx_dlss.dll</c> for
/// DLAA (NVIDIA's licence keeps it out of the zip) and AMD FidelityFX SDK v2.4.0's loader and upscaler for FSR (MIT,
/// AMD's licence placed beside them). The launcher options the mod needs (DirectX 11, MSAA and FXAA off, Depth of Field
/// on) are BmLauncher's settings in the game's config, in the Wine prefix's Documents folder here.
/// </summary>
public static class BatmanArkhamCitySetup
{
    public const string AddonName = "renodx-batmanac.addon32";
    public const string HelperExe = "renodx-batmanac-dlaa-host64.exe";
    public const string DlssName = "nvngx_dlss.dll";
    public const string AmdSdkTag = "v2.4.0";
    internal const string AmdBase = "https://raw.githubusercontent.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/v2.4.0/Kits/FidelityFX/";

    /// <summary>The record metadata that marks a RenoDX install as carrying these steps.</summary>
    public const string MetadataKey = "RenoDX.BatmanArkhamCity";

    /// <summary>Upstream's pins (checked again on 16 Dec 2026: same sizes and SHA-256; both DLLs 64-bit).</summary>
    public static readonly IReadOnlyList<AmdFidelityFxFile> AmdFiles =
    [
        new("amd_fidelityfx_loader_dx12.dll", "signedbin/amd_fidelityfx_loader_dx12.dll", 39184,
            "e2191d3c0828be45eb8affd4e3ec0378f2293adc345b772a7170edcf3b021ecb"),
        new("amd_fidelityfx_upscaler_dx12.dll", "signedbin/amd_fidelityfx_upscaler_dx12.dll", 57664272,
            "aad4fccccb29084a655f9a4f9f613bd22c8c03fb4a0f8840148cc6543b4ccace"),
        new("amd_fidelityfx_license.md", "docs/license.md", 65770,
            "32357259b965d6a8001e9e508ba60eda6034027c5923a7d226ffbaff813c2bfb"),
    ];

    // Fixed messages, values last (PT-BR presentation pairs in UiLocalizationService).
    public const string DlssSkippedMessage = "The newest DLSS could not be had, so DLAA falls back to FSR.";
    public const string AmdFailedMessage = "AMD's FSR files could not be downloaded, so FSR is not available (rhi.log says why).";

    /// <summary>r1 C7: the download part each AMD file is recorded under on RenoDX's record (<c>Download.&lt;part&gt;.Sha256</c>).</summary>
    public static readonly IReadOnlyList<(string Part, string Name)> AmdParts =
        [("AmdLoader", "amd_fidelityfx_loader_dx12.dll"), ("AmdUpscaler", "amd_fidelityfx_upscaler_dx12.dll"), ("AmdLicense", "amd_fidelityfx_license.md")];
    public const string KeptUserFilePrefix = "A file that is not RHI's was left as it is: ";
    public const string ConfigNotFoundMessage = "The game's launcher settings were not found: start the game once, then reinstall the mod.";
    public const string ConfigReadOnlyPrefix = "This launcher settings file is read-only and was left alone: ";
    public const string ConfigSetMessage = "The launcher options were set: DirectX 11, MSAA off, FXAA off, Depth of Field on.";
    public const string ConfigEncodingPrefix = "This launcher settings file is not in an encoding RHI can edit without changing other settings, so it was left alone: ";
    public const string LauncherChangedSincePrefix = "This launcher settings file changed since RHI set it, so it was left as it is: ";

    /// <summary>r1 C5: the launcher files RHI changed, with their bytes from before (put back on removal), on RenoDX's record.</summary>
    public const string LauncherMetadataKey = "RenoDX.BatmanLauncher";

    /// <summary>The mod's add-on, under any second-download name.</summary>
    public static bool IsBatmanAddon(string? fileName)
        => !string.IsNullOrEmpty(fileName) && RenoDxAddonFileNames.Canonical(fileName).Equals(AddonName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Batman: Arkham City by any name the game, the manifest or Edit game gives it (the Steam store's "… - Game of the Year
    /// Edition", RHI's database "Batman: Arkham City GOTY"). Arkham Knight, Asylum and Origins are other games.
    /// </summary>
    public static bool IsArkhamCity(DetectedGame game)
        => new[] { game.Name, game.CanonicalManifestName, game.WikiNameOverride }
            .Any(name => RenoDxCatalogService.NormalizeName(name ?? "").StartsWith("batmanarkhamcity", StringComparison.Ordinal));

    // ── FSR files ───────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The cache path of an AMD file.</summary>
    internal static string CachePath(string cacheRoot, AmdFidelityFxFile file) => Path.Combine(cacheRoot, AmdSdkTag, file.Name);

    /// <summary>
    /// Downloads (or reuses) AMD's files, each checked against its pin and the DLLs as 64-bit Windows DLLs (fail-closed,
    /// as Intel's XeSS files). Throws <see cref="InvalidDataException"/> when one cannot be had.
    /// </summary>
    internal static async Task<IReadOnlyDictionary<AmdFidelityFxFile, VerifiedDownload>> EnsureAmdCachedAsync(
        HttpClient http, string cacheRoot, IReadOnlyList<AmdFidelityFxFile> files, CancellationToken cancellationToken)
    {
        var cached = new Dictionary<AmdFidelityFxFile, VerifiedDownload>();
        foreach (var file in files)
        {
            var entry = CachePath(cacheRoot, file);
            try
            {
                cached[file] = await TrustedDownload.EnsureVerifiedAsync(http, file.Url, entry, DownloadSources.AmdFidelityFx, AmdSdkTag, file.Sha256,
                    validate: file.IsDll ? (path, _) => { RequireX64(path, file); return Task.CompletedTask; } : null,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UntrustedDownloadException
                                           or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                throw new InvalidDataException(file.Name + ": " + ex.Message, ex);
            }
        }
        return cached;
    }

    private static void RequireX64(string path, AmdFidelityFxFile file)
    {
        if (PeArchitectureDetector.Detect(path) != PeArchitecture.X64)
            throw new InvalidDataException("not a 64-bit Windows DLL: " + file.Name);
    }

    // ── Launcher settings ───────────────────────────────────────────────────────────────────────────────────────

    private const string SystemSettings = "SystemSettings";

    /// <summary>DirectX 11 renderer, MSAA off, FXAA off (PostProcessAAType 0), Depth of Field on (off skips the colour grade).</summary>
    public static readonly IReadOnlyList<(string Key, string Value)> LauncherSettings =
    [
        ("AllowD3D10", "False"),
        ("AllowD3D11", "True"),
        ("MultisampleMode", "1xMSAA"),
        ("PostProcessAAType", "0"),
        ("DepthOfField", "True"),
    ];

    /// <summary>The two files BmLauncher keeps its choices in; BmEngine.ini also gets <c>MaxMultisamples=1</c> (upstream).</summary>
    public static readonly IReadOnlyList<(string File, bool MaxMultisamples)> LauncherFiles = [("UserEngine.ini", false), ("BmEngine.ini", true)];

    /// <summary>
    /// The game's config folder in its Wine prefix: <c>drive_c/users/&lt;user&gt;/Documents/WB Games/Batman Arkham City
    /// GOTY/BmGame/Config</c> (Proton's <c>steamuser</c> first), or null when the game has not made it yet.
    /// </summary>
    public static string? ConfigFolder(DetectedGame game)
    {
        if (string.IsNullOrWhiteSpace(game.PrefixPath)) return null;
        var users = Path.Combine(game.PrefixPath, "drive_c", "users");
        if (!Directory.Exists(users)) return null;
        IEnumerable<string> userDirs;
        try { userDirs = Directory.EnumerateDirectories(users).ToArray(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("batman-ac", $"Could not list the prefix users in {users}", ex);
            return null;
        }
        foreach (var user in userDirs.OrderByDescending(path => Path.GetFileName(path).Equals("steamuser", StringComparison.OrdinalIgnoreCase))
                     .ThenBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            var folder = Path.Combine(user, "Documents", "WB Games", "Batman Arkham City GOTY", "BmGame", "Config");
            if (Directory.Exists(folder)) return folder;
        }
        return null;
    }

    /// <summary>The settings each launcher file gets.</summary>
    public static IReadOnlyList<(string Key, string Value)> ValuesFor(bool maxMultisamples)
        => maxMultisamples ? [.. LauncherSettings, ("MaxMultisamples", "1")] : LauncherSettings;

    /// <summary>The file's text and its encoding from the byte order mark (UE3 writes UTF-16 LE with one).</summary>
    public static (string Text, Encoding Encoding) Decode(byte[] bytes)
    {
        Encoding encoding =
            bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE ? new UnicodeEncoding(bigEndian: false, byteOrderMark: true)
            : bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF ? new UnicodeEncoding(bigEndian: true, byteOrderMark: true)
            : bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)
            : new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var bom = encoding.GetPreamble().Length;
        return (encoding.GetString(bytes, bom, bytes.Length - bom), encoding);
    }

    /// <summary>
    /// r1 S6: the file's text and encoding read strictly: UTF-16 LE / BE or UTF-8 by their byte order mark, else UTF-8
    /// without one; invalid bytes are never replaced. Null when the bytes are not one of these or do not come back byte for
    /// byte when written again (another encoding, such as Windows-1252, would have other settings changed with the edit).
    /// </summary>
    public static (string Text, Encoding Encoding)? DecodeStrict(byte[] bytes)
    {
        Encoding encoding =
            bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE ? new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true)
            : bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF ? new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true)
            : bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true)
            : new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        try
        {
            var bom = encoding.GetPreamble().Length;
            var text = encoding.GetString(bytes, bom, bytes.Length - bom);
            return Encode(text, encoding).AsSpan().SequenceEqual(bytes) ? (text, encoding) : null;
        }
        catch (Exception ex) when (ex is DecoderFallbackException or EncoderFallbackException or ArgumentException) { return null; }
    }

    /// <summary>
    /// One launcher file RHI changed: its bytes before (base64) and the SHA-256 of what RHI wrote. <paramref name="UserChanged"/>
    /// (Sol r2 C5): the user changed the file between two of RHI's writes, so it is theirs: removal leaves it.
    /// </summary>
    public sealed record LauncherFileState(string Path, string Original, string Written, bool UserChanged = false);

    public static IReadOnlyList<LauncherFileState> ReadLauncherState(LinuxDeploymentRecord? record)
    {
        if (record?.Metadata.GetValueOrDefault(LauncherMetadataKey) is not { Length: > 0 } json) return [];
        try { return System.Text.Json.JsonSerializer.Deserialize<List<LauncherFileState>>(json) ?? []; }
        catch (System.Text.Json.JsonException ex) { AppLog.Warn("batman-ac", "The launcher file state could not be read", ex); return []; }
    }

    /// <summary>The text in <paramref name="encoding"/>, with its byte order mark when it has one.</summary>
    public static byte[] Encode(string text, Encoding encoding) => [.. encoding.GetPreamble(), .. encoding.GetBytes(text)];

    /// <summary>
    /// Upstream's <c>SetInSection</c>: sets keys in the first [<paramref name="section"/>]: replaces each key's line there
    /// (the first one; any case) or inserts missing keys right after the header; appends the section when it is missing.
    /// Every other line, including the same keys in other sections (UE3 repeats them), stays as it is, line endings too.
    /// </summary>
    public static string SetInSection(string text, string section, IReadOnlyList<(string Key, string Value)> values)
    {
        var nl = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var endsWithNewline = text.EndsWith('\n');
        if (endsWithNewline) lines.RemoveAt(lines.Count - 1);

        var header = lines.FindIndex(l => l.Trim().Equals($"[{section}]", StringComparison.OrdinalIgnoreCase));
        if (header < 0)
        {
            if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
            lines.Add($"[{section}]");
            lines.AddRange(values.Select(v => $"{v.Key}={v.Value}"));
        }
        else
        {
            var end = lines.FindIndex(header + 1, l => l.TrimStart().StartsWith('['));
            if (end < 0) end = lines.Count;
            var missing = new List<string>();
            foreach (var (key, value) in values)
            {
                var at = -1;
                for (var i = header + 1; i < end; i++)
                {
                    var eq = lines[i].IndexOf('=');
                    if (eq > 0 && lines[i][..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) { at = i; break; }
                }
                if (at >= 0) lines[at] = $"{key}={value}";
                else missing.Add($"{key}={value}");
            }
            lines.InsertRange(header + 1, missing);
        }
        return string.Join(nl, lines) + (endsWithNewline ? nl : "");
    }

    /// <summary>The launcher files to change, and the notes for those left alone. Read-only and missing files are not changed.</summary>
    internal static (IReadOnlyList<(string Path, byte[] Original, byte[] Bytes)> Writes, IReadOnlyList<string> Notes) PlanLauncherSettings(string? folder)
    {
        var writes = new List<(string, byte[], byte[])>();
        var notes = new List<string>();
        var found = false;
        if (folder is not null)
            foreach (var (file, maxMultisamples) in LauncherFiles)
            {
                var path = Path.Combine(folder, file);
                if (!File.Exists(path)) continue;
                found = true;
                if (!File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserWrite)) { notes.Add(ConfigReadOnlyPrefix + path); continue; }
                var bytes = File.ReadAllBytes(path);
                if (DecodeStrict(bytes) is not var (text, encoding)) { notes.Add(ConfigEncodingPrefix + path); continue; }
                var updated = SetInSection(text, SystemSettings, ValuesFor(maxMultisamples));
                if (updated != text) writes.Add((path, bytes, Encode(updated, encoding)));
            }
        if (!found) notes.Add(ConfigNotFoundMessage);
        else if (writes.Count > 0) notes.Add(ConfigSetMessage);
        return (writes, notes);
    }

    /// <summary>The default cache of AMD's files.</summary>
    internal static string DefaultCacheRoot => Path.Combine(LinuxPaths.RhiCache, "amd-fidelityfx");
}
