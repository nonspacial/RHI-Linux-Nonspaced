using System.IO.Compression;
using System.Text.Json;
using RHI.Core;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Persistence;

namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// Linux/Wine deployment of upstream RHI's standalone DLSS Enabler extra.
/// The upstream payload ships a version.dll proxy. RHI-Linux extracts and validates the
/// x64 PE, deploys it under one upstream-supported proxy name beside the confirmed Patch
/// Target, applies a per-game Wine native,builtin override, and hash-guards update/removal.
/// It is independent of OptiScaler ownership and remains experimental under Wine/Proton.
/// </summary>
public sealed class StandaloneDlssEnablerDeploymentService
{
    public const string ReleasesApiUrl = "https://api.github.com/repos/RankFTW/rhi-repo/releases?per_page=100";
    public const string ReleasesUrl = "https://github.com/RankFTW/rhi-repo/releases";
    public const string TagPrefix = "DLSS-Enabler-";
    public const string InnerDllName = "version.dll";
    public const string DefaultProxyName = "version.dll";

    // Mirrors upstream RHI DetailPanelBuilder.Extras.cs (DeDllNames).
    public static readonly IReadOnlyList<string> ProxyNames =
        ["version.dll", "dxgi.dll", "winmm.dll", "dbghelp.dll", "psapi.dll", "winhttp.dll"];

    private const string MetaProxyName = "DLSSEnabler.ProxyName";
    private const string MetaTag = "DLSSEnabler.Tag";
    private const string MetaAssetName = "DLSSEnabler.AssetName";
    private const string MetaAssetSha256 = "DLSSEnabler.AssetSha256";
    private const string MetaPayloadSha256 = "DLSSEnabler.PayloadSha256";
    private const string MetaExperimental = "DLSSEnabler.ProtonExperimental";
    private const int MinimumDllSize = 128 * 1024;

    private readonly HttpClient _http;
    private readonly LinuxDeploymentRecordStore _records;
    private readonly WineDllOverrideService _overrides;
    private readonly DeploymentJournal? _journal;
    private readonly StandaloneDlssEnablerPreferenceStore _preferences;

    /// <summary>The per-game store "Repair after move" carries over (Refs #38).</summary>
    internal Settings.IGameStateStore GameState => _preferences;
    private readonly string _cacheRoot;

    public StandaloneDlssEnablerDeploymentService(
        HttpClient http,
        LinuxDeploymentRecordStore records,
        WineDllOverrideService overrides,
        StandaloneDlssEnablerPreferenceStore? preferences = null,
        string? cacheRoot = null,
        DeploymentJournal? journal = null)
    {
        _journal = journal;
        _http = http;
        _records = records;
        _overrides = overrides;
        _preferences = preferences ?? new StandaloneDlssEnablerPreferenceStore();
        _cacheRoot = cacheRoot ?? Path.Combine(LinuxPaths.RhiCache, "dlss-enabler-standalone");
    }

    /// <summary>#362: the journal its ⚙ writes to dlss-enabler.ini go through.</summary>
    internal DeploymentJournal? Journal => _journal;

    public LinuxDeploymentRecord? GetRecord(DetectedGame game)
        => _records.Find(game, ManagedComponentKind.DlssEnablerStandalone);

    public StandaloneDlssEnablerPreferences GetPreferences(DetectedGame game)
    {
        var record = GetRecord(game);
        if (record is not null)
        {
            return new StandaloneDlssEnablerPreferences
            {
                ProxyName = record.Metadata.GetValueOrDefault(MetaProxyName) ?? DefaultProxyName
            }.Normalize();
        }
        return _preferences.Get(game);
    }

    public ComponentOperationResult SetPreferences(DetectedGame game, string proxyName)
    {
        if (GetRecord(game) is not null)
            return ComponentOperationResult.Fail("DLSS Enabler Standalone já está instalado. Remova e reinstale para trocar a DLL proxy.");

        var normalized = NormalizeProxyName(proxyName);
        if (HookedDllNames.Canonical(normalized, ProxyNames) is null) // #284: a Hooked name of an offered name too
            return ComponentOperationResult.Fail($"DLL proxy não suportada pelo DLSS Enabler Standalone: {proxyName}.");

        try { _preferences.Set(game, new StandaloneDlssEnablerPreferences { ProxyName = normalized }); }
        catch (JsonStoreUnavailableException ex) { return ComponentOperationResult.Fail(ex.Message); }
        return ComponentOperationResult.Ok($"DLSS Enabler Standalone: proxy {normalized}.");
    }

