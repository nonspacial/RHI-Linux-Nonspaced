using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Backup;

namespace RHI.Core.Tests;

/// <summary>
/// Council r2 (blocker 5): a backup that is saved can be restored. The writer uses the restore's own size policy (per file
/// and in all), checks the archive whole before it is published, and a store of RHI's that can't be read (at once or
/// partway) gives a visible failure: nothing is published, the last backup's fingerprint stays, and no good automatic backup
/// is removed for it.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class BackupCompletenessTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-backup-complete-").FullName;
    private readonly RhiFolders _folders;

    public BackupCompletenessTests()
    {
        UiLocalizationService.Apply("en-US");
        _folders = new RhiFolders(Dir("rhi/config"), Dir("rhi/data"), Dir("rhi/state"));
        File.WriteAllText(Path.Combine(_folders.Config, "settings.json"), "{}");
    }

    public void Dispose()
    {
        try
        {
            File.SetUnixFileMode(Path.Combine(_folders.Data, "game_notes.json"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Dir(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
    private string Out => Dir("out");
    private static BackupManifest Manifest() => new() { RhiVersion = "2.9.6.10", CreatedUtc = DateTime.UtcNow };

    // ── The writer ────────────────────────────────────────────────────────────

    [Fact]
    public void AFileLargerThanARestoreTakes_RefusesTheBackup_AndPublishesNothing()
    {
        // A sparse file one byte over the restore's per-file limit (nothing is read: its length refuses it)
        using (var big = File.Create(Path.Combine(_folders.Data, "game_notes.json"))) big.SetLength(BackupSizePolicy.Default.MaxEntryBytes + 1);
        var zip = Path.Combine(Out, "big.rhibackup");

        var error = Assert.Throws<BackupIncompleteException>(() => BackupArchive.Write(zip, Manifest(), _folders, new Dictionary<int, string>()));

        Assert.True(error.TooLarge);
        Assert.Equal("rhi/data/game_notes.json", error.Entry);
        Assert.Empty(Directory.GetFiles(Out));
    }

    [Fact]
    public void TheTotal_IsTheRestoresToo_AndAnArchiveTheWriterTakes_TheRestoreTakes()
    {
        var policy = new BackupSizePolicy(MaxEntryBytes: 64 * 1024, MaxTotalBytes: 100 * 1024);
        File.WriteAllBytes(Path.Combine(_folders.Data, "game_notes.json"), new byte[60 * 1024]);
        var zip = Path.Combine(Out, "fits.rhibackup");
        BackupArchive.Write(zip, Manifest(), _folders, new Dictionary<int, string>(), policy);
        Assert.True(new RhiRestore(new RhiFolders(Dir("b/config"), Dir("b/data"), Dir("b/state"))) { SizePolicy = policy }.Apply(zip).Restored);

        File.WriteAllBytes(Path.Combine(_folders.Data, "game_changes.json"), new byte[60 * 1024]); // 120 KiB in all
        var over = Path.Combine(Out, "over.rhibackup");
        var error = Assert.Throws<BackupIncompleteException>(() => BackupArchive.Write(over, Manifest(), _folders, new Dictionary<int, string>(), policy));

        Assert.True(error.TooLarge);
        Assert.False(File.Exists(over));
    }

    private sealed class FailsPartway(Stream inner, long after) : Stream
    {
        private long _read;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_read >= after) throw new IOException("the drive went away (test)");
            var n = inner.Read(buffer, offset, (int)Math.Min(count, after - _read));
            _read += n;
            return n;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    [Fact]
    public void AReadThatFailsPartwayThroughAStore_PublishesNothing()
    {
        var notes = Path.Combine(_folders.Data, "game_notes.json");
        File.WriteAllBytes(notes, new byte[200 * 1024]);
        var zip = Path.Combine(Out, "partway.rhibackup");

        var error = Assert.Throws<BackupIncompleteException>(() => BackupArchive.Write(zip, Manifest(), _folders, new Dictionary<int, string>(), BackupSizePolicy.Default,
            open: full => full == notes ? new FailsPartway(File.OpenRead(full), 100 * 1024) : File.OpenRead(full)));

        Assert.False(error.TooLarge);
        Assert.Equal("rhi/data/game_notes.json", error.Entry);
        Assert.Empty(Directory.GetFiles(Out));
    }

    [Fact]
    public void AStoreThatCantBeOpened_RefusesTheBackup()
    {
        var notes = Path.Combine(_folders.Data, "game_notes.json");
        File.WriteAllText(notes, "{}");
        File.SetUnixFileMode(notes, 0);
        var zip = Path.Combine(Out, "unreadable.rhibackup");

        var error = Assert.Throws<BackupIncompleteException>(() => BackupArchive.Write(zip, Manifest(), _folders, new Dictionary<int, string>()));

        Assert.Equal("rhi/data/game_notes.json", error.Entry);
        Assert.False(File.Exists(zip));
    }

    [Fact]
    public void AGamesSettingsFileThatCantBeRead_IsLeftOutOfTheBackupAndItsList()
    {
        var game = Dir("games/one");
        File.WriteAllText(Path.Combine(game, "ReShade.ini"), "[GENERAL]\n");
        File.WriteAllText(Path.Combine(game, "relimiter.ini"), "[ReLimiter]\n");
        File.SetUnixFileMode(Path.Combine(game, "relimiter.ini"), 0);
        var manifest = Manifest();
        manifest.Games.Add(new BackupGame { Name = "One", Key = "steam:1", ConfigFiles = ["ReShade.ini", "relimiter.ini"], ConfigFolder = "games/0" });
        var zip = Path.Combine(Out, "game.rhibackup");
        try
        {
            BackupArchive.Write(zip, manifest, _folders, new Dictionary<int, string> { [0] = game });
        }
        finally
        {
            File.SetUnixFileMode(Path.Combine(game, "relimiter.ini"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        Assert.Equal(["ReShade.ini"], BackupArchive.ReadManifest(zip).Games.Single().ConfigFiles);
    }

    // ── The card ──────────────────────────────────────────────────────────────

    private sealed class Shell : IBackupShell
    {
        public OperationCoordinator Gate { get; } = new();
        public IReadOnlyList<BackupLibraryGame> BackupLibrary() => [];
        public OperationScope? BeginBackupOperation(string kind) => Gate.TryBegin(kind, cancellable: false);
        public bool AnyGameRunning() => false;
    }

    [Fact]
    public async Task AnAutomaticBackupThatIsntComplete_SaysSo_KeepsTheFingerprint_AndRemovesNoGoodBackup()
    {
        var now = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);
        var store = new BackupSettingsStore(Path.Combine(_folders.Config, "backup.json"));
        var presenter = new BackupPresenter(new Shell(), store, _folders, () => now);
        var folder = Out;
        store.Update(s => (s.Folder, s.Auto) = (folder, true));
        // Five good automatic backups, the most kept
        for (var i = 0; i < BackupPresenter.AutoBackupsKept; i++)
        {
            var good = Path.Combine(folder, $"{BackupArchive.AutoPrefix}2026120{i + 1}-1000{BackupArchive.Extension}");
            BackupArchive.Write(good, Manifest(), _folders, new Dictionary<int, string>());
            File.SetLastWriteTimeUtc(good, now.AddDays(-10 + i));
        }
        var before = Directory.GetFiles(folder).Order(StringComparer.Ordinal).ToList();
        var hashBefore = store.Load().LastHash;
        string? noticed = null;
        presenter.AutoBackupFailed += text => noticed = text;
        var notes = Path.Combine(_folders.Data, "game_notes.json");
        File.WriteAllText(notes, "{\"changed\":true}");
        File.SetUnixFileMode(notes, 0);

        await presenter.MaybeAutoBackupAsync("test");

        Assert.Equal(before, Directory.GetFiles(folder).Order(StringComparer.Ordinal));
        Assert.Equal(hashBefore, store.Load().LastHash);
        Assert.Null(store.Load().LastBackupUtc);
        Assert.True(presenter.StatusIsError);
        Assert.Equal(UiLocalizationService.Format("Backup.NotComplete", "rhi/data/game_notes.json"), presenter.StatusText);
        Assert.Equal(presenter.StatusText, noticed);
    }

    [Fact]
    public async Task BackUpNow_WithAFileOverTheLimit_SaysWhichAndThatNothingWasSaved()
    {
        var store = new BackupSettingsStore(Path.Combine(_folders.Config, "backup.json"));
        var presenter = new BackupPresenter(new Shell(), store, _folders, () => DateTime.UtcNow);
        var folder = Out;
        store.Update(s => s.Folder = folder);
        using (var big = File.Create(Path.Combine(_folders.Data, "game_notes.json"))) big.SetLength(BackupSizePolicy.Default.MaxEntryBytes + 1);

        await presenter.BackUpNowAsync();

        Assert.True(presenter.StatusIsError);
        Assert.Equal(UiLocalizationService.Format("Backup.TooLarge", "rhi/data/game_notes.json"), presenter.StatusText);
        Assert.Empty(Directory.GetFiles(Out));
    }
}
