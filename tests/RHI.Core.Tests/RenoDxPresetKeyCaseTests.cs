using System.Net;
using System.Text;
using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #354 (upstream 2.9.6 <c>ce1819b9</c>, 2.9.6.5 <c>de8af598</c>): <c>[renodx-preset*]</c> keys that differ only in case are
/// two keys (ReShade's ini is case-sensitive; Unity / generic RenoDX mods read <c>toneMapPeakNits</c>, UE-Extended and
/// others <c>ToneMapPeakNits</c>). A template that holds both keeps both, and peak brightness goes in under the spelling the
/// installed add-on uses, never renaming the mod's own line.
/// </summary>
public sealed partial class RenoDxInstallTests
{
    private const string Lower = "toneMapPeakNits";
    private const string Upper = "ToneMapPeakNits";

    [Fact]
    public void TemplateWithBothSpellings_KeepsBoth_InANewFileAndInAMergeIntoAnExistingOne()
    {
        var template = Encoding.UTF8.GetBytes("[renodx-preset1]\ntoneMapPeakNits=203\nToneMapPeakNits=1000\n");
        var bin = Path.Combine(_root, "template-case", "bin");
        Directory.CreateDirectory(bin);
        var ini = Path.Combine(bin, "ReShade.ini");
        File.WriteAllText(ini, "[GENERAL]\nEffectSearchPaths=.\\\n");

        ReShadeIniManager.Apply(bin, [], [], new ReShadeIniDefaults { Template = template }, Path.GetDirectoryName(bin));

        var merged = File.ReadAllText(ini);
        Assert.Contains("toneMapPeakNits=203", merged, StringComparison.Ordinal);
        Assert.Contains("ToneMapPeakNits=1000", merged, StringComparison.Ordinal);

        // The explicit Deploy (template keys win): each spelling gets its own value back, neither is renamed.
        File.WriteAllText(ini, "[renodx-preset1]\ntoneMapPeakNits=1\nToneMapPeakNits=2\n");
        ReShadeIniManager.Apply(bin, [], [], new ReShadeIniDefaults { Template = template, TemplateKeysWin = true }, Path.GetDirectoryName(bin));
        var deployed = File.ReadAllText(ini);
        Assert.Contains("toneMapPeakNits=203", deployed, StringComparison.Ordinal);
        Assert.Contains("ToneMapPeakNits=1000", deployed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PeakBrightness_UnityMod_WritesItsOwnSpelling_AndRemovalPutsTheModsLineBack()
    {
        var (service, _, game, ini) = SpellingFixture("unity-spelling", "[renodx-preset1]\ntoneMapPeakNits=203\n", Lower);
        service.PeakNits = () => new PeakNitsSettings(1000, true, [1]);

        Assert.True((await service.InstallAsync(game, [game.ExecutablePath!])).Success);

        var text = File.ReadAllText(ini);
        Assert.Contains("[renodx-preset1]\ntoneMapPeakNits=1000", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Upper, text, StringComparison.Ordinal);
        Assert.Equal(1000, RenoDxPeakNits.CurrentNits(game.BinaryDirectory!));

        Assert.True((await service.RemoveAsync(game)).Success);
        var removed = File.ReadAllText(ini);
        Assert.Contains("[renodx-preset1]\ntoneMapPeakNits=203", removed, StringComparison.Ordinal);
        Assert.DoesNotContain(Upper, removed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PeakBrightness_UeMod_InANewSection_WritesOnlyItsSpelling()
    {
        var (service, _, game, ini) = SpellingFixture("ue-spelling", "[GENERAL]\n", Upper);
        service.PeakNits = () => new PeakNitsSettings(800, true, [1]);

        Assert.True((await service.InstallAsync(game, [game.ExecutablePath!])).Success);

        var text = File.ReadAllText(ini);
        Assert.Contains("[renodx-preset1]\nToneMapPeakNits=800", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Lower, text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PeakBrightness_ModOfUnknownSpelling_WritesBothIntoANewSection_AndTheSpellingThereIntoAnExistingOne()
    {
        var (service, _, game, ini) = SpellingFixture("unknown-spelling", "[renodx-preset1]\ntoneMapPeakNits=203\n", spelling: null);
        service.PeakNits = () => new PeakNitsSettings(900, true, [1, 2]);

        Assert.True((await service.InstallAsync(game, [game.ExecutablePath!])).Success);

        var text = File.ReadAllText(ini);
        Assert.Contains("[renodx-preset1]\ntoneMapPeakNits=900\n", text, StringComparison.Ordinal);
        Assert.Contains("[renodx-preset2]\ntoneMapPeakNits=900\nToneMapPeakNits=900", text, StringComparison.Ordinal);
        Assert.Single(text.Split('\n'), line => line.StartsWith(Upper, StringComparison.Ordinal));
    }

    // An older RHI Linux matched the key case-insensitively and rewrote a Unity mod's toneMapPeakNits line as
    // ToneMapPeakNits (the mod then ignored it): the next write puts the mod's spelling back and keeps the restore point.
    [Fact]
    public async Task PeakBrightness_RepairsALineAnOlderBuildRespelled_AndRemovalRestoresTheOriginalValue()
    {
        var (service, store, game, ini) = SpellingFixture("respelled", "[renodx-preset1]\ntoneMapPeakNits=203\n", Lower);
        Assert.True((await service.InstallAsync(game, [game.ExecutablePath!])).Success);
        // What the older build left: the line re-spelled with RHI's value, owned with the pre-RHI value 203.
        File.WriteAllText(ini, "[renodx-preset1]\nToneMapPeakNits=1000\n");
        var record = store.Find(game, ManagedComponentKind.RenoDX)!;
        record.Metadata[RenoDxPeakNits.MetadataKey] = RenoDxPeakNits.Serialize(new Dictionary<string, RenoDxIniOverrideState>
        {
            ["renodx-preset1"] = new(ini, false, [new RenoDxIniOverrideEntry(Upper, "1000", true, "203")]) { Section = "renodx-preset1" }
        });
        store.Upsert(record);
        service.PeakNits = () => new PeakNitsSettings(1000, true, [1]);

        Assert.True((await service.UpdateAsync(game, [game.ExecutablePath!])).Success);
        Assert.Contains("[renodx-preset1]\ntoneMapPeakNits=1000", File.ReadAllText(ini), StringComparison.Ordinal);
        Assert.DoesNotContain(Upper, File.ReadAllText(ini), StringComparison.Ordinal);

        Assert.True((await service.RemoveAsync(game)).Success);
        Assert.Contains("[renodx-preset1]\ntoneMapPeakNits=203", File.ReadAllText(ini), StringComparison.Ordinal);
    }

    // A ToneMapPeakNits line the user added beside a Unity mod's key is theirs: RHI leaves it (upstream deletes it).
    [Fact]
    public async Task PeakBrightness_UnityMod_LeavesAnOtherSpellingLineRhiDidNotWrite()
    {
        var (service, _, game, ini) = SpellingFixture("user-other", "[renodx-preset1]\ntoneMapPeakNits=203\nToneMapPeakNits=555\n", Lower);
        service.PeakNits = () => new PeakNitsSettings(1000, true, [1]);

        Assert.True((await service.InstallAsync(game, [game.ExecutablePath!])).Success);

        var text = File.ReadAllText(ini);
        Assert.Contains("toneMapPeakNits=1000", text, StringComparison.Ordinal);
        Assert.Contains("ToneMapPeakNits=555", text, StringComparison.Ordinal);
    }

    [Fact]
    public void KeySpellings_ComeFromTheAddonsBytes()
    {
        var dir = Path.Combine(_root, "spellings");
        Directory.CreateDirectory(dir);
        string Addon(string name, string? text)
        {
            var path = Path.Combine(dir, name);
            File.WriteAllBytes(path, AddonBytes(text));
            return path;
        }

        Assert.Equal([Lower], RenoDxPeakNits.KeySpellings([Addon("renodx-unityengine.addon64", Lower)]));
        Assert.Equal([Upper], RenoDxPeakNits.KeySpellings([Addon("renodx-ue-extended.addon64", Upper)]));
        Assert.Equal([Lower, Upper], RenoDxPeakNits.KeySpellings([Addon("renodx-both.addon64", Lower + " " + Upper)]));
        Assert.Equal([Lower, Upper], RenoDxPeakNits.KeySpellings([Addon("renodx-none.addon64", null)]));
        Assert.Equal([Lower, Upper], RenoDxPeakNits.KeySpellings([]));
    }

    private static byte[] AddonBytes(string? text)
    {
        var bytes = new byte[120 * 1024];
        bytes[0] = (byte)'M'; bytes[1] = (byte)'Z';
        Encoding.ASCII.GetBytes("RenoDX").CopyTo(bytes, 256);
        if (text is not null) Encoding.ASCII.GetBytes(text).CopyTo(bytes, 4096);
        return bytes;
    }

    private (RenoDxDeploymentService Service, LinuxDeploymentRecordStore Store, DetectedGame Game, string Ini) SpellingFixture(string name, string ini, string? spelling)
    {
        var bin = Path.Combine(_root, name, "bin");
        Directory.CreateDirectory(bin);
        var exe = Path.Combine(bin, "StreetFighter6.exe");
        PeArchitectureDetectorTests.WritePe(exe, 0x8664);
        File.WriteAllText(Path.Combine(bin, "ReShade64.dll"), "MZ ReShade crosire");
        File.WriteAllText(Path.Combine(bin, "ReShade.ini"), ini);
        var game = new DetectedGame { Name = "Street Fighter™ 6", InstallPath = Path.Combine(_root, name), BinaryDirectory = bin, ExecutablePath = exe, Runner = "Proton", SteamAppId = 1364780 };
        var http = new HttpClient(new SpellingHandler(spelling));
        var store = new LinuxDeploymentRecordStore(Path.Combine(_root, name, "records.json"));
        return (new RenoDxDeploymentService(http, store, new RenoDxCatalogService(http), Path.Combine(_root, name, "cache")), store, game, Path.Combine(bin, "ReShade.ini"));
    }

    private sealed class SpellingHandler(string? spelling) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsoluteUri == RenoDxCatalogService.WikiUrl)
            {
                const string html = "<table><tr><th>Name</th><th>Links</th><th>Status</th></tr><tr><td>Street Fighter 6</td><td><a href=\"https://clshortfuse.github.io/renodx/renodx-sf6.addon64\">snapshot</a></td><td>✅</td></tr></table>";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(html) });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(AddonBytes(spelling)) });
        }
    }
}
