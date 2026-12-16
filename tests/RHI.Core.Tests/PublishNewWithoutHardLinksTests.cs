using RHI.Core.Deployment;
using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

/// <summary>
/// w15/settings-ui-rest round 4 (S1 / C6): <see cref="AtomicFile.PublishNew"/> where the file system has no hard links (a Data folder
/// on FAT / exFAT, FUSE): the file still only ever appears whole: written aside, then renamed in without replacing
/// (renameat2 RENAME_NOREPLACE), or where that isn't there either, renamed in under the first-run lock. A start reading it meanwhile
/// never finds it partial or empty, and exactly one writer publishes. Mutant: the old fallback (an exclusive create of the final name,
/// written in place) lets the reader see it empty or partial here.
/// </summary>
public sealed class PublishNewWithoutHardLinksTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"rhi-publish-{Guid.NewGuid():N}")).FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Theory]
    [InlineData(false)] // renameat2 RENAME_NOREPLACE
    [InlineData(true)] // no renameat2 either: a plain rename, under the first-run lock
    public async Task TwoWritersAndAReader_TheFileIsNeverPartialOrEmpty_AndOneWriterWins(bool noRenameNoReplace)
    {
        var a = Enumerable.Repeat((byte)'a', 6 * 1024 * 1024).ToArray();
        var b = Enumerable.Repeat((byte)'b', 6 * 1024 * 1024).ToArray();
        var lockPath = Path.Combine(_root, "run", FirstRunLock.FileName);
        for (var round = 0; round < 6; round++)
        {
            var path = Path.Combine(_root, "r" + round, "settings.json");
            using var simulated = AtomicFile.SimulateForTesting(noHardLinks: true, noRenameNoReplace: noRenameNoReplace);
            using var start = new Barrier(3);
            var done = 0;
            var seen = new List<string>();
            bool Write(byte[] bytes)
            {
                start.SignalAndWait();
                try
                {
                    using var held = FirstRunLock.Enter(lockPath, TimeSpan.FromSeconds(30)); // what every first-run writer holds
                    return AtomicFile.PublishNew(path, bytes);
                }
                finally { Interlocked.Increment(ref done); }
            }
            var reader = Task.Run(() =>
            {
                start.SignalAndWait();
                while (Volatile.Read(ref done) < 2)
                {
                    byte[] read;
                    try { read = File.ReadAllBytes(path); }
                    catch (FileNotFoundException) { continue; }
                    catch (DirectoryNotFoundException) { continue; }
                    if (!(read.AsSpan().SequenceEqual(a) || read.AsSpan().SequenceEqual(b))) lock (seen) seen.Add($"{read.Length} bytes");
                }
            });
            var writers = await Task.WhenAll(Task.Run(() => Write(a)), Task.Run(() => Write(b)));
            await reader;
            Assert.Empty(seen);
            Assert.Single(writers, won => won);
            Assert.Equal(writers[0] ? a : b, File.ReadAllBytes(path));
            Assert.Equal([path], Directory.GetFiles(Path.GetDirectoryName(path)!)); // no temp file left
        }
    }

    [Fact]
    public void WithoutHardLinks_AFileAlreadyThere_IsLeftByteForByte()
    {
        using var simulated = AtomicFile.SimulateForTesting(noHardLinks: true, noRenameNoReplace: false);
        var path = Path.Combine(_root, "kept", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{\"MainLayout\":\"Classic\"}");
        Assert.False(AtomicFile.PublishNew(path, "{}"u8));
        Assert.Equal("{\"MainLayout\":\"Classic\"}", File.ReadAllText(path));
    }
}
