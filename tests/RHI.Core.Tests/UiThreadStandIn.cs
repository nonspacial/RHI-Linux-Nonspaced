namespace RHI.Core.Tests;

/// <summary>
/// A one-thread UI stand-in for view-model tests. In the app every view-model continuation runs on Avalonia's UI thread;
/// in a plain test (xUnit's multi-thread context, or none) they run on several threads at once, so two writers can set
/// the status line concurrently, which the app never does. Work given to <see cref="RunAsync{T}"/> runs on this one
/// thread with this context current, so every await inside resumes here, as on the UI thread.
/// </summary>
internal sealed class UiThreadStandIn : SynchronizationContext, IDisposable
{
    private readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
    private readonly Thread _thread;

    public UiThreadStandIn()
    {
        _thread = new Thread(() =>
        {
            SetSynchronizationContext(this);
            foreach (var (callback, state) in _queue.GetConsumingEnumerable()) callback(state);
        }) { IsBackground = true, Name = "test-ui" };
        _thread.Start();
    }

    public int ThreadId => _thread.ManagedThreadId;

    public bool IsCurrent => Environment.CurrentManagedThreadId == ThreadId;

    /// <summary>
    /// Queues <paramref name="d"/> for the stand-in thread. A continuation that arrives after the test disposed the stand-in
    /// (a task the test didn't wait for, finishing late) is dropped: throwing here would be unhandled on a pool thread and
    /// crash the whole test host, aborting every test still to run.
    /// </summary>
    public override void Post(SendOrPostCallback d, object? state)
    {
        try { _queue.Add((d, state)); }
        catch (InvalidOperationException) when (_queue.IsAddingCompleted) { }
    }

    public void Post(Action action) => Post(_ => action(), null);

    public Task<T> RunAsync<T>(Func<Task<T>> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(async _ =>
        {
            try { done.SetResult(await work()); }
            catch (Exception ex) { done.SetException(ex); }
        }, null);
        return done.Task;
    }

    public void Dispose() => _queue.CompleteAdding();
}
