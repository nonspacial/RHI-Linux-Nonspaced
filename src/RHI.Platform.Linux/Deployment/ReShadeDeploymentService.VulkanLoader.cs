using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Deployment;

/// <summary>Which Vulkan loader ReShade's layer loads through on a game that ships its own (GitHub #5), for its ⚙.</summary>
/// <param name="UsesRhiLoader">RHI's LunarG loader is in use (the game's is kept as <c>vulkan-1.dll.original</c>).</param>
/// <param name="RhiLoaderVersion">The version of RHI's loader while it is in use, else null.</param>
/// <param name="ChangedOutsideRhi">
/// Fix round 2 S5: the game's <c>vulkan-1.dll</c> is not RHI's loader, the game's own or a newer one of the game's; every
/// change is refused until RHI's loader or the game's own is back.
/// </param>
public sealed record VulkanLoaderChoice(bool UsesRhiLoader, string? RhiLoaderVersion, bool ChangedOutsideRhi = false);

/// <summary>
/// Fix round 1 S2/C2 (GitHub #5): what is in the game's <c>vulkan-1.dll</c> while RHI's record says RHI's loader is there (the
/// game's kept as <c>vulkan-1.dll.original</c>). Steam's Verify integrity puts the game's file back; a game update can bring a
/// newer one of its own.
/// </summary>
internal enum SwitchedLoaderState
{
    /// <summary>RHI's recorded loader.</summary>
    RhiLoader,
    /// <summary>No <c>vulkan-1.dll</c> beside the game.</summary>
    Missing,
    /// <summary>The same file as <c>vulkan-1.dll.original</c>: the game's own loader is back (Steam's Verify, say).</summary>
    GameLoaderBack,
    /// <summary>
    /// A Vulkan loader of the game's bitness whose file version is newer than the kept <c>vulkan-1.dll.original</c>'s: the
    /// game shipped a new one (a game update, say). Fix round 2 S5: newer only, never an older, equal or unreadable one.
    /// </summary>
    GameShippedNewer,
    /// <summary>Anything else (changed outside RHI): never overwritten or deleted, and every change is refused.</summary>
    Unknown,
}

/// <summary>
/// GitHub #5 (pedroribeiro1718), owner's decision: the layer uses a game's own LunarG loader by default; the ReShade ⚙
/// switches to RHI's newer loader (the game's kept as <c>vulkan-1.dll.original</c>) and back. Removing ReShade always puts
/// the game's loader back (<see cref="RemoveAsync"/>: a loader that existed before the install returns from its backup).
/// </summary>
public sealed partial class ReShadeDeploymentService
{
    /// <summary>
    /// ReShade is in <paramref name="game"/> as a host for add-ons: a ReShade DLL under one of its names, a ReShade
    /// <c>ReShade64.asi</c> / <c>ReShade32.asi</c> (Load ReShade as ASI, ShortFuse's auto-config) or RHI's Vulkan layer,
    /// whose ReShade.ini (and so its add-on folder) is beside the game. Files are told apart by ReShade's signature.
    /// w15 r1 S1 (#369) wrote it for Neural Sliders; GitHub #6 (pedroribeiro1718) found ReLimiter refusing The Surge 2's
    /// Vulkan-layer ReShade, so every place an add-on goes asks this: the GitHub add-ons, the Shaders/Add-ons manager, a
    /// dropped add-on, RenoDX and RenoDX Upgrade, GITC Uplift, DLSS5 Tool and the experimental add-ons (fix round 1 C5).
    /// </summary>
    public static bool ReShadeAddonHostFound(DetectedGame game, LinuxDeploymentRecordStore records)
    {
        if (string.IsNullOrWhiteSpace(game.BinaryDirectory) || !Directory.Exists(game.BinaryDirectory)) return false;
        if (GitHubReShadeAddonDeploymentService.HasReShade(game.BinaryDirectory)) return true;
        foreach (var asi in new[] { ProxyDllNames.AsiName(false), ProxyDllNames.AsiName(true) })
            if (FindFileCaseInsensitive(game.BinaryDirectory, asi) is { } path && BinarySignatureInspector.LooksLikeReShade(path))
                return true;
        return ReShadeVulkanLayer.IsLayerRecord(records.Find(game, ManagedComponentKind.ReShade));
    }

