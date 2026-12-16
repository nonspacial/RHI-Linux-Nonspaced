using System.Diagnostics;
using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #375 (upstream 2.9.5 5ab5bea RhiInstallManifest.Update: a lock around every read-modify-write): RHI keeps what it
/// installed in one ledger file, written by several stores in one process (the app, Update All, DLSS defaults, the Addon
/// Manager) and by every RHI window on the profile (two windows are two processes, InstanceHandoff). Two installs at
/// once must both stay recorded.
/// </summary>
public sealed class DeploymentRecordStoreConcurrencyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"rhi-ledger-race-{Guid.NewGuid():N}");

    public DeploymentRecordStoreConcurrencyTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static LinuxDeploymentRecord Record(string key)
        => new() { GameKey = key, GameName = key, Component = ManagedComponentKind.ReShade };

    private static async Task SaveAtOnceAsync(Func<string, Action<string>> storeFor, int perStore)
    {
        using var start = new ManualResetEventSlim();
        Task Saves(string prefix) => Task.Run(() =>
        {
            var save = storeFor(prefix);
            start.Wait();
            for (var i = 0; i < perStore; i++) save($"{prefix}-{i}");
        });
        var running = new[] { Saves("a"), Saves("b") };
        start.Set();
        await Task.WhenAll(running);
    }

    [Fact]
    public async Task TwoStoresOfTheSameLedger_SavingAtOnce_KeepEveryRecord()
    {
        var path = Path.Combine(_dir, "deployments.json");
        await SaveAtOnceAsync(_ =>
        {
            var store = new LinuxDeploymentRecordStore(path);
            return key => store.Upsert(Record(key));
        }, perStore: 40);

        Assert.Equal(80, new LinuxDeploymentRecordStore(path).All().Select(record => record.GameKey).Distinct().Count());
    }

    [Fact]
    public async Task TwoRhiProcesses_SavingAtOnce_KeepEveryRecord()
    {
        // Each writer is its own process as far as the in-process lock goes (ProcessForTesting); only the flock on the
        // ledger's sidecar, which the kernel holds per open file, keeps them apart, as it does between two RHI windows.
        var path = Path.Combine(_dir, "deployments.json");
        await SaveAtOnceAsync(process =>
        {
            LinuxDeploymentRecordStore.ProcessForTesting.Value = "rhi-window-" + process;
            var store = new LinuxDeploymentRecordStore(path);
            return key => store.Upsert(Record(key));
        }, perStore: 40);

        Assert.Equal(80, new LinuxDeploymentRecordStore(path).All().Select(record => record.GameKey).Distinct().Count());
    }

    internal static Process HoldLock(string lockPath, string seconds)
    {
        var held = Process.Start(new ProcessStartInfo("flock", ["-x", lockPath, "sleep", seconds]) { UseShellExecute = false })!;
        // The child holds it once an exclusive open of ours fails.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            try { using var probe = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { return held; }
            Thread.Sleep(20);
        }
        held.Kill();
        throw new TimeoutException("flock(1) never took the lock");
    }

    [Fact]
    public async Task AnotherProcessHoldingTheLedger_MakesAChangeWait_ThenItLands()
    {
        // A real second process (util-linux flock(1)) holds the ledger's lock: the save waits for it, then writes.
        var path = Path.Combine(_dir, "deployments.json");
        var store = new LinuxDeploymentRecordStore(path);
        store.Upsert(Record("before"));
        using var other = HoldLock(store.LockFilePath, "1.5");

        var save = Task.Run(() => store.Upsert(Record("after")));
        await Task.Delay(500);
        Assert.False(save.IsCompleted); // still waiting for the other process
        await save.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(["after", "before"], new LinuxDeploymentRecordStore(path).All().Select(r => r.GameKey).Order());
    }

    [Fact]
    public void AnotherProcessKeepingTheLedger_TooLong_ChangesNothing_AndSaysWhy()
    {
        var path = Path.Combine(_dir, "deployments.json");
        var store = new LinuxDeploymentRecordStore(path) { LockTimeout = TimeSpan.FromMilliseconds(300) };
        store.Upsert(Record("before"));
        using var other = HoldLock(store.LockFilePath, "10");
        try
        {
            var error = Assert.Throws<IOException>(() => store.Upsert(Record("after")));

            Assert.Equal(LinuxDeploymentRecordStore.LedgerBusyMessage, error.Message);
            Assert.Equal(["before"], new LinuxDeploymentRecordStore(path).All().Select(r => r.GameKey));
        }
        finally
        {
            other.Kill();
        }
    }

    [Fact]
    public void AChange_StartsFromTheFile_NotFromTheCache()
    {
        // Another RHI process rewrote the ledger with the same size in the same file-clock tick: (mtime, size) and this
        // process's write count are as before, so only reading the file under the lock sees its record.
        var path = Path.Combine(_dir, "deployments.json");
        var store = new LinuxDeploymentRecordStore(path);
        store.Upsert(Record("game-a1"));
        Assert.Single(store.All()); // cached
        var stamp = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path, File.ReadAllText(path).Replace("game-a1", "game-b1", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(path, stamp);

        store.Upsert(Record("game-a2"));

        Assert.Equal(["game-a2", "game-b1"], new LinuxDeploymentRecordStore(path).All().Select(r => r.GameKey).Order());
    }
}