    public static string NormalizeProxyName(string? value)
    {
        var name = string.IsNullOrWhiteSpace(value) ? DefaultProxyName : Path.GetFileName(value.Trim());
        return HookedDllNames.Canonical(name, ProxyNames) ?? DefaultProxyName; // #284: XHooked.dll kept
    }

    public static bool IsGameEligible(DetectedGame game)
        => !string.Equals(game.Runner, "Native Linux", StringComparison.OrdinalIgnoreCase)
           && game.HasConfirmedPatchTarget
           && ResolveArchitecture(game) == PeArchitecture.X64
           && !string.IsNullOrWhiteSpace(game.PrefixPath)
           && Directory.Exists(game.PrefixPath)
           && WineRegistryEditor.HasUserHive(game.PrefixPath)
           && ResolveBinaryDirectory(game) is not null;

    public static string EligibilityReason(DetectedGame game)
    {
        if (string.Equals(game.Runner, "Native Linux", StringComparison.OrdinalIgnoreCase))
            return "DLSS Enabler Standalone é um proxy DLL Windows e não se aplica a jogos Linux nativos.";
        if (!game.HasConfirmedPatchTarget)
            return "Selecione primeiro o executável real do jogo em Editar jogo.";
        if (ResolveArchitecture(game) != PeArchitecture.X64)
            return "O pacote standalone atual do DLSS Enabler é tratado como Windows x64 no caminho Linux.";
        if (string.IsNullOrWhiteSpace(game.PrefixPath) || !Directory.Exists(game.PrefixPath) || !WineRegistryEditor.HasUserHive(game.PrefixPath))
            return "Inicie o jogo uma vez para criar/inicializar o prefixo Wine/Proton antes de instalar o DLSS Enabler Standalone.";
        if (ResolveBinaryDirectory(game) is null)
            return "O diretório do executável alvo não pôde ser resolvido.";
        return "Compatível com o modo standalone: Windows x64 + Patch Target confirmado + prefixo Wine/Proton inicializado.";
    }