    /// <summary>Test seam: runs inside a loader switch right after the game's loader moved (to fail it mid-way).</summary>
    internal Action? AfterGameLoaderMovedForTesting { get; set; }

    /// <summary>
    /// Fix round 1 S3: the one game-wide hold (across RHI windows and rhi-cli, <see cref="LinuxDeploymentRecordStore.TryHoldGame"/>)
    /// that the loader switch, the layer's install and update, and its removal take, so two of them never interleave.
    /// </summary>
    internal const string VulkanLayerHoldPurpose = "reshade-vulkan-layer";

    /// <summary>Takes <see cref="VulkanLayerHoldPurpose"/> for <paramref name="game"/>: the hold, or the refusal when it is taken.</summary>
    private (IDisposable? Hold, ComponentOperationResult? Refusal) HoldVulkanLayer(DetectedGame game)
    {
        try
        {
            return _records.TryHoldGame(game, VulkanLayerHoldPurpose) is { } hold
                ? (hold, null)
                : (null, ComponentOperationResult.Fail(ReShadeVulkanLayer.LayerBusyMessage));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("reshade-vulkan", "The Vulkan layer's game hold could not be taken", ex);
            return (null, ComponentOperationResult.Fail(ReShadeVulkanLayer.LayerBusyMessage));
        }
    }

    /// <summary>
    /// What the game's <c>vulkan-1.dll</c> is while <paramref name="record"/> says RHI's loader is there, or null otherwise.
    /// Fix round 3 S6: a loader or <c>vulkan-1.dll.original</c> that cannot be read is changed outside RHI (logged, never thrown).
    /// </summary>
    internal static SwitchedLoaderState? SwitchedLoaderStateOf(DetectedGame game, LinuxDeploymentRecord record)
    {
        if (!ReShadeVulkanLayer.IsLayerRecord(record) || ReShadeVulkanLayer.RhiLoaderFile(record) is not { ExistedBeforeInstall: true } loader)
            return null;
        if (!File.Exists(loader.Path)) return SwitchedLoaderState.Missing;
        try
        {
            return InspectSwitchedLoader(game, loader);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("reshade-vulkan", "The game's Vulkan loader (or its vulkan-1.dll.original) could not be read; treated as changed outside RHI", ex);
            return SwitchedLoaderState.Unknown;
        }
    }

    private static SwitchedLoaderState InspectSwitchedLoader(DetectedGame game, LinuxDeployedFile loader)
    {
        var current = FileHash.Sha256Hex(loader.Path);
        if (FileHash.HexEquals(current, loader.Sha256)) return SwitchedLoaderState.RhiLoader;
        var backup = loader.Path + TransactionalFileDeploymentService.BackupExtension;
        if (!File.Exists(backup)) return SwitchedLoaderState.Unknown;
        if (FileHash.HexEquals(current, FileHash.Sha256Hex(backup))) return SwitchedLoaderState.GameLoaderBack;
        var architecture = GameArchitecture.Of(game);
        return architecture is PeArchitecture.X86 or PeArchitecture.X64 && VulkanRuntimeProvider.IsLoader(loader.Path, architecture)
               && LoaderVersion(loader.Path) is { } now && LoaderVersion(backup) is { } kept && now > kept
            ? SwitchedLoaderState.GameShippedNewer
            : SwitchedLoaderState.Unknown;
    }

    /// <summary>Fix round 2 S5: a loader's file version (its fixed version, else its FileVersion string), or null when unreadable.</summary>
    private static Version? LoaderVersion(string path)
    {
        if (PeVersionReader.Read(path) is not { } info) return null;
        if (info.FixedFileVersion is { } fixedVersion && fixedVersion > new Version(0, 0, 0, 0)) return fixedVersion;
        return Version.TryParse(info.FileVersion?.Trim(), out var parsed) ? parsed : null;
    }

