using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// #309 (upstream 2.9.2 "What's New: the search box is now a small box above the version list … The arrow on the left hides
/// the versions and search … + and − change the text size. RHI remembers both"): the presenter over CHANGELOG.md.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class WhatsNewTests
{
    private const string Notes = """
        # Changelog

        Intro paragraph.

        ## In progress

        ### Wave 14 — ui

        - Status bar shows the last check.
        - OptiScaler presets.

        ## 2.8.8 — 2026-11-16: level with upstream RHI 2.8.8

        - Fixed an OptiScaler crash.

        ```
        ## not a heading inside a fence
        ```

        ## Wave 13 — 2026-11-16: available mods

        - Available mods list.
        """;

    [Fact]
    public void Settings_KeepTheTextSizeInRange()
    {
        Assert.Equal(20, new LinuxAppSettings { WhatsNewFontSize = 99 }.Normalize().WhatsNewFontSize);
        Assert.Equal(12, new LinuxAppSettings { WhatsNewFontSize = double.NaN }.Normalize().WhatsNewFontSize);
        Assert.Equal(12, new LinuxAppSettings().WhatsNewFontSize);
    }

    [Fact]
    public async Task TheShell_RemembersTheListAndTextSizeInSettings()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var p = fx.Vm.CreateWhatsNew(Notes);
        p.ToggleNav();
        p.MakeBigger();
        var stored = fx.Settings.Load();
        Assert.True(stored.WhatsNewNavHidden);
        Assert.Equal(13, stored.WhatsNewFontSize);
        Assert.True(fx.Vm.CreateWhatsNew(Notes).NavHidden);
    }
}
