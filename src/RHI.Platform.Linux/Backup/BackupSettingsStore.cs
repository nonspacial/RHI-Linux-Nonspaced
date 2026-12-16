using System.Text.Json;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Persistence;

namespace RHI.Platform.Linux.Backup;

/// <summary>#322 (upstream 2.9.5 BackupFolder, AutoBackup, LastBackupUtc, LastBackupHash): this PC's backup choices.</summary>
public sealed class BackupSettings
{
    /// <summary>Where backups go (a folder a reinstall won't wipe); empty = none chosen.</summary>
    public string Folder { get; set; } = "";
    /// <summary>Automatic backups: at most once a day, only when something changed, the newest 5 kept.</summary>
    public bool Auto { get; set; }
    public DateTime? LastBackupUtc { get; set; }
    /// <summary>What the last backup held (<see cref="BackupArchive.Fingerprint"/>).</summary>
    public string? LastHash { get; set; }
}

/// <summary>
/// <c>~/.config/rhi-linux/backup.json</c>: <see cref="BackupSettings"/>, in its own file (the Settings dialog rebuilds
/// settings.json from its rows on every save, and a backup never carries where this PC keeps its backups).
/// </summary>
public sealed class BackupSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly JsonFileStore<BackupSettings> _file;
    private readonly object _gate = new();

    public BackupSettingsStore(string? path = null)
        => _file = new JsonFileStore<BackupSettings>(path ?? Path.Combine(LinuxPaths.RhiConfig, "backup.json"), JsonOptions);

    public string FilePath => _file.FilePath;

    public BackupSettings Load()
    {
        lock (_gate) return _file.Load().Value ?? new BackupSettings();
    }

    /// <summary>Changes and saves the choices. Throws <see cref="JsonStoreUnavailableException"/> while the file can't be read.</summary>
    public BackupSettings Update(Action<BackupSettings> change)
    {
        lock (_gate)
        {
            var settings = _file.Load().Value ?? new BackupSettings();
            change(settings);
            _file.Save(settings);
            return settings;
        }
    }
}
