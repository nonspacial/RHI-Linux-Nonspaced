using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

public sealed class NeuralRenderingSwitchTests
{
    [Fact]
    public void RecommendationContract_IsPublicForDesktopAssembly()
    {
        var method = typeof(LinuxManagedComponentService).GetMethod(
            nameof(LinuxManagedComponentService.RecommendedNeuralRenderingMethod),
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);

        Assert.NotNull(method);
    }

    [Fact]
    public void ShortFuseSwitch_CleansFeederAndBridgeOnly()
    {
        var conflicts = LinuxManagedComponentService.NeuralRenderingConflictsFor(ManagedComponentKind.ShortFuse);
        Assert.Equal(new[] { ManagedComponentKind.Dlss5Feeder, ManagedComponentKind.Dlss5Dx11Bridge, ManagedComponentKind.GitcUplift, ManagedComponentKind.Dlss5Tool }, conflicts.ToArray());
        Assert.DoesNotContain(ManagedComponentKind.ReShade, conflicts);
    }

    [Fact]
    public void FeederSwitch_CleansShortFuseAndBridgeOnly()
    {
        var conflicts = LinuxManagedComponentService.NeuralRenderingConflictsFor(ManagedComponentKind.Dlss5Feeder);
        // w14/nr-2 (#317): the DLSS5 Tool goes too (the Feeder deploys its own renodx-dlss5.addon64 as its consumer).
        Assert.Equal(new[] { ManagedComponentKind.ShortFuse, ManagedComponentKind.Dlss5Dx11Bridge, ManagedComponentKind.GitcUplift, ManagedComponentKind.Dlss5Tool }, conflicts.ToArray());
    }

    [Fact]
    public void BridgeSwitch_CleansShortFuseAndFeederOnly()
    {
        var conflicts = LinuxManagedComponentService.NeuralRenderingConflictsFor(ManagedComponentKind.Dlss5Dx11Bridge);
        // w14/nr-2 (#317): never the DLSS5 Tool — with it, the bridge is upstream's "DLSS5 Tool + DX11 Bridge".
        Assert.Equal(new[] { ManagedComponentKind.ShortFuse, ManagedComponentKind.Dlss5Feeder, ManagedComponentKind.GitcUplift }, conflicts.ToArray());
    }

    [Fact]
    public void Dlss5ToolSwitch_CleansShortFuseFeederAndUplift_KeepsTheBridgeItWorksWith()
    {
        // w14/nr-2 (#317): upstream's DLSS5 Tool and DLSS5 Tool + DX11 Bridge methods; switching removes the other methods.
        var conflicts = LinuxManagedComponentService.NeuralRenderingConflictsFor(ManagedComponentKind.Dlss5Tool);
        Assert.Equal(new[] { ManagedComponentKind.ShortFuse, ManagedComponentKind.Dlss5Feeder, ManagedComponentKind.GitcUplift }, conflicts.ToArray());
    }

    [Fact]
    public void UpliftSwitch_CleansTheThreeOtherMethods()
    {
        // w14/nr (#274): one Neural Rendering method at a time; installing Uplift removes RHI's other method first (upstream).
        var conflicts = LinuxManagedComponentService.NeuralRenderingConflictsFor(ManagedComponentKind.GitcUplift);
        Assert.Equal(new[] { ManagedComponentKind.ShortFuse, ManagedComponentKind.Dlss5Feeder, ManagedComponentKind.Dlss5Dx11Bridge, ManagedComponentKind.Dlss5Tool }, conflicts.ToArray());
    }

    [Fact]
    public void NonNeuralRenderingComponent_HasNoMethodSwitchCleanup()
    {
        Assert.Empty(LinuxManagedComponentService.NeuralRenderingConflictsFor(ManagedComponentKind.ReShade));
    }