    public async Task<ComponentOperationResult> InstallAsync(
        DetectedGame game,
        string? proxyName = null,
        CancellationToken cancellationToken = default)
    {
        if (GetRecord(game) is not null)
            return ComponentOperationResult.Fail("DLSS Enabler Standalone já é gerenciado pelo RHI para este jogo.");
        if (!IsGameEligible(game))
            return ComponentOperationResult.Fail(EligibilityReason(game));
        if (_overrides.EditRefusal(game.PrefixPath) is { } wineRunning)
            return ComponentOperationResult.Fail(wineRunning);

        var selectedProxy = NormalizeProxyName(proxyName ?? GetPreferences(game).ProxyName);
        if (HookedDllNames.Canonical(selectedProxy, ProxyNames) is null)
            return ComponentOperationResult.Fail($"Proxy não suportado: {selectedProxy}.");
        var movedOff = ReservedDllNames.IsReserved(game.Name, selectedProxy); // #364: Cyberpunk 2077 keeps CET's and RED4ext's names
        if (movedOff && ReservedDllNames.Avoid(game.Name, selectedProxy, ProxyNames) is null)
            return ComponentOperationResult.Fail(ReservedDllNames.NoFreeNameMessage);
        if (movedOff) selectedProxy = ReservedDllNames.Avoid(game.Name, selectedProxy, ProxyNames)!;
        if (ExtraDllNames.HookedRefusal(_records, game, selectedProxy) is { } notHooked) return ComponentOperationResult.Fail(notHooked); // #284

        // The preference file is written last, after the download, the Wine override and the
        // record: refuse here when it is unreadable instead of rolling all of that back (Refs #57).
        try { _preferences.EnsureWritable(); }
        catch (JsonStoreUnavailableException ex) { return ComponentOperationResult.Fail(ex.Message); }

        var binaryDir = ResolveBinaryDirectory(game)!;
        var targetPath = Path.Combine(binaryDir, selectedProxy);
        if (IsRhiManagedPath(game, targetPath))
            return ComponentOperationResult.Fail($"{selectedProxy} já pertence a outro componente gerenciado pelo RHI. Escolha outro proxy no botão ⚙.");
        if (File.Exists(targetPath))
            return ComponentOperationResult.Fail($"{selectedProxy} já existe e é externo. O RHI não sobrescreve nem adota uma DLL proxy existente; escolha outro nome.");

        DlssEnablerReleaseInfo release;
        string payloadPath;
        try
        {
            release = await ResolveLatestReleaseAsync(cancellationToken).ConfigureAwait(false);
            payloadPath = await EnsureCachedPayloadAsync(release, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return ComponentOperationResult.Fail($"DLSS Enabler Standalone download/validation failed: {ex.Message}");
        }

        string? tempPath = null;
        WineOverrideRecord? wineOverride = null;

        // The Wine override is journaled before it is written (#23): a crash before the record is saved
        // leaves an entry start-up recovery rolls back, never an override nothing owns.
        var (opened, journalRefusal) = await DeploymentScope.BeginAsync(
            _journal, "DLSS Enabler Standalone install: " + game.Name, game, ManagedComponentKind.DlssEnablerStandalone, cancellationToken).ConfigureAwait(false);
        if (journalRefusal is not null) return ComponentOperationResult.Fail(journalRefusal);
        await using var scope = opened!;
        var operation = scope.Operation;
        // Downloaded and validated: from the first change on, the install runs to completion or full rollback.
        cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
        try
        {
            // Verified, fsynced copy beside the target (full re-read hash), placed without replacing anything.
            var staged = await AtomicFile.StageCopyAsync(payloadPath, targetPath, null, null, cancellationToken).ConfigureAwait(false);
            tempPath = staged.Path;
            ValidatePayload(tempPath);
            wineOverride = await _overrides.EnsureNativeBuiltinAsync(operation, game.PrefixPath!, selectedProxy, Path.GetFileName(game.ExecutablePath), cancellationToken).ConfigureAwait(false);
            // Tracked and declared first (#23): a crash before the record is saved removes it at the next start.
            await scope.PlaceStagedAsync(staged, targetPath, cancellationToken, overwrite: false).ConfigureAwait(false);

            var payloadHash = staged.Sha256;
            var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [MetaProxyName] = selectedProxy,
                [MetaTag] = release.Tag,
                [MetaAssetName] = release.AssetName,
                [MetaAssetSha256] = release.AssetSha256 ?? "",
                [MetaPayloadSha256] = payloadHash,
                [MetaExperimental] = "1",
            };
            VerifiedDownload.Record(metadata, payloadHash, !string.IsNullOrWhiteSpace(release.AssetSha256));
            // The preference is saved before the commit point (review w3-journal #3): a failure here still rolls back
            // before the record exists, and nothing after the record can throw into the rollback.
            _preferences.Set(game, new StandaloneDlssEnablerPreferences { ProxyName = selectedProxy });
            _records.Upsert(LinuxDeploymentRecovery.StampOperation(operation, new LinuxDeploymentRecord
            {
                GameKey = LinuxDeploymentRecordStore.GameKey(game),
                GameName = game.Name,
                Component = ManagedComponentKind.DlssEnablerStandalone,
                BinaryDirectory = binaryDir,
                SourceUrl = release.AssetUrl,
                Version = release.Version,
                InstalledAtUtc = DateTime.UtcNow,
                WineOverride = wineOverride,
                Files =
                [
                    new LinuxDeployedFile
                    {
                        Path = targetPath,
                        ExistedBeforeInstall = false,
                        Sha256 = payloadHash,
                        AllowUserChanges = false
                    }
                ],
                Metadata = metadata
            }));
        }
        catch (Exception ex)
        {
            if (tempPath is not null) FileCleanup.TryDelete(tempPath);
            var rollback = await scope.RollbackAsync().ConfigureAwait(false);
            if (rollback.Committed) return DeploymentScope.Landed("DLSS Enabler Standalone", changedFiles: targetPath);
            if (rollback.RolledBack) _overrides.TryRestore(game.PrefixPath, wineOverride);
            return ComponentOperationResult.Fail($"DLSS Enabler Standalone install rolled back: {ex.Message}{DeploymentScope.RollbackNote(rollback)}");
        }
        // The record carries the operation id: it is the commit point. Nothing after it rolls back.
        await scope.CommitAsync().ConfigureAwait(false);
        return ComponentOperationResult.Ok(
            $"DLSS Enabler Standalone {release.Version} instalado como {selectedProxy}. O deploy é independente do OptiScaler; a compatibilidade sob Wine/Proton deve ser confirmada no jogo."
            + (movedOff ? ReservedDllNames.MovedOffPrefix + selectedProxy : ""),
            targetPath);
    }

