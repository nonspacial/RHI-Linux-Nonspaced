using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Hdr;
using RHI.Platform.Linux.Launch;

namespace RHI.Core.Tests;

/// <summary>
/// HDR launch profile wording (Refs #146: no English in the PT-BR UI) and store hand-offs (Refs #46: the profile is
/// never wrapped around a store client and reported as applied; the user gets that launcher's steps instead).
/// </summary>
[Collection(UiLanguageCollection.Name)]
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class HdrLaunchTextTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rhi-hdr-text-" + Guid.NewGuid().ToString("N"));

    public HdrLaunchTextTests() => Directory.CreateDirectory(_root);

    public static TheoryData<string, bool, bool, string> EveryReason() => new()
    {
        // mode, wayland, gamescope, runner/tool
        { LinuxHdrModes.Off, true, true, "GE-Proton11-3" },
        { LinuxHdrModes.NativeWayland, true, true, "GE-Proton11-3" },
        { LinuxHdrModes.NativeWayland, true, true, "proton-cachyos-11.0" },
        { LinuxHdrModes.NativeWayland, true, true, "Proton 11.0" },
        { LinuxHdrModes.NativeWayland, false, true, "GE-Proton11-3" },
        { LinuxHdrModes.NativeWayland, true, true, "Native Linux" },
        { LinuxHdrModes.NativeWayland, true, true, "direct-wine" },
        { LinuxHdrModes.Gamescope, true, true, "GE-Proton11-3" },
        { LinuxHdrModes.Gamescope, true, true, "Native Linux" },
        { LinuxHdrModes.Gamescope, false, false, "GE-Proton11-3" },
    };

    [Fact]
    public void HeroicEpicGame_IsAHandoff_LaunchesUnwrapped_AndNamesHeroicsFields()
    {
        // DET-07: Source "Heroic/Epic" with an xdg-open heroic:// command used to be a direct launch for HDR.
        var game = Game("Heroic/Epic", "xdg-open 'heroic://launch?appName=Fortnite&runner=legendary'");
        // #250: a driver older than 595, so the saved Legacy WSI tick is used and the steps list it.
        var plan = Service(gamescope: true, nvidia: "580.95.05").BuildPlan(game, Profile(LinuxHdrModes.Gamescope, legacy: true));

        Assert.Equal(LaunchHandoff.Heroic, plan.Handoff);
        Assert.False(plan.AppliesAtLaunch);
        Assert.Null(HdrLaunchText.LaunchRefusal(plan, launcherAcceptsOptions: true));
        var notice = InLanguage("en-US", () => HdrLaunchText.HandoffNotice(plan, game));
        Assert.NotNull(notice);
        Assert.Contains("In Heroic", notice, StringComparison.Ordinal);
        Assert.Contains("environment variables ENABLE_HDR_WSI=1", notice, StringComparison.Ordinal);
        Assert.Contains("wrapper command gamescope --hdr-enabled --", notice, StringComparison.Ordinal);
        Assert.DoesNotContain("%command%", notice, StringComparison.Ordinal);
    }

    [Fact]
    public void SteamCardWithAWrappedClientCommand_IsAHandoff_AndTheProfileIsNotWrappedAroundSteam()
    {
        // w2-launch review, major 1 repro: Edit game → `gamemoderun steam -applaunch <id>`, HDR = Gamescope. RHI ran
        // `gamescope --hdr-enabled -- gamemoderun steam …`, said HDR was applied, and the game Steam started got none.
        var game = Game("Steam", "gamemoderun steam -applaunch 1234");
        var plan = Service(gamescope: true).BuildPlan(game, Profile(LinuxHdrModes.Gamescope));

        Assert.Equal(LaunchHandoff.Steam, plan.Handoff);
        Assert.False(plan.AppliesAtLaunch);
        Assert.Contains("Launch Options", InLanguage("en-US", () => HdrLaunchText.HandoffNotice(plan, game)), StringComparison.Ordinal);
    }

    [Fact]
    public void DirectLaunch_HasNoHandoffNotice_AndAppliesAtLaunch()
    {
        var game = Game("Manual", "WINEPREFIX=/tmp/pfx wine game.exe");
        var plan = Service(gamescope: true).BuildPlan(game, Profile(LinuxHdrModes.Gamescope));

        Assert.True(plan.AppliesAtLaunch);
        Assert.Null(HdrLaunchText.HandoffNotice(plan, game));
        Assert.Null(HdrLaunchText.LaunchRefusal(plan, launcherAcceptsOptions: true));
        Assert.NotNull(HdrLaunchText.LaunchRefusal(plan, launcherAcceptsOptions: false));
    }

    [Fact]
    public async Task Launcher_RefusesLaunchOptionsOnAStoreHandoff_WithoutStartingAnything()
    {
        // A fake store client that would record that it ran; the refusal comes before any process starts.
        var marker = Path.Combine(_root, "ran");
        var fake = Path.Combine(_root, "steam");
        File.WriteAllText(fake, $"#!/bin/sh\ntouch '{marker}'\n");
        File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var game = Game("Steam", $"'{fake}' -applaunch 1234");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new LinuxGameLauncher().LaunchAsync(
            // "env" as the wrapper: harmless if the guard were missing (the fake client would just run).
            game, new GameLaunchOptions(new Dictionary<string, string> { ["DXVK_HDR"] = "1" }, "env")));

        Assert.Equal(LinuxGameLauncher.HandoffProfileRefused, error.Message);
        Assert.False(File.Exists(marker));
    }

    private static string InLanguage(string language, Func<string?> text)
    {
        UiLocalizationService.Apply(language);
        try { return text() ?? string.Empty; }
        finally { UiLocalizationService.Apply("en-US"); }
    }

    private static LinuxHdrGameProfile Profile(string mode, bool legacy = false) => new() { Mode = mode, EnableLegacyWsi = legacy };

    private static LinuxHdrLaunchProfileService Service(bool gamescope, bool wayland = true, string? nvidia = null)
        => new(
            environment: name => name switch
            {
                "XDG_SESSION_TYPE" => wayland ? "wayland" : "x11",
                "WAYLAND_DISPLAY" => wayland ? "wayland-0" : null,
                "XDG_CURRENT_DESKTOP" => "KDE",
                _ => null
            },
            commandExists: command => command == "gamescope" && gamescope,
            nvidiaVersion: () => nvidia);

    private DetectedGame Game(string source, string command) => new()
    {
        Name = "HDR Game", InstallPath = _root, Source = source, Runner = "Proton",
        CompatibilityTool = "GE-Proton11-3", CompatibilityLayerType = "proton", LaunchCommand = command
    };

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }
}
