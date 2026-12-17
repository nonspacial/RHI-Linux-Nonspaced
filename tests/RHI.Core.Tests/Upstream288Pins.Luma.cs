using System.IO.Compression;
using System.Net;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #249 items 9 and 10 (upstream 2.8.8 <c>b8094e6</c>): a Luma archive member that is absolute, or uses <c>..</c> even
/// where it would land back inside the game, is refused before anything is staged; Luma removal deletes only the files
/// its record lists (a file beside them stays); a Luma update writes one Update row in the update history. (Removal's
/// inside-the-game check for a recorded path outside the game is lane w12/luma's, with its own test.)
/// </summary>
public sealed partial class LumaFrameworkDeploymentServiceTests
{
    [Theory]
    [InlineData("ABSOLUTE", "Absolute archive entry is not allowed: ")]   // an absolute member under this test's own root
    [InlineData("C:/Windows/rhi-pin288.txt", "Absolute archive entry is not allowed: ")]
    [InlineData("Shaders/../inside.txt", "Unsafe archive entry: ")]          // lands inside: only the ".." rule refuses it
    [InlineData("../Luma-escape.addon64", "Unsafe archive entry: ")]        // add-ons are routed by file name
    public async Task Pin288_ExtractionPlan_RefusesAbsoluteAndDotDotMembers(string member, string refusal)
    {
        var game = CreateGame();
        // Built under _root at run time: if the refusal ever regresses, the member lands in this test's folder, never in
        // the real system temp folder.
        var absolute = Path.Combine(_root, "pin288-absolute-" + Guid.NewGuid().ToString("N") + ".txt");
        if (member == "ABSOLUTE") member = absolute;
        var zipPath = Path.Combine(_root, "pin288-" + Guid.NewGuid().ToString("N") + ".zip");
        using (var file = File.Create(zipPath))
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            WriteEntry(zip, member, new byte[64]);
        var staging = Directory.CreateDirectory(Path.Combine(_root, "pin288-staging-" + Guid.NewGuid().ToString("N"))).FullName;

        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            LumaFrameworkDeploymentService.BuildExtractionPlanAsync(zipPath, game.BinaryDirectory!, game.PrefixPath, staging, CancellationToken.None));

        Assert.StartsWith(refusal, error.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(staging));
        Assert.False(File.Exists(Path.Combine(game.BinaryDirectory!, "inside.txt")));
        Assert.False(File.Exists(absolute));
    }

    [Fact]
    public async Task Pin288_Remove_DeletesOnlyTheRecordedFiles()
    {
        var game = CreateGame();
        var records = NewRecords("pin288-remove-records.json");
        SeedManagedReShade(records, game);
        File.WriteAllText(Path.Combine(game.BinaryDirectory!, "ReShade.ini"), "[ADDON]\nAddonPath=.\\addons\n");
        var zip = MakeLumaZip();
        using var http = BuildHttp(zip, Sha256(zip));
        var service = new LumaFrameworkDeploymentService(http, records, Path.Combine(_root, "cache-pin288-remove"));
        Assert.True((await service.InstallAsync(game)).Success);
        // The user's own files next to Luma's (same folders, Luma-like names) are not Luma's.
        var userShader = Path.Combine(game.BinaryDirectory!, "Shaders", "Luma-user.fx");
        var userAddon = Path.Combine(game.BinaryDirectory!, "addons", "Luma-user.addon64");
        File.WriteAllText(userShader, "user");
        File.WriteAllText(userAddon, "user");
        var recorded = records.Find(game, ManagedComponentKind.LumaFramework)!.Files.Select(file => file.Path).ToArray();

        var remove = await service.RemoveAsync(game);

        Assert.True(remove.Success, remove.Message);
        Assert.All(recorded, path => Assert.False(File.Exists(path), path));
        Assert.Equal(recorded.Order(StringComparer.Ordinal), remove.ChangedFiles!.Order(StringComparer.Ordinal));
        Assert.True(File.Exists(userShader));
        Assert.True(File.Exists(userAddon));
    }
}
