using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// w15/gh-prs fix round 1 C3/C8 (GitHub #1): on a Nexus Launcher title ReShade's install writes the payload's own <c>Z:\</c>
/// search paths and an <c>[ADDON] AddonPath</c> the user did not set, records that it added it, and its removal takes that
/// AddonPath back even from a ReShade.ini the user edited or had before; a user's own AddonPath is never touched.
/// </summary>
public sealed partial class ReShadeChannelTests
{
    public enum NexusIniStart { NoIni, UsersIni, UsersAddonPath }

    [Theory]
    [InlineData(NexusIniStart.NoIni)]
    [InlineData(NexusIniStart.UsersIni)]
    [InlineData(NexusIniStart.UsersAddonPath)]
    public async Task NexusTitle_AddonPathRhiAdded_GoesWithReShade(NexusIniStart start)
    {
        var (game, store) = CreateGame("nexus-ini-" + start);
        game.Runner = "Nexus Launcher";
        var ini = Path.Combine(game.BinaryDirectory!, "ReShade.ini");
        if (start == NexusIniStart.UsersIni) File.WriteAllText(ini, "[GENERAL]\nPreprocessorDefinitions=MINE=1\n");
        if (start == NexusIniStart.UsersAddonPath) File.WriteAllText(ini, "[ADDON]\nAddonPath=.\\my-addons\n");
        var compiler = Path.Combine(_root, "nexus-ini-" + start + "-native", "D3DCompiler_47.dll");
        WriteNativeD3DCompiler(compiler, 0x8664);
        var cache = Path.Combine(_root, "nexus-ini-" + start + "-cache");
        SeedShaderCache(cache, "CrosireMaster");
        var service = NewService(store, new MutableHandler(), cache);

        var installed = await service.InstallAsync(game, new ReShadeInstallOptions { ManageIni = true, D3DCompiler47Path = compiler, ShaderPackIds = ["CrosireMaster"] });

        Assert.True(installed.Success, installed.Message);
        var payload = NexusReShadeSearchPaths.AddonPathFor(game)!;
        Assert.StartsWith("Z:", payload, StringComparison.Ordinal);
        var text = File.ReadAllText(ini);
        Assert.Contains(payload + "\\reshade-shaders\\RHI\\CrosireMaster\\Shaders", text, StringComparison.Ordinal); // C8: the Z:\ paths
        Assert.Contains(start == NexusIniStart.UsersAddonPath ? "AddonPath=.\\my-addons" : "AddonPath=" + payload, text, StringComparison.Ordinal);
        File.AppendAllText(ini, "[OVERLAY]\nTutorialProgress=4\n"); // the user's own change after the install

        var removed = await service.RemoveAsync(game);

        Assert.True(removed.Success, removed.Message);
        Assert.True(File.Exists(ini));
        var after = File.ReadAllText(ini);
        Assert.DoesNotContain(payload, after, StringComparison.Ordinal);
        Assert.Equal(start == NexusIniStart.UsersAddonPath, after.Contains("AddonPath=.\\my-addons", StringComparison.Ordinal));
        if (start == NexusIniStart.UsersIni) Assert.Contains("PreprocessorDefinitions=MINE=1", after, StringComparison.Ordinal);
    }

    /// <summary>
    /// C3: an AddonPath a later "Deploy ReShade.ini" added (the user had taken theirs out) is recorded on ReShade's record too,
    /// so the removal takes it back.
    /// </summary>
    [Fact]
    public async Task NexusTitle_AddonPathAddedByDeployReShadeIni_GoesWithReShade()
    {
        var (game, store) = CreateGame("nexus-ini-deploy");
        game.Runner = "Nexus Launcher";
        var ini = Path.Combine(game.BinaryDirectory!, "ReShade.ini");
        File.WriteAllText(ini, "[ADDON]\nAddonPath=.\\my-addons\n");
        var compiler = Path.Combine(_root, "nexus-ini-deploy-native", "D3DCompiler_47.dll");
        WriteNativeD3DCompiler(compiler, 0x8664);
        var cache = Path.Combine(_root, "nexus-ini-deploy-cache");
        SeedShaderCache(cache, "CrosireMaster");
        var service = NewService(store, new MutableHandler(), cache);
        Assert.True((await service.InstallAsync(game, new ReShadeInstallOptions { ManageIni = true, D3DCompiler47Path = compiler, ShaderPackIds = ["CrosireMaster"] })).Success);
        var payload = NexusReShadeSearchPaths.AddonPathFor(game)!;
        File.WriteAllText(ini, File.ReadAllText(ini).Replace("AddonPath=.\\my-addons", "", StringComparison.Ordinal)); // the user's goes

        var deployed = await new UserIniService(FillInTemplates("nexus-ini-deploy"), store, _ => null).DeployReShadeIniAsync(game, new LinuxAppSettings());
        Assert.True(deployed.Success, deployed.Message);
        Assert.Contains("AddonPath=" + payload, File.ReadAllText(ini), StringComparison.Ordinal);

        Assert.True((await service.RemoveAsync(game)).Success);
        Assert.DoesNotContain("AddonPath", File.ReadAllText(ini), StringComparison.Ordinal);
    }

    /// <summary>C8: the one overload maps a Nexus title's relative paths and adds AddonPath only when asked; other games as before.</summary>
    [Fact]
    public void IniApplyForAGame_MapsANexusTitleOnly()
    {
        var (nexus, _) = CreateGame("nexus-ini-overload");
        nexus.Runner = "Nexus Launcher";
        var (proton, _) = CreateGame("proton-ini-overload");

        var mapped = ReShadeIniManager.Apply(nexus, nexus.BinaryDirectory!, [@".\reshade-shaders\X\**"], [], withAddonPath: false);
        var plain = ReShadeIniManager.Apply(proton, proton.BinaryDirectory!, [@".\reshade-shaders\X\**"], []);

        Assert.Equal([NexusReShadeSearchPaths.AddonPathFor(nexus) + @"\reshade-shaders\X\**"], mapped.AddedEffectPaths);
        Assert.Null(mapped.AddonPathAdded);
        Assert.DoesNotContain("AddonPath", File.ReadAllText(mapped.Path), StringComparison.Ordinal);
        Assert.Equal([@".\reshade-shaders\X\**"], plain.AddedEffectPaths);
        Assert.Null(plain.AddonPathAdded);
    }

    /// <summary>C4/C8 guard: every ReShade.ini write in RHI.Platform.Linux goes through the game overload (the Nexus mapping).</summary>
    [Fact]
    public void EveryReShadeIniWrite_GoesThroughTheGameOverload()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "RHI.Platform.Linux"));
        var callers = Directory.GetFiles(root, "*.cs", SearchOption.TopDirectoryOnly)
            .Concat(Directory.GetDirectories(root).Where(d => !d.EndsWith("/bin") && !d.EndsWith("/obj")).SelectMany(d => SafeFiles(d)))
            .SelectMany(file => File.ReadAllLines(file).Select((line, i) => (file, i, line)))
            .Where(t => t.line.Contains("ReShadeIniManager.Apply(", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(callers);
        Assert.All(callers, t => Assert.Contains("ReShadeIniManager.Apply(game, ", t.line, StringComparison.Ordinal));
    }

    private static IEnumerable<string> SafeFiles(string directory)
        => RHI.Core.Services.SafeFileEnumeration.Files(directory).Where(f => f.EndsWith(".cs", StringComparison.Ordinal));
}
