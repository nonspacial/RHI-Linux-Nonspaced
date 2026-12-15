using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #358 (upstream 2.9.6.10 <c>ef394419</c>, Maintenance): a <c>RenoDXdb-unreal.json</c> entry's <c>Upgrades</c> can set
/// <c>Proxy_Revert_State</c> and other <c>[renodx]</c> keys per game, whatever its <c>Method</c>; RHI writes them when it
/// installs UE-Extended (forced, as upstream's database upgrade key) and removal puts back what was there.
/// </summary>
public sealed partial class RenoDxUeExtendedHdrTests
{
    [Fact]
    public async Task DatabaseUpgrades_ProxyRevertStateAndOtherKeys_AreWrittenForAnyMethod_AndRemovalPutsBackTheOldValues()
    {
        var fx = Fixture("db-keys", database: """[{ "Name": "Uee Game", "Method": "native", "Upgrades": "`Proxy_Revert_State` `0` `Upgrade_UseSCRGB` `1` `R10G10B10A2_UNORM` `Output Ratio`" }]""");
        File.WriteAllText(Path.Combine(fx.Bin, "ReShade.ini"), ReShadeIni + "\n[renodx]\nProxy_Revert_State=1\n");

        Assert.True((await fx.Service.InstallAsync(fx.Game, fx.Files, ueExtendedChoice: "on")).Success);

        var section = RenoDxIniOverrideManager.ReadRenoDxSection(fx.Bin)!;
        Assert.Equal("0", section["Proxy_Revert_State"]);         // forced over the value there
        Assert.Equal("1", section["Upgrade_UseSCRGB"]);
        Assert.Equal("2", section["Upgrade_R10G10B10A2_UNORM"]);  // a bare format gets Upgrade_, "Output Ratio" = 2
        Assert.Equal("0", section["Set_Path"]);                   // "native" = the HDR path, as before

        Assert.True((await fx.Service.RemoveAsync(fx.Game)).Success);
        section = RenoDxIniOverrideManager.ReadRenoDxSection(fx.Bin)!;
        Assert.Equal("1", section["Proxy_Revert_State"]);
        Assert.False(section.ContainsKey("Upgrade_UseSCRGB"));
        Assert.False(section.ContainsKey("Upgrade_R10G10B10A2_UNORM"));
    }

    [Theory]
    [InlineData("`Proxy_Revert_State` `0`", "Proxy_Revert_State=0")]
    [InlineData("`B8G8R8A8_TYPELESS` `Output Size`", "Upgrade_B8G8R8A8_TYPELESS=1")]
    [InlineData("`ForceBorderless` `1` `SettingsMode` `2`", "ForceBorderless=1;SettingsMode=2")]
    [InlineData("`Any Size` `Proxy_Revert_State` `3`", "Proxy_Revert_State=3")] // a value token without a key is skipped
    [InlineData("`Proxy_Revert_State` `zero`", "")]                              // not a value upstream reads
    [InlineData("`Bad=Key` `1`", "")]                                            // never a key that could add a line
    public void ParsedUpgrades_ReadsUpstreamsTokens(string upgrades, string expected)
    {
        var entry = new RenoDxUnrealDbEntry { Name = "Uee Game", Upgrades = upgrades };
        Assert.Equal(expected, string.Join(';', entry.ParsedUpgrades().Select(pair => $"{pair.Key}={pair.Value}")));
    }
}