    /// <summary>
    /// The choice the ReShade ⚙ offers for <paramref name="game"/>, or null: only RHI's Vulkan layer on a game that ships its
    /// own loader (kept, or kept as <c>.original</c> under RHI's), never a native Linux game (fix round 1 C6). It says what is
    /// in the game now: after Steam's Verify or a game update the game's own loader is in use, whatever the record says.
    /// </summary>
    public VulkanLoaderChoice? VulkanLoaderChoiceFor(DetectedGame game)
    {
        if (GameRunners.IsNativeLinux(game)) return null;
        var record = _records.Find(game, ManagedComponentKind.ReShade);
        if (!ReShadeVulkanLayer.IsLayerRecord(record)) return null;
        if (ReShadeVulkanLayer.KeepsGameLoader(record!)) return new VulkanLoaderChoice(false, null);
        return SwitchedLoaderStateOf(game, record!) switch
        {
            null => null,
            SwitchedLoaderState.GameLoaderBack or SwitchedLoaderState.GameShippedNewer => new VulkanLoaderChoice(false, null),
            SwitchedLoaderState.Unknown => new VulkanLoaderChoice(false, null, ChangedOutsideRhi: true), // S5: said, not hidden
            _ => new VulkanLoaderChoice(true, record!.Metadata.GetValueOrDefault(ReShadeVulkanLayer.MetaLoaderVersion)),
        };
    }

    /// <summary>
    /// Switches <paramref name="game"/>'s layer to RHI's LunarG loader (<paramref name="rhiLoader"/> true: the newest, fetched
    /// before anything changes; the game's loader is renamed to <c>vulkan-1.dll.original</c>) or back to the game's own
    /// (RHI's loader goes and the original returns). Journaled; every refusal comes before the first write; held against
    /// another window's switch, install or removal from the first read to the commit (S3).
    /// </summary>
    public async Task<ComponentOperationResult> SetVulkanLoaderAsync(DetectedGame game, bool rhiLoader, CancellationToken cancellationToken = default)
    {
        if (GameRunners.IsNativeLinux(game)) return ComponentOperationResult.Fail(ReShadeVulkanLayer.LoaderSwitchNeedsLayerMessage);
        var (hold, busy) = HoldVulkanLayer(game);
        if (busy is not null) return busy;
        using var held = hold;
        var record = _records.Find(game, ManagedComponentKind.ReShade);
        if (!ReShadeVulkanLayer.IsLayerRecord(record) || string.IsNullOrWhiteSpace(game.BinaryDirectory))
            return ComponentOperationResult.Fail(ReShadeVulkanLayer.LoaderSwitchNeedsLayerMessage);
        if (VulkanLoaderChoiceFor(game) is not { } choice)
            return ComponentOperationResult.Fail(ReShadeVulkanLayer.LoaderSwitchNotOfferedMessage);
        if (choice.ChangedOutsideRhi) return ComponentOperationResult.Fail(ReShadeVulkanLayer.GameLoaderChangedMessage); // S5
        if (choice.UsesRhiLoader == rhiLoader && SwitchedLoaderStateOf(game, record!) is not (SwitchedLoaderState.GameLoaderBack or SwitchedLoaderState.GameShippedNewer))
            return ComponentOperationResult.Ok(ReShadeVulkanLayer.LoaderUnchangedMessage);
        if (_overrides.EditRefusal(game.PrefixPath) is { } wineRunning) return ComponentOperationResult.Fail(wineRunning);
        if (await DeploymentScope.HoldRefusalAsync(_journal, game, ManagedComponentKind.ReShade).ConfigureAwait(false) is { } journalHeld)
            return ComponentOperationResult.Fail(journalHeld);
        var architecture = GameArchitecture.Of(game);
        if (architecture is not (PeArchitecture.X86 or PeArchitecture.X64))
            return ComponentOperationResult.Fail("Could not determine whether the game executable is 32-bit or 64-bit.");

        // S2/C2: the game's own loader is back (Steam's Verify, or a newer one from a game update): the record follows first,
        // and the line says so before the switch's own (fix round 2 S4).
        string? reconciledNote = null;
        if (SwitchedLoaderStateOf(game, record!) is SwitchedLoaderState.GameLoaderBack or SwitchedLoaderState.GameShippedNewer)
        {
            var reconciled = await KeepGameLoaderAsync(game, record!, cancellationToken).ConfigureAwait(false);
            if (!rhiLoader || !reconciled.Success) return reconciled;
            record = _records.Find(game, ManagedComponentKind.ReShade)!;
            reconciledNote = reconciled.Message;
        }
        var switched = rhiLoader
            ? await UseRhiLoaderAsync(game, record!, architecture, cancellationToken).ConfigureAwait(false)
            : await UseGameLoaderAsync(game, record!, cancellationToken).ConfigureAwait(false);
        return reconciledNote is null ? switched : switched with { Message = reconciledNote + " " + switched.Message };
    }