    // w15 (#369, upstream 2.9.6.4 c988a673 AutoNrMethod): GITC Uplift is the default for every game — with or without DLSS,
    // 32- or 64-bit, DirectX 9–12, Vulkan and OpenGL (before: ShortFuse, DLSS5 Tool + DX11 Bridge or DLSS5 Feeder).
    [Theory]
    [InlineData(PeArchitecture.X64, GraphicsApi.DirectX12, true)]
    [InlineData(PeArchitecture.X64, GraphicsApi.DirectX11, true)]
    [InlineData(PeArchitecture.X64, GraphicsApi.Vulkan, true)]
    [InlineData(PeArchitecture.X64, GraphicsApi.DirectX11, false)]
    [InlineData(PeArchitecture.X64, GraphicsApi.OpenGL, false)]
    [InlineData(PeArchitecture.X64, GraphicsApi.DirectX9, false)]
    [InlineData(PeArchitecture.X86, GraphicsApi.DirectX11, false)]
    [InlineData(PeArchitecture.X86, GraphicsApi.DirectX12, true)]
    public void Recommendation_IsGitcUplift_ForEveryGame(PeArchitecture architecture, GraphicsApi api, bool hasNativeDlss)
    {
        var game = new DetectedGame { ForcedArchitecture = architecture, GraphicsApi = api };
        Assert.Equal(ManagedComponentKind.GitcUplift, LinuxManagedComponentService.RecommendedNeuralRenderingMethod(game, hasNativeDlss));
    }

    [Fact]
    public void NativeDlssInference_ShortFuseCreatedDlssRemainsNoNative()
    {
        var record = new LinuxDeploymentRecord
        {
            Component = ManagedComponentKind.ShortFuse,
            Files =
            [
                new LinuxDeployedFile
                {
                    Path = "/game/nvngx_dlss.dll",
                    ExistedBeforeInstall = false
                }
            ]
        };

        var hasNative = LinuxManagedComponentService.InferNativeDlssBeforeManagedNeuralRendering(
            dlssDetectedNow: true, shortFuseRecord: record, feederRecord: null);

        Assert.False(hasNative);
    }

    [Fact]
    public void NativeDlssInference_ShortFuseReplacedNativeDlssRemainsNative()
    {
        var record = new LinuxDeploymentRecord
        {
            Component = ManagedComponentKind.ShortFuse,
            Files =
            [
                new LinuxDeployedFile
                {
                    Path = "/game/nvngx_dlss.dll",
                    ExistedBeforeInstall = true
                }
            ]
        };

        var hasNative = LinuxManagedComponentService.InferNativeDlssBeforeManagedNeuralRendering(
            dlssDetectedNow: true, shortFuseRecord: record, feederRecord: null);

        Assert.True(hasNative);
    }

    [Fact]
    public void NativeDlssInference_FeederCreatedDlssRemainsNoNative()
    {
        var record = new LinuxDeploymentRecord
        {
            Component = ManagedComponentKind.Dlss5Feeder,
            Files =
            [
                new LinuxDeployedFile
                {
                    Path = "/game/nvngx_dlss.dll",
                    ExistedBeforeInstall = false
                }
            ]
        };

        var hasNative = LinuxManagedComponentService.InferNativeDlssBeforeManagedNeuralRendering(
            dlssDetectedNow: true, shortFuseRecord: null, feederRecord: record);

        Assert.False(hasNative);
    }

    [Fact]
    public void NativeDlssInference_UntrackedDlssDuringManagedMethodFailsSafeAsNative()
    {
        var record = new LinuxDeploymentRecord
        {
            Component = ManagedComponentKind.ShortFuse,
            Files =
            [
                new LinuxDeployedFile
                {
                    Path = "/game/renodx-dlss.addon64",
                    ExistedBeforeInstall = false
                }
            ]
        };

        var hasNative = LinuxManagedComponentService.InferNativeDlssBeforeManagedNeuralRendering(
            dlssDetectedNow: true, shortFuseRecord: record, feederRecord: null);

        Assert.True(hasNative);
    }

}