    public async Task<ComponentOperationResult> RemoveAsync(
        DetectedGame game,
        CancellationToken cancellationToken = default)
    {
        var record = GetRecord(game);
        if (record is null)
            return ComponentOperationResult.Fail("DLSS Enabler Standalone não é gerenciado pelo RHI para este jogo. Instalações externas permanecem protegidas.");

        if (_overrides.EditRefusal(game.PrefixPath) is { } wineRunning)
            return ComponentOperationResult.Fail(wineRunning);

        // w12 closing (B2's rule for this family): a record without its proxy's name is removed by its file list, the way
        // out the check and the update name.
        if (ProxylessRecordRemoval.Applies(record, MetaProxyName))
            return await RemoveWithoutProxyNameAsync(game, record, cancellationToken).ConfigureAwait(false);
        var proxyName = record.Metadata[MetaProxyName];
        var targetPath = Path.Combine(record.BinaryDirectory, proxyName);
        var fileRecord = record.Files.FirstOrDefault(file => PathsEqual(file.Path, targetPath));
        if (fileRecord?.Sha256 is not { Length: > 0 })
            return ComponentOperationResult.Fail("Registro do DLSS Enabler Standalone perdeu o hash de ownership; remoção bloqueada.");

        if (File.Exists(targetPath))
        {
            var current = await FileHash.Sha256HexAsync(targetPath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(current, fileRecord.Sha256, StringComparison.OrdinalIgnoreCase))
                return ComponentOperationResult.Fail($"A DLL gerenciada {proxyName} foi modificada fora do RHI. Remoção bloqueada antes de alterar o override Wine.");
        }

        // Journaled (#23): the record is stamped with the removal's id first; a crash before it is removed puts the proxy
        // and the override back as the record still describes them.
        var (opened, journalRefusal) = await DeploymentScope.BeginRemovalAsync(
            _journal, _records, "DLSS Enabler Standalone removal: " + game.Name, game, ManagedComponentKind.DlssEnablerStandalone, cancellationToken).ConfigureAwait(false);
        if (journalRefusal is not null) return ComponentOperationResult.Fail(journalRefusal);
        await using var scope = opened!;
        WineOverrideRestoreResult? overrideRestore = null;
        // Cancel is honoured only before the first change; from here the removal runs to the end or rolls back.
        cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
        try
        {
            await scope.DeleteAsync(targetPath, cancellationToken).ConfigureAwait(false);
            overrideRestore = await _overrides.RestoreAsync(scope.Operation, game.PrefixPath!, record.WineOverride, cancellationToken).ConfigureAwait(false);
            _records.Remove(game, ManagedComponentKind.DlssEnablerStandalone);
        }
        catch (Exception ex)
        {
            // Files back from the scope's verified copies; RHI's value back only where this removal restored it (a later
            // value stays, #30); the record kept so the restored files stay owned.
            var rollback = await scope.RollbackRemovalAsync(_records, game, record, "dlss-enabler").ConfigureAwait(false);
            if (rollback.Committed) return DeploymentScope.Landed("DLSS Enabler Standalone", removal: true);
            if (rollback.RolledBack && overrideRestore?.Outcome == WineOverrideRestoreOutcome.Restored)
                _overrides.TryReapply(game.PrefixPath, record.WineOverride);
            return ComponentOperationResult.Fail($"DLSS Enabler Standalone removal failed and was rolled back as far as possible: {ex.Message}{DeploymentScope.RollbackNote(rollback)}");
        }
        // The record is gone: the commit point.
        await scope.CommitAsync().ConfigureAwait(false);
        return ComponentOperationResult.Ok("DLSS Enabler Standalone removido e o override Wine anterior foi restaurado."
            + WineDllOverrideService.KeptValueNotes(overrideRestore));
    }