    /// <summary>
    /// S2/C2: the record says RHI's loader, but the game's own loader is in the game (<see cref="SwitchedLoaderState.GameLoaderBack"/>
    /// or <see cref="SwitchedLoaderState.GameShippedNewer"/>): the record moves to the kept-loader state, the file is left as it
    /// is, and <c>vulkan-1.dll.original</c> goes when it is the same file. Fix round 2 S4: after a game update the earlier
    /// loader moves from <c>vulkan-1.dll.original</c> (the place a later switch needs free) to RHI's own
    /// <c>vulkan-1.dll.rhi-earlier</c>, recorded so removal deletes it, and the line says where.
    /// The caller holds <see cref="VulkanLayerHoldPurpose"/>.
    /// </summary>
    private async Task<ComponentOperationResult> KeepGameLoaderAsync(DetectedGame game, LinuxDeploymentRecord record, CancellationToken cancellationToken)
    {
        var state = SwitchedLoaderStateOf(game, record);
        var loader = ReShadeVulkanLayer.RhiLoaderFile(record)!;
        var backup = loader.Path + TransactionalFileDeploymentService.BackupExtension;
        var archive = loader.Path + ReShadeVulkanLayer.EarlierLoaderSuffix;
        // An archive already there goes only while it is RHI's last one (a second game update); anything else is refused.
        // Fix round 4 S7: one RHI cannot read is refused too, before the transaction, never thrown.
        if (state == SwitchedLoaderState.GameShippedNewer && File.Exists(archive))
        {
            if (ReShadeVulkanLayer.EarlierLoaderFile(record) is not { } earlier || !PathIdentity.AreSame(earlier.Path, archive))
                return ComponentOperationResult.Fail(ReShadeVulkanLayer.EarlierLoaderTakenPrefix + archive);
            if (LayerFileHashOrNull(archive) is not { } archiveSha)
                return ComponentOperationResult.Fail(ReShadeVulkanLayer.ModifiedFilePrefix + archive);
            if (!FileHash.HexEquals(archiveSha, earlier.Sha256))
                return ComponentOperationResult.Fail(ReShadeVulkanLayer.EarlierLoaderTakenPrefix + archive);
        }
        return await SwitchLoaderAsync(game, record, $"ReShade Vulkan loader: the game's is back ({game.Name})", async scope =>
        {
            if (state == SwitchedLoaderState.GameLoaderBack)
            {
                await scope.DeleteAsync(backup, cancellationToken).ConfigureAwait(false);
                return KeptLoaderRecord(record, loader.Path);
            }
            await scope.TrackAsync(backup, cancellationToken).ConfigureAwait(false);
            await scope.TrackAsync(archive, cancellationToken).ConfigureAwait(false);
            var sha = await FileHash.Sha256HexAsync(backup, CancellationToken.None).ConfigureAwait(false);
            await scope.DeclareWriteAsync(archive, sha, cancellationToken).ConfigureAwait(false);
            AtomicFile.Rename(backup, archive, overwrite: true);
            var next = KeptLoaderRecord(record, loader.Path);
            next.Files.RemoveAll(file => PathIdentity.AreSame(file.Path, archive));
            next.Files.Add(new LinuxDeployedFile { Path = archive, ExistedBeforeInstall = false, Sha256 = sha });
            return next;
        }, ReShadeVulkanLayer.GameLoaderInUseMessage
           + (state == SwitchedLoaderState.GameLoaderBack ? ReShadeVulkanLayer.GameLoaderBackNote : ReShadeVulkanLayer.GameLoaderNewerNotePrefix + archive + "."),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Fix round 4 S7: the hash of a file of the layer for a check before any write, or null (logged) when it cannot be read;
    /// the caller refuses with <see cref="ReShadeVulkanLayer.ModifiedFilePrefix"/>, never the exception's text.
    /// </summary>
    internal static string? LayerFileHashOrNull(string path)
    {
        try
        {
            return FileHash.Sha256Hex(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("reshade-vulkan", "A file of ReShade's Vulkan layer could not be read; treated as changed outside RHI", ex);
            return null;
        }
    }

    /// <summary><paramref name="record"/> in the kept-loader state: no loader file of RHI's, the marker set, RHI's loader facts gone.</summary>
    private static LinuxDeploymentRecord KeptLoaderRecord(LinuxDeploymentRecord record, string loaderPath)
    {
        var next = LinuxDeploymentRecordStore.Clone(record);
        next.Files.RemoveAll(file => string.Equals(file.Path, loaderPath, StringComparison.Ordinal));
        next.Metadata[ReShadeVulkanLayer.MetaGameLoader] = "1";
        next.Metadata.Remove(ReShadeVulkanLayer.MetaLoaderVersion);
        VerifiedDownload.Forget(next.Metadata, ReShadeVulkanLayer.DownloadPartLoader);
        return next;
    }

    private async Task<ComponentOperationResult> UseRhiLoaderAsync(
        DetectedGame game, LinuxDeploymentRecord record, PeArchitecture architecture, CancellationToken cancellationToken)
    {
        var own = ReShadeVulkanLayer.ForeignLoader(game.BinaryDirectory!, record);
        if (own is null || !VulkanRuntimeProvider.IsLoader(own, architecture))
            return ComponentOperationResult.Fail(ReShadeVulkanLayer.GameLoaderGonePrefix
                + (own ?? Path.Combine(game.BinaryDirectory!, ReShadeVulkanLayer.LoaderFileName)));
        var backup = own + TransactionalFileDeploymentService.BackupExtension;
        if (File.Exists(backup)) return ComponentOperationResult.Fail(ReShadeVulkanLayer.GameLoaderBackupTakenPrefix + backup);

        string version, source;
        VerifiedDownload download;
        try
        {
            version = await VulkanRuntime.LatestVersionAsync(cancellationToken).ConfigureAwait(false);
            (source, download) = await VulkanRuntime.EnsureLoaderAsync(version, architecture, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            AppLog.Warn("reshade-vulkan", "RHI's Vulkan loader could not be fetched for the loader switch", ex);
            return ComponentOperationResult.Fail(ReShadeVulkanLayer.LoaderFetchFailedMessage);
        }

        return await SwitchLoaderAsync(game, record, $"ReShade Vulkan loader: RHI's ({game.Name})", async scope =>
        {
            await scope.TrackAsync(own, cancellationToken).ConfigureAwait(false);
            await scope.TrackAsync(backup, cancellationToken).ConfigureAwait(false);
            await scope.DeclareWriteAsync(backup, await FileHash.Sha256HexAsync(own, CancellationToken.None).ConfigureAwait(false), cancellationToken)
                .ConfigureAwait(false);
            AtomicFile.Rename(own, backup);
            AfterGameLoaderMovedForTesting?.Invoke();
            var sha = await scope.PlaceCopyAsync(source, own, cancellationToken, overwrite: false).ConfigureAwait(false);
            var next = LinuxDeploymentRecordStore.Clone(record);
            next.Files.Insert(Math.Min(2, next.Files.Count), new LinuxDeployedFile { Path = own, ExistedBeforeInstall = true, Sha256 = sha });
            next.Metadata.Remove(ReShadeVulkanLayer.MetaGameLoader);
            next.Metadata[ReShadeVulkanLayer.MetaLoaderVersion] = version;
            download.RecordIn(next.Metadata, ReShadeVulkanLayer.DownloadPartLoader);
            return next;
        }, ReShadeVulkanLayer.RhiLoaderInUsePrefix + version, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ComponentOperationResult> UseGameLoaderAsync(DetectedGame game, LinuxDeploymentRecord record, CancellationToken cancellationToken)
    {
        var loader = ReShadeVulkanLayer.RhiLoaderFile(record)!;
        var backup = loader.Path + TransactionalFileDeploymentService.BackupExtension;
        if (ReShadeVulkanLayer.GameLoaderBackupRefusal(loader) is { } missing) return ComponentOperationResult.Fail(missing);
        if (SwitchedLoaderStateOf(game, record) == SwitchedLoaderState.Unknown)
            return ComponentOperationResult.Fail(ReShadeVulkanLayer.GameLoaderChangedMessage);

        return await SwitchLoaderAsync(game, record, $"ReShade Vulkan loader: the game's ({game.Name})", async scope =>
        {
            await scope.TrackAsync(loader.Path, cancellationToken).ConfigureAwait(false);
            await scope.TrackAsync(backup, cancellationToken).ConfigureAwait(false);
            await scope.DeclareWriteAsync(loader.Path, await FileHash.Sha256HexAsync(backup, CancellationToken.None).ConfigureAwait(false), cancellationToken)
                .ConfigureAwait(false);
            AtomicFile.Rename(backup, loader.Path, overwrite: true);
            AfterGameLoaderMovedForTesting?.Invoke();
            return KeptLoaderRecord(record, loader.Path);
        }, ReShadeVulkanLayer.GameLoaderInUseMessage, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs <paramref name="change"/> in a journaled scope and commits the record it returns, or rolls everything back.</summary>
    private async Task<ComponentOperationResult> SwitchLoaderAsync(
        DetectedGame game, LinuxDeploymentRecord record, string label, Func<DeploymentScope, Task<LinuxDeploymentRecord>> change, string done,
        CancellationToken cancellationToken)
    {
        var (opened, journalRefusal) = await DeploymentScope.BeginAsync(_journal, label, game, ManagedComponentKind.ReShade, cancellationToken).ConfigureAwait(false);
        if (journalRefusal is not null) return ComponentOperationResult.Fail(journalRefusal);
        await using var scope = opened!;
        try
        {
            var next = await change(scope).ConfigureAwait(false);
            _records.Commit([scope.Stamp(next)]);
        }
        catch (Exception ex)
        {
            var settled = await scope.SettleAfterFailureAsync().ConfigureAwait(false);
            if (settled == CommitDecision.Committed) return DeploymentScope.Landed("ReShade", changedFiles: record.BinaryDirectory);
            var rollback = await scope.RollbackAsync().ConfigureAwait(false);
            AppLog.Warn("reshade-vulkan", $"The Vulkan loader switch failed{DeploymentScope.RollbackNote(rollback)}", ex);
            return ComponentOperationResult.Fail(ReShadeVulkanLayer.LoaderSwitchFailedMessage + DeploymentScope.RollbackNote(rollback));
        }
        await scope.CommitAsync().ConfigureAwait(false);
        return ComponentOperationResult.Ok(done);
    }
}
