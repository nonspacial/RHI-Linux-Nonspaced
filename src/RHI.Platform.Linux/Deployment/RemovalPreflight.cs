namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// w15/library review round 4 (S13, #341): checks a remover runs before its first write, so a refusal comes before
/// anything changed and an uninstall's dry run (stopped at the first write) sees it.
/// </summary>
internal static class RemovalPreflight
{
    /// <summary>
    /// The refusal resolving a user file's write target gives (a link its policy refuses, an unreadable link), or null:
    /// <paramref name="resolve"/> is the very resolution the removal makes later (e.g.
    /// <see cref="ReShadeIniManager.ResolveWriteTarget"/>), so the answer is the same. The folder of the file it resolves
    /// to must also take a new file (the removal's copy of it and the write's temp file go there).
    /// </summary>
    internal static string? LinkRefusal(Func<string> resolve)
    {
        try
        {
            var target = resolve();
            return Path.GetDirectoryName(Path.GetFullPath(target)) is { Length: > 0 } folder && Directory.Exists(folder)
                   && !RHI.Core.Deployment.AtomicFile.CanCreateFilesIn(folder)
                ? RHI.Core.Deployment.AtomicFile.FolderNotWritablePrefix + folder
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }
}
