using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Backup;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// Council r2 (Opus 3, Astra 3): a custom OptiScaler build a backup brings (RHI's <c>optiscaler-custom</c> folder, its
/// companion programs included) is held like a restored custom DLL: the shared package provider gives it to no game that
/// hasn't approved those exact bytes, whichever install path asks, and the restore review shows the build it resolved, says
/// it came from the backup, and starts unticked. Real builds, a real restore, the real provider and install.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed partial class OptiScalerCustomBuildTests
{
    private RhiFolders RestoreFolders() => new(Directory.CreateDirectory(Path.Combine(_root, "config")).FullName,
        Directory.CreateDirectory(Path.Combine(_root, "data")).FullName, Directory.CreateDirectory(Path.Combine(_root, "state")).FullName);

    // Another PC's build "Theirs" (a companion program beside it) in a backup; this PC gets it only from the restore.
    private async Task<(OptiScalerCustomBuild Build, RhiFolders Folders, RestoredCustomDlls Holds)> RestoredBuildAsync()
    {
        var folders = RestoreFolders();
        var source = WriteBuild(Path.Combine(_root, "theirs"), os10: true, marker: "theirs");
        Directory.CreateDirectory(Path.Combine(source, "tools"));
        File.WriteAllText(Path.Combine(source, "tools", "Helper.exe"), "MZ companion");
        var imported = (await Import(source, "Theirs")).Build!;
        Assert.True(File.Exists(Path.Combine(imported.Directory, "tools", "Helper.exe")));
        var zip = Path.Combine(_root, "other-pc.rhibackup");
        BackupArchive.Write(zip, new BackupManifest { RhiVersion = "2.9.6.10", CreatedUtc = DateTime.UtcNow }, folders, new Dictionary<int, string>());
        Directory.Delete(Path.Combine(_store.Root, imported.Slug), recursive: true); // a fresh PC
        _store.Reload();

        Assert.True(new RhiRestore(folders).Apply(zip).Restored);
        _store.Reload();
        return (_store.Get(imported.Variant)!, folders, RestoredCustomDlls.ForFolders(folders));
    }

    private OptiScalerDeploymentService Service(LinuxDeploymentRecordStore store, RestoredCustomDlls holds, out OptiScalerPackageProvider provider)
    {
        provider = new OptiScalerPackageProvider(new HttpClient(new LinkHandler()), new ZipExtractor(), Path.Combine(_root, "cache")) { Restored = holds };
        return new OptiScalerDeploymentService(new TransactionalFileDeploymentService(), store, new WineDllOverrideService(), provider);
    }

    [Fact]
    public async Task ARestoredCustomBuild_ReachesNoGame_UntilThatGameApprovesItsExactFiles()
    {
        var (build, _, holds) = await RestoredBuildAsync();
        var (game, store) = Game("held");
        var service = Service(store, holds, out var provider);
        var key = LinuxDeploymentRecordStore.GameKey(game);

        // Every file of the build is held, its companion program too
        var held = holds.HeldBuild(key, build.Slug, build.Directory);
        Assert.Equal(["Helper.exe", "OptiScaler.dll", "OptiScaler.ini", "libxess.dll", "marker.dll"], held.Select(h => h.Name).Order(StringComparer.Ordinal));

        // The install refuses before anything changes; the provider gives it to no caller that names no game
        var refused = await service.InstallAsync(game, build.Variant);
        Assert.False(refused.Success);
        Assert.Contains(OptiScalerPackageProvider.RestoredBuildHeldPrefix + build.Label, refused.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(game.BinaryDirectory!, "dxgi.dll")));
        Assert.Null(store.Find(game, ManagedComponentKind.OptiScaler));
        var unnamed = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetLatestAsync(build.Variant));
        Assert.StartsWith(OptiScalerPackageProvider.RestoredBuildHeldPrefix, unnamed.Message, StringComparison.Ordinal);

        // Approved for this game: it installs here, and only here
        Assert.True(holds.Approve(key, held));
        var installed = await service.InstallAsync(game, build.Variant);
        Assert.True(installed.Success, installed.Message);
        Assert.Contains("theirs", File.ReadAllText(Path.Combine(game.BinaryDirectory!, "marker.dll")));
        var (other, otherStore) = Game("other");
        other.SteamAppId = 4343; // another game
        Assert.NotEqual(key, LinuxDeploymentRecordStore.GameKey(other));
        Assert.False((await Service(otherStore, holds, out _).InstallAsync(other, build.Variant)).Success);
        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetLatestAsync(build.Variant));

        // The user's own bytes put in the build afterwards are theirs: not held
        File.WriteAllText(Path.Combine(build.Directory, "marker.dll"), "mine");
        Assert.DoesNotContain(holds.HeldBuild(null, build.Slug, build.Directory), h => h.Name == "marker.dll");
    }

    // The review's shell: the library, the build the row resolves, and the real approval and install.
    private sealed class ReviewShell(DetectedGame game, OptiScalerVariant variant, RestoredCustomDlls holds, OptiScalerDeploymentService service) : IRestoreShell
    {
        public List<string> Installed { get; } = [];
        public IReadOnlyList<BackupLibraryGame> BackupLibrary() => [];
        public OperationScope? BeginBackupOperation(string kind) => null;
        public bool AnyGameRunning() => false;
        public IReadOnlyList<DetectedGame> LibraryGames => [game];
        public bool IsInstalled(DetectedGame g, ManagedComponentKind kind) => false;
        public (string Label, IReadOnlyList<RestoredCustomDlls.Held> Held)? HeldOptiScalerBuild(DetectedGame g)
            => OptiScalerPackageProvider.HeldRestoredBuild(variant, LinuxDeploymentRecordStore.GameKey(g), holds);
        public bool ApproveRestoredDlls(DetectedGame g, IReadOnlyList<RestoredCustomDlls.Held> held) => holds.Approve(LinuxDeploymentRecordStore.GameKey(g), held);
        public async Task<string?> RestoreInstallAsync(DetectedGame g, ManagedComponentKind kind, CancellationToken cancellationToken)
        {
            var result = await service.InstallAsync(g, variant, cancellationToken);
            if (result.Success) Installed.Add(kind.ToString());
            return result.Success ? null : result.Message;
        }
    }

    private void PlanWithOptiScaler(RhiFolders folders, DetectedGame game)
    {
        // The review's plan (what the backup listed): this game, with OptiScaler installed on the other PC
        var plan = new RestorePlan
        {
            BackupCreatedUtc = DateTime.UtcNow, RhiVersion = "2.9.6.10",
            Games = [new BackupGame { Name = game.Name, Store = game.Source ?? "", Key = RHI.Platform.Linux.Settings.LinuxGameLibraryStore.GameKey(game),
                ConfigFolder = "games/0", Components = [new() { Id = nameof(ManagedComponentKind.OptiScaler) }] }],
        };
        var planFolder = new RhiRestore(folders).PlanFolder;
        Directory.CreateDirectory(planFolder);
        File.WriteAllBytes(Path.Combine(planFolder, "plan.json"), System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(plan));
    }

    [Fact]
    public async Task TheReview_ShowsTheRestoredBuild_FromTheBackup_Unticked_AndATickApprovesAndInstallsIt()
    {
        UiLocalizationService.Apply("en-US");
        var (build, folders, holds) = await RestoredBuildAsync();
        var (game, store) = Game("review");
        var shell = new ReviewShell(game, build.Variant, holds, Service(store, holds, out _));
        PlanWithOptiScaler(folders, game);

        var review = RestoreReview.For(shell, new RhiRestore(folders))!;

        var choice = Assert.Single(Assert.Single(review.Rows).Choices);
        Assert.Equal("OptiScaler: Custom: Theirs, from the backup", choice.Label);
        Assert.True(choice.IsEnabled);
        Assert.False(choice.IsSelected);
        Assert.Contains("came from the backup", choice.Tip);
        Assert.NotEmpty(choice.Held!);

        // Unticked: Restore installs nothing and approves nothing
        var untouched = await review.RunAsync();
        Assert.Empty(untouched.Installed);
        Assert.Empty(shell.Installed);
        Assert.NotEmpty(holds.HeldBuild(LinuxDeploymentRecordStore.GameKey(game), build.Slug, build.Directory));

        // Ticked (a review shown again): approved for this game, then installed through the normal install
        PlanWithOptiScaler(folders, game);
        var again = RestoreReview.For(shell, new RhiRestore(folders))!;
        again.Rows.Single().Choices.Single().IsSelected = true;
        var outcome = await again.RunAsync();
        Assert.Empty(outcome.Failed);
        Assert.Equal(["OptiScaler"], shell.Installed);
        Assert.Contains("theirs", File.ReadAllText(Path.Combine(game.BinaryDirectory!, "marker.dll")));
        Assert.Empty(holds.HeldBuild(LinuxDeploymentRecordStore.GameKey(game), build.Slug, build.Directory));
    }
}
