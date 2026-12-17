using RHI.CliProtocol;
using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// Council r2 (should 12): rhi-cli's dlss batch-deploy plans the batch from one look at the processes, off the UI thread,
/// and looks at each game again (off the UI thread too) right before writing to it: never a /proc walk per game on the UI
/// thread. A counting probe in the real batch command; "on the UI thread" is the caller's synchronization context.
/// </summary>
public sealed class CliDlssBatchProcessLookTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-dlss-batch-look-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private sealed class Counting : IGameRunningProbe
    {
        public int Snapshots, Singles, OnTheCallersContext;
        public HashSet<string> Running { get; } = [];
        public bool IsRunning(DetectedGame game)
        {
            Interlocked.Increment(ref Singles);
            Count();
            return Running.Contains(game.Name);
        }
        public IReadOnlyList<DetectedGame> RunningOf(IReadOnlyList<DetectedGame> games)
        {
            Interlocked.Increment(ref Snapshots);
            Count();
            return games.Where(g => Running.Contains(g.Name)).ToList();
        }
        private void Count()
        {
            if (SynchronizationContext.Current is not null) Interlocked.Increment(ref OnTheCallersContext);
        }
    }

    [Fact]
    public async Task TheBatch_LooksAtTheProcessesOnce_ThenEachGameRightBeforeItsWrite_NeverOnTheUiThread()
    {
        var games = Enumerable.Range(1, 8).Select(i =>
        {
            var dir = Directory.CreateDirectory(Path.Combine(_root, $"Game {i}")).FullName;
            return new DetectedGame { Name = $"Game {i}", Source = "Manual", InstallPath = dir, BinaryDirectory = dir, ExecutablePath = Path.Combine(dir, "g.exe"), Runner = "Wine" };
        }).ToList();
        var probe = new Counting();
        probe.Running.Add("Game 3");
        using var fx = await ViewModelFixture.StartAsync(games, runningProbe: probe);
        probe.Snapshots = probe.Singles = probe.OnTheCallersContext = 0; // what the start looked at isn't the batch's

        var reply = await RunOnAContextAsync(() => fx.Vm.RunControlRequestAsync(
            new ControlRequest(ControlPipe.ProtocolVersion, "dlss-batch-deploy", Options: new Dictionary<string, string> { ["all"] = "true", ["sr"] = "restore" }),
            CancellationToken.None));

        Assert.True(reply.Ok, reply.Error?.Message);
        Assert.Equal(1, probe.Snapshots);
        Assert.Equal(games.Count - 1, probe.Singles); // the running one is skipped by the plan
        Assert.Equal(0, probe.OnTheCallersContext);
        Assert.Contains("game_running", reply.Result!.ToJsonString(), StringComparison.Ordinal);
    }

    // The UI thread stands in as a single-threaded synchronization context the request starts on.
    private static async Task<T> RunOnAContextAsync<T>(Func<Task<T>> run)
    {
        var context = new SingleThreadContext();
        var done = new TaskCompletionSource<T>();
        context.Post(async _ =>
        {
            try { done.SetResult(await run()); }
            catch (Exception ex) { done.SetException(ex); }
        }, null);
        try { return await done.Task.WaitAsync(TimeSpan.FromSeconds(60)); }
        finally { context.Stop(); }
    }

    private sealed class SingleThreadContext : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback, object?)> _queue = [];
        public SingleThreadContext()
        {
            var thread = new Thread(() =>
            {
                SetSynchronizationContext(this);
                foreach (var (callback, state) in _queue.GetConsumingEnumerable()) callback(state);
            }) { IsBackground = true };
            thread.Start();
        }
        public override void Post(SendOrPostCallback d, object? state)
        {
            try
            {
                _queue.Add((d, state));
                return;
            }
            catch (InvalidOperationException) { } // stopped: what the window would still run later runs on the pool
            ThreadPool.QueueUserWorkItem(_ => d(state));
        }
        public void Stop() => _queue.CompleteAdding();
    }
}
