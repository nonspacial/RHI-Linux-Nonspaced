using RHI.Core.Services;
using RHI.Platform.Linux.Paths;

namespace RHI.Platform.Linux.Network;

/// <summary>
/// #324 (upstream 2.9.6 <c>DialogService.GitHubToken</c>, settings key <c>GitHubTokenNoticeFor</c>): which rejected token the
/// expired-token pop-up was last shown for, so it shows once per token. Holds the token's short one-way tag
/// (<see cref="GitHubApiTokenHandler.TagOf"/>), never the token.
/// </summary>
public sealed class GitHubTokenNoticeStore(string? path = null)
{
    public string Path { get; } = path ?? System.IO.Path.Combine(LinuxPaths.RhiConfig, "github-token-notice.txt");

    /// <summary>True when the pop-up was already shown for this token (an unreadable file counts as not shown).</summary>
    public bool WasShownFor(string tag)
    {
        try { return File.Exists(Path) && string.Equals(File.ReadAllText(Path).Trim(), tag, StringComparison.Ordinal); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("github-token", $"Could not read {Path}", ex);
            return false;
        }
    }

    /// <summary>Notes that the pop-up was shown for this token; a refused save is logged (the pop-up may then show again).</summary>
    public void MarkShown(string tag)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            var temp = Path + ".tmp";
            File.WriteAllText(temp, tag);
            File.Move(temp, Path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("github-token", $"Could not save {Path}", ex);
        }
    }
}
