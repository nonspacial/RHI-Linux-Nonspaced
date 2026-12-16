using System.Text;
using RHI.Core.Deployment;

namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// w15 renodx-luma r1 C11: the file steps RenoDX (#357) and Luma (#355) share inside a <see cref="DeploymentScope"/>: moving a
/// recorded file, writing a file the user owns, and asking whether the user changed a file since RHI placed it.
/// </summary>
internal static class RecordedFileSteps
{
    /// <summary>Moves a recorded file (ReShade ⇄ dxgi.dll, a kept <c>.original</c>): both names tracked, the bytes declared at
    /// the new name first; the record's path follows.</summary>
    public static async Task MoveAsync(DeploymentScope scope, LinuxDeployedFile file, string to)
    {
        await scope.TrackAsync(file.Path, CancellationToken.None).ConfigureAwait(false);
        await scope.TrackAsync(to, CancellationToken.None).ConfigureAwait(false);
        await scope.DeclareWriteAsync(to, await FileHash.Sha256HexAsync(file.Path, CancellationToken.None).ConfigureAwait(false), CancellationToken.None).ConfigureAwait(false);
        AtomicFile.Rename(file.Path, to);
        file.Path = to;
    }

    /// <summary>Writes a file the user owns (Luma.toml, Arkham City's launcher files): declared first, replaced if there
    /// (its link and lock rules), else created.</summary>
    public static async Task WriteUserFileAsync(DeploymentScope scope, string path, byte[] bytes)
    {
        await scope.TrackAsync(path, CancellationToken.None).ConfigureAwait(false);
        await scope.DeclareWriteAsync(path, FileHash.Sha256HexOf(bytes), CancellationToken.None).ConfigureAwait(false);
        if (File.Exists(path)) AtomicFile.ReplaceUserFile(path, bytes);
        else AtomicFile.WriteAllBytes(path, bytes);
    }

    /// <inheritdoc cref="WriteUserFileAsync"/>
    public static Task WriteUserTextAsync(DeploymentScope scope, string path, string text)
        => WriteUserFileAsync(scope, path, Encoding.UTF8.GetBytes(text));

    /// <summary>The file differs from the bytes RHI recorded (<paramref name="sha256"/>, default the record's): the user's now.</summary>
    public static async Task<bool> ChangedSinceAsync(string path, string? sha256)
        => !FileHash.HexEquals(await FileHash.Sha256HexAsync(path, CancellationToken.None).ConfigureAwait(false), sha256);

    /// <inheritdoc cref="ChangedSinceAsync(string, string?)"/>
    public static Task<bool> ChangedSinceAsync(LinuxDeployedFile file) => ChangedSinceAsync(file.Path, file.Sha256);
}