    /// <summary>
    /// w12 closing (B2's rule, <see cref="ProxylessRecordRemoval"/>): Remove for a record without its proxy's name. After the
    /// game's hold check, every listed file in the record's binary folder that still holds RHI's bytes goes, the recorded
    /// override is restored, the record is dropped, and the files left behind are named. Same journaled removal as
    /// <see cref="RemoveAsync"/>.
    /// </summary>
    private async Task<ComponentOperationResult> RemoveWithoutProxyNameAsync(
        DetectedGame game, LinuxDeploymentRecord record, CancellationToken cancellationToken)
    {
        if (await DeploymentScope.HoldRefusalAsync(_journal, game, ManagedComponentKind.DlssEnablerStandalone).ConfigureAwait(false) is { } held)
            return ComponentOperationResult.Fail(held);
        var plan = await ProxylessRecordRemoval.PlanAsync(record, cancellationToken).ConfigureAwait(false);

        var (opened, journalRefusal) = await DeploymentScope.BeginRemovalAsync(
            _journal, _records, "DLSS Enabler Standalone removal: " + game.Name, game, ManagedComponentKind.DlssEnablerStandalone, cancellationToken).ConfigureAwait(false);
        if (journalRefusal is not null) return ComponentOperationResult.Fail(journalRefusal);
        await using var scope = opened!;
        WineOverrideRestoreResult? overrideRestore = null;
        cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
        try
        {
            foreach (var path in plan.Delete)
                await scope.DeleteAsync(path, cancellationToken).ConfigureAwait(false);
            overrideRestore = await _overrides.RestoreAsync(scope.Operation, game.PrefixPath!, record.WineOverride, cancellationToken).ConfigureAwait(false);
            _records.Remove(game, ManagedComponentKind.DlssEnablerStandalone);
        }
        catch (Exception ex)
        {
            var rollback = await scope.RollbackRemovalAsync(_records, game, record, "dlss-enabler").ConfigureAwait(false);
            if (rollback.Committed) return DeploymentScope.Landed("DLSS Enabler Standalone", removal: true);
            if (rollback.RolledBack && overrideRestore?.Outcome == WineOverrideRestoreOutcome.Restored)
                _overrides.TryReapply(game.PrefixPath, record.WineOverride);
            return ComponentOperationResult.Fail($"DLSS Enabler Standalone removal failed and was rolled back as far as possible: {ex.Message}{DeploymentScope.RollbackNote(rollback)}");
        }
        await scope.CommitAsync().ConfigureAwait(false);
        return ComponentOperationResult.Ok(ProxylessRecordRemoval.Message("DLSS Enabler Standalone", plan.Left, WineDllOverrideService.KeptValueNotes(overrideRestore)));
    }

