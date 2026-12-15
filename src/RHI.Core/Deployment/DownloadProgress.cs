namespace RHI.Core.Deployment;

/// <summary>One look at a payload download: its file name, the bytes so far, the announced size, and whether it ended.</summary>
public readonly record struct DownloadProgressReport(string File, long Received, long? Total, bool Finished);

/// <summary>
/// #324 (upstream 2.9.6.3 <c>ModInstallService.UpdateCheckDownloadProgress</c>): lets an update check say what it is waiting for
/// ("downloading renodx-ue-extended.addon64 (12 of 65 MB)"). A sink set with <see cref="ReportTo"/> sees every payload download
/// <see cref="TrustedDownload"/> makes in the same async flow (and the tasks it starts); metadata (release lists) is not
/// reported. Reports are throttled to one per <see cref="ReportEvery"/> bytes plus the last one.
/// </summary>
public static class DownloadProgress
{
    /// <summary>Bytes between two reports of one download (the last one is always reported).</summary>
    public const long ReportEvery = 256 * 1024;

    private static readonly AsyncLocal<Action<DownloadProgressReport>?> Sink = new();

    /// <summary>Reports this flow's payload downloads to <paramref name="sink"/> until disposed (any thread may call it).</summary>
    public static IDisposable ReportTo(Action<DownloadProgressReport> sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        var previous = Sink.Value;
        Sink.Value = sink;
        return new Restore(previous);
    }

    private sealed class Restore(Action<DownloadProgressReport>? previous) : IDisposable
    {
        public void Dispose() => Sink.Value = previous;
    }

    /// <summary>The body with progress reports when a sink is set in this flow; the body itself otherwise.</summary>
    internal static Stream Wrap(Stream body, Uri? requested, long? total)
    {
        if (Sink.Value is not { } sink) return body;
        var name = requested is null ? "" : Path.GetFileName(Uri.UnescapeDataString(requested.AbsolutePath));
        return new ReportingStream(body, name.Length > 0 ? name : requested?.Host ?? "download", total, sink);
    }

    private sealed class ReportingStream(Stream inner, string file, long? total, Action<DownloadProgressReport> sink) : Stream
    {
        private long _received;
        private long _lastReported = -1;
        private bool _finished;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _received; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => Count(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private int Count(int read)
        {
            if (read <= 0)
            {
                Finish();
                return read;
            }
            _received += read;
            if (_lastReported < 0 || _received - _lastReported >= ReportEvery)
            {
                _lastReported = _received;
                Report(false);
            }
            return read;
        }

        private void Finish()
        {
            if (_finished) return;
            _finished = true;
            Report(true);
        }

        private void Report(bool finished)
        {
            try { sink(new DownloadProgressReport(file, _received, total, finished)); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                RHI.Core.Services.AppLog.Warn("download", "A download progress report failed", ex);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Finish();
                inner.Dispose();
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            Finish();
            await inner.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }
}
