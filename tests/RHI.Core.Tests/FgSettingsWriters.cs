using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// The ⚙ builders' writers in tests that check the rows alone (the app passes the managed service's journaled writes,
/// w14 final review M5; those are tested in ComponentSettingsFileTests).
/// </summary>
internal static class FgSettingsWriters
{
    // Sol r3 S15: RTX Encore's rows write asynchronously; these finish at once, so a row's change has landed when it returns.
    public static Func<string, string, string, Task<ComponentOperationResult>> Encore(string path)
        => (section, key, value) => { RtxEncoreConfig.SetInFile(path, section, key, value); return Task.FromResult(ComponentOperationResult.Ok(path)); };

    public static readonly Func<string, string, string, Task<ComponentOperationResult>> NotInstalled
        = (_, _, _) => Task.FromResult(ComponentOperationResult.Fail(ComponentSettingsFile.NotInstalledPrefix + RtxEncoreDeploymentService.DisplayName));
}