    public async Task<DlssEnablerUpdateStatus> CheckLatestAsync(
        DetectedGame game,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var latest = await ResolveLatestReleaseAsync(cancellationToken).ConfigureAwait(false);
            var record = GetRecord(game);
            var current = record?.Version;
            var hasUpdate = record is not null && !string.Equals(current, latest.Version, StringComparison.OrdinalIgnoreCase);
            return new(true, current, latest.Version, hasUpdate,
                record is null
                    ? $"Último DLSS Enabler Standalone upstream: {latest.Version}."
                    : hasUpdate
                        ? $"Atualização disponível: {current ?? "desconhecida"} → {latest.Version}."
                        : $"DLSS Enabler Standalone {current ?? latest.Version} está atualizado.");
        }
        catch (Exception ex)
        {
            return new(false, GetRecord(game)?.Version, null, false, $"Falha ao verificar DLSS Enabler Standalone: {ex.Message}");
        }
    }

    public async Task<ComponentOperationResult> UpdateAsync(
        DetectedGame game,
        CancellationToken cancellationToken = default)
    {
        var record = GetRecord(game);
        if (record is null)
            return ComponentOperationResult.Fail("DLSS Enabler Standalone não é gerenciado pelo RHI para este jogo.");

        // w12 closing: the one line for a record without its proxy's name, with its way out (Remove, then Install).
        var proxyName = record.Metadata.GetValueOrDefault(MetaProxyName);
        if (string.IsNullOrWhiteSpace(proxyName))
            return ComponentOperationResult.Fail(ManagedUpdateFileGuard.MissingProxyNameMessage);
        var targetPath = Path.Combine(record.BinaryDirectory, proxyName);
        var fileRecord = record.Files.FirstOrDefault(file => PathsEqual(file.Path, targetPath));
        if (fileRecord?.Sha256 is not { Length: > 0 })
            return ComponentOperationResult.Fail("Ownership hash do DLSS Enabler Standalone está ausente; update bloqueado.");
        if (!File.Exists(targetPath))
            return ComponentOperationResult.Fail("A DLL gerenciada do DLSS Enabler Standalone não existe mais; update não recriará um slot perdido silenciosamente.");

        var currentHash = await FileHash.Sha256HexAsync(targetPath, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(currentHash, fileRecord.Sha256, StringComparison.OrdinalIgnoreCase))
            return ComponentOperationResult.Fail("A DLL gerenciada do DLSS Enabler Standalone foi modificada externamente; update bloqueado.");

        DlssEnablerReleaseInfo latest;
        string payloadPath;
        try
        {
            latest = await ResolveLatestReleaseAsync(cancellationToken).ConfigureAwait(false);
            if (string.Equals(record.Version, latest.Version, StringComparison.OrdinalIgnoreCase))
                return ComponentOperationResult.Ok($"DLSS Enabler Standalone {record.Version} já está atualizado.");
            payloadPath = await EnsureCachedPayloadAsync(latest, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return ComponentOperationResult.Fail($"DLSS Enabler Standalone update check/download failed: {ex.Message}");
        }

        var (opened, journalRefusal) = await DeploymentScope.BeginAsync(
            _journal, "DLSS Enabler Standalone update: " + game.Name, game, ManagedComponentKind.DlssEnablerStandalone, cancellationToken).ConfigureAwait(false);
        if (journalRefusal is not null) return ComponentOperationResult.Fail(journalRefusal);
        await using var scope = opened!;
        string? staged = null;
        cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
        try
        {
            var stagedCopy = await AtomicFile.StageCopyAsync(payloadPath, targetPath, null, null, cancellationToken).ConfigureAwait(false);
            staged = stagedCopy.Path;
            ValidatePayload(staged);
            // Tracked with a verified copy of the previous DLL first: a failure (or a crash before the record is saved)
            // puts it back.
            await scope.PlaceStagedAsync(stagedCopy, targetPath, cancellationToken).ConfigureAwait(false);
            var newHash = stagedCopy.Sha256;

            fileRecord.Sha256 = newHash;
            record.Version = latest.Version;
            record.SourceUrl = latest.AssetUrl;
            record.InstalledAtUtc = DateTime.UtcNow;
            record.Metadata[MetaTag] = latest.Tag;
            record.Metadata[MetaAssetName] = latest.AssetName;
            record.Metadata[MetaAssetSha256] = latest.AssetSha256 ?? "";
            record.Metadata[MetaPayloadSha256] = newHash;
            VerifiedDownload.Record(record.Metadata, newHash, !string.IsNullOrWhiteSpace(latest.AssetSha256));
            _records.Upsert(scope.Stamp(record));
        }
        catch (Exception ex)
        {
            if (staged is not null) FileCleanup.TryDelete(staged);
            // The previous DLL goes back from the scope's verified copy; a copy that cannot be put back is kept and named.
            var rollback = await scope.RollbackAsync().ConfigureAwait(false);
            if (rollback.Committed) return DeploymentScope.Landed("DLSS Enabler Standalone", changedFiles: targetPath);
            return ComponentOperationResult.Fail($"DLSS Enabler Standalone update failed and was rolled back as far as possible: {ex.Message}{DeploymentScope.RollbackNote(rollback)}");
        }
        await scope.CommitAsync().ConfigureAwait(false);
        return ComponentOperationResult.Ok($"DLSS Enabler Standalone atualizado para {latest.Version}; proxy {proxyName} preservado.", targetPath);
    }

    public async Task<ManagedUpdateCheck> CheckManagedUpdateAsync(
        DetectedGame game,
        CancellationToken cancellationToken = default)
    {
        var record = GetRecord(game);
        if (record is null)
            return new ManagedUpdateCheck(false, false, "DLSS Enabler Standalone is not RHI-managed.");
        // w12 closing: a record without its proxy's name cannot be updated (UpdateAsync refuses it): could not check, with
        // the way out, never a planned update that fails on every pass.
        if (ProxylessRecordRemoval.Applies(record, MetaProxyName))
            return new ManagedUpdateCheck(true, false, ManagedUpdateFileGuard.MissingProxyNameMessage, record.Version, CouldNotCheck: true, LocalReason: true);
        var status = await CheckLatestAsync(game, cancellationToken).ConfigureAwait(false);
        return new ManagedUpdateCheck(true, status.Success && status.HasUpdate, status.Message, status.InstalledVersion, status.LatestVersion,
            CouldNotCheck: !status.Success);
    }

    internal async Task<DlssEnablerReleaseInfo> ResolveLatestReleaseAsync(CancellationToken cancellationToken)
    {
        var json = await TrustedDownload.GetStringAsync(_http, ReleasesApiUrl, DownloadSources.GitHubApi, "application/vnd.github+json", cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("rhi-repo release API returned an unexpected JSON shape.");

        var candidates = new List<(DlssEnablerReleaseInfo Info, Version Parsed)>();
        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) continue;
            if (release.TryGetProperty("prerelease", out var prerelease) && prerelease.ValueKind == JsonValueKind.True) continue;
            if (!release.TryGetProperty("tag_name", out var tagElement)) continue;
            var tag = tagElement.GetString();
            if (string.IsNullOrWhiteSpace(tag) || !tag.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase)) continue;
            var versionText = tag[TagPrefix.Length..].Trim();
            if (!Version.TryParse(versionText, out var parsed)) continue;

            string? assetName = null;
            string? assetUrl = null;
            string? assetSha = null;
            if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var isZip = name.Equals($"{TagPrefix}{versionText}.zip", StringComparison.OrdinalIgnoreCase)
                                || (name.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase) && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
                    var isDirect = name.Equals(InnerDllName, StringComparison.OrdinalIgnoreCase);
                    if (!isZip && !isDirect) continue;
                    assetName = name;
                    assetUrl = asset.TryGetProperty("browser_download_url", out var urlEl) ? urlEl.GetString() : null;
                    var digest = asset.TryGetProperty("digest", out var digestEl) ? digestEl.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(digest) && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                        assetSha = digest["sha256:".Length..].Trim().ToLowerInvariant();
                    if (!string.IsNullOrWhiteSpace(assetUrl)) break;
                }
            }
            if (string.IsNullOrWhiteSpace(assetName) || string.IsNullOrWhiteSpace(assetUrl)) continue;
            candidates.Add((new DlssEnablerReleaseInfo(versionText, tag, assetName, assetUrl, assetSha), parsed));
        }

        if (candidates.Count == 0)
            throw new InvalidDataException("No DLSS-Enabler release with a usable ZIP/version.dll asset was found in rhi-repo.");
        return candidates.OrderByDescending(candidate => candidate.Parsed).First().Info;
    }

    internal async Task<(DlssEnablerReleaseInfo Release, string PayloadPath)> EnsureLatestPayloadForOptiScalerAsync(
        CancellationToken cancellationToken = default)
    {
        var release = await ResolveLatestReleaseAsync(cancellationToken).ConfigureAwait(false);
        var payload = await EnsureCachedPayloadAsync(release, cancellationToken).ConfigureAwait(false);
        return (release, payload);
    }

    internal async Task<string> EnsureCachedPayloadAsync(DlssEnablerReleaseInfo release, CancellationToken cancellationToken)
    {
        var versionDir = Path.Combine(_cacheRoot, SanitizePathSegment(release.Version));
        var dllPath = Path.Combine(versionDir, InnerDllName);
        Directory.CreateDirectory(versionDir);
        if (File.Exists(dllPath))
        {
            try
            {
                // Reuse only a DLL stamped at download time for this release asset (#142); a file
                // that reached the cache any other way is downloaded again, never deployed.
                if (!CacheStamp.IsValid(dllPath, release.AssetUrl, release.Version, release.AssetSha256))
                    throw new InvalidDataException("Cached payload has no valid download stamp.");
                ValidatePayload(dllPath);
                return dllPath;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                CacheStamp.Invalidate(dllPath);
                FileCleanup.TryDelete(dllPath);
            }
        }

        // Downloaded under the RHI-repository host policy and checked against GitHub's digest when published
        // (fail-open without one, as upstream: the SHA-256 is recorded in the stamp and rhi.log, #26).
        using (var download = await TrustedDownload.DownloadToTempAsync(
                   _http, release.AssetUrl, Path.Combine(versionDir, release.AssetName), DownloadSources.RhiRepository,
                   release.AssetSha256, cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            if (release.AssetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var zip = ZipFile.OpenRead(download.Path);
                var entries = zip.Entries
                    .Where(entry => entry.Name.Equals(InnerDllName, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                if (entries.Length != 1)
                    throw new InvalidDataException(entries.Length == 0
                        ? $"{InnerDllName} was not found in the DLSS Enabler archive."
                        : $"DLSS Enabler archive contains multiple ambiguous {InnerDllName} entries.");
                // Checked extraction (declared-size cap, fixed mode, length + CRC-32); never ExtractToFile (Refs #42).
                await ReShadeArchiveExtractor.ExtractEntryOrThrowAsync(entries[0], dllPath, TrustedDownloadPolicy.AddonMaxBytes, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                ValidatePayload(download.Path);
                download.MoveTo(dllPath);
            }
            if (string.IsNullOrWhiteSpace(release.AssetSha256))
                TrustedDownload.NoteAcceptedWithoutDigest(DownloadSources.RhiRepository, release.AssetUrl, download.Sha256);
        }

        try { ValidatePayload(dllPath); }
        catch
        {
            FileCleanup.TryDelete(dllPath);
            throw;
        }
        CacheStamp.Write(dllPath, release.AssetUrl, release.Version, release.AssetSha256);
        return dllPath;
    }

    internal static void ValidatePayload(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("DLSS Enabler payload was not downloaded.", path);
        var length = new FileInfo(path).Length;
        if (length < MinimumDllSize)
            throw new InvalidDataException($"DLSS Enabler payload is implausibly small ({length} bytes).");
        if (PeArchitectureDetector.Detect(path) != PeArchitecture.X64)
            throw new InvalidDataException("DLSS Enabler standalone payload is not a Windows x64 PE DLL.");
    }

    internal static PeArchitecture ResolveArchitecture(DetectedGame game) => GameArchitecture.Of(game);

    internal static string? ResolveBinaryDirectory(DetectedGame game)
    {
        if (!string.IsNullOrWhiteSpace(game.BinaryDirectory) && Directory.Exists(game.BinaryDirectory))
            return Path.GetFullPath(game.BinaryDirectory);
        if (!string.IsNullOrWhiteSpace(game.ExecutablePath) && File.Exists(game.ExecutablePath))
            return Path.GetDirectoryName(Path.GetFullPath(game.ExecutablePath));
        return null;
    }

    private bool IsRhiManagedPath(DetectedGame game, string path)
    {
        var full = Path.GetFullPath(path);
        foreach (var record in _records.FindAll(game))
        {
            if (record.Component == ManagedComponentKind.DlssEnablerStandalone) continue;
            if (record.Files.Any(file => PathsEqual(file.Path, full))) return true;
        }
        return false;
    }

    private static string SanitizePathSegment(string value)
        => string.Concat(value.Select(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_' ? ch : '_'));

    private static bool PathsEqual(string left, string right)
    {
        try { return Path.GetFullPath(left).Equals(Path.GetFullPath(right), StringComparison.Ordinal); }
        catch { return string.Equals(left, right, StringComparison.Ordinal); }
    }
}

public sealed record DlssEnablerReleaseInfo(
    string Version,
    string Tag,
    string AssetName,
    string AssetUrl,
    string? AssetSha256);

public sealed record DlssEnablerUpdateStatus(
    bool Success,
    string? InstalledVersion,
    string? LatestVersion,
    bool HasUpdate,
    string Message);
