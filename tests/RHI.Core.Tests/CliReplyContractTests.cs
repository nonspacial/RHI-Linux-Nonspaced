using System.Text.Json;
using System.Text.Json.Nodes;
using RHI.CliProtocol;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Cli;
using RHI.Desktop.Localization;

namespace RHI.Core.Tests;

/// <summary>
/// #329 review C1: every reply RHI Linux builds keeps upstream 2.9.6.10's field names, types and nesting, so upstream's
/// docs and agent skill read it unchanged. Each reply is built by a real, offline view model over its control socket and
/// compared with Fixtures/cli-contract/&lt;reply&gt;.json, written from upstream's code (each fixture names the method). A key
/// that isn't upstream's is allowed only when the fixture lists it as a Linux addition and UPSTREAM.md names it.
/// </summary>
[Collection(UiLanguageCollection.Name)] // sets RHI's UI language (process-wide)
public sealed class CliReplyContractTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-cli-contract-").FullName;
    private readonly string _run = ShortTempDir.Create("rk-");
    private string SocketPath => Path.Combine(_run, "rhi-linux", ControlSocket.SocketFileName);

    public void Dispose()
    {
        foreach (var dir in new[] { _root, _run })
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    private sealed class StartingLauncher : IGameLauncher
    {
        public bool CanLaunch(DetectedGame game) => true;
        public Task LaunchAsync(DetectedGame game, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private DetectedGame WineGame(string name)
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, "games", name)).FullName;
        var exe = Path.Combine(bin, "Game.exe");
        PeArchitectureDetectorTests.WritePe(exe, 0x8664);
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "prefixes", name, "drive_c")).Parent!.FullName;
        return new DetectedGame { Name = name, InstallPath = bin, BinaryDirectory = bin, ExecutablePath = exe, Runner = "Proton", Source = "Heroic", GraphicsApi = GraphicsApi.DirectX11, PrefixPath = prefix };
    }

    [Fact]
    public async Task EveryReply_KeepsUpstreamsFieldsAndTypes()
    {
        UiLocalizationService.Apply("en-US");
        // #329 review r2 (S1), r4: an extra RHI installed in its game (served by a fake release, so it installs offline) and a
        // ReLimiter RHI wrote unchanged (its removal runs offline)
        var mfgRelease = new MfgUpdateAllTests.UniversalMfgRelease().Add("1.7.0", "MFGUnlocker-", "MFGUnlocker.dll", 0x52);
        var mfgGame = MfgUpdateAllTests.StreamlineGame(_root, "Mfg Game");
        var relimited = WineGame("Relimited Game");
        using var fx = await ViewModelFixture.StartAsync([WineGame("Cloudpunk"), WineGame("Spare Game"), mfgGame, relimited],
            launcher: new StartingLauncher(), httpResponse: mfgRelease.Answer,
            // w15/driver-displays: a KDE Plasma session with kscreen-doctor (the runner below is fake)
            hdrProfiles: new RHI.Platform.Linux.Hdr.LinuxHdrLaunchProfileService(
                environment: name => name switch { "XDG_SESSION_TYPE" => "wayland", "XDG_CURRENT_DESKTOP" => "KDE", _ => null },
                commandExists: command => command == RHI.Platform.Linux.Displays.KScreenDoctorRunner.Tool, nvidiaVersion: () => null));
        using var service = new ControlService(fx.Vm, SocketPath, run => run());
        Assert.True(fx.Managed.SetRtx40MfgPreferences(mfgGame, "dinput8.dll").Success);
        var mfgInstall = await fx.Managed.InstallAsync(mfgGame, ManagedComponentKind.Rtx40MfgStandalone, []);
        Assert.True(mfgInstall.Success, mfgInstall.Message);
        var addon = Path.Combine(relimited.InstallPath!, "relimiter.addon64");
        File.WriteAllText(addon, "relimiter as RHI wrote it");
        fx.Records.Upsert(new RHI.Platform.Linux.Deployment.LinuxDeploymentRecord
        {
            GameKey = RHI.Platform.Linux.Deployment.LinuxDeploymentRecordStore.GameKey(relimited), GameName = relimited.Name,
            Component = ManagedComponentKind.ReLimiter, BinaryDirectory = relimited.InstallPath!,
            Files = [new RHI.Platform.Linux.Deployment.LinuxDeployedFile
            {
                Path = addon, Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(addon))).ToLowerInvariant(),
            }],
        });
        var addFolder = Directory.CreateDirectory(Path.Combine(_root, "added", "Added Game")).FullName;
        PeArchitectureDetectorTests.WritePe(Path.Combine(addFolder, "Game.exe"), 0x8664);
        var cached = Path.Combine(fx.Settings.CacheRoot, "staging", "pkg.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
        File.WriteAllBytes(cached, new byte[1024]);
        var newFolder = Directory.CreateDirectory(Path.Combine(_root, "moved", "Spare Game")).FullName;
        PeArchitectureDetectorTests.WritePe(Path.Combine(newFolder, "Game.exe"), 0x8664);
        var firstPack = fx.Managed.AvailableReShadeShaderPacks.First().Id;
        // w15/driver-displays: KDE Plasma's monitors from recorded kscreen-doctor output (a fake runner), NVIDIA's version answered.
        fx.Vm.Runtime.LastHdrHost = new RHI.Platform.Linux.Hdr.LinuxHdrHostSnapshot(true, "KDE", false, null, false) { KScreenDoctorAvailable = true };
        var kscreen = new DriverDisplaysPlatformTests.FakeKScreen(_root, DriverDisplaysPlatformTests.Fixture("two-monitors-hdr.json"),
            DriverDisplaysPlatformTests.Fixture("two-monitors-hdr.o.txt")).Runner();
        fx.Vm.DriverDisplays.Attach(new RHI.Platform.Linux.Displays.MonitorService(kscreen, store: new RHI.Platform.Linux.Displays.MonitorChangeStore(Path.Combine(_root, "monitor-change")), startWatchdog: _ => true),
            new RHI.Platform.Linux.Displays.DisplayLayoutSwitcher(kscreen, Path.Combine(_root, "display-layout.json")),
            new RHI.Platform.Linux.Displays.DisplayLayoutStore(Path.Combine(_root, "display-layouts.json")),
            new RHI.Platform.Linux.Hdr.NvidiaLinuxDriverUpdates(fetchLatest: _ => Task.FromResult("620.73.04"), installed: () => "595.58.03"));

        // (fixture, request): every reply RHI Linux builds, in an order that leaves each one's game in place
        (string Fixture, ControlRequest Request)[] cases =
        [
            ("ping", R("ping")),
            ("describe", R("describe")),
            ("list", R("list")),
            ("status", R("status", "Cloudpunk")),
            ("uninstall-component", R("uninstall", "Cloudpunk", component: "reshade")),
            ("uninstall-extra", R("uninstall", "Cloudpunk", component: "ultimate-asi-loader")),
            ("bulk-uninstall", R("bulk-uninstall", component: "relimiter", options: new() { ["games"] = "Cloudpunk;No Such Game" })),
            ("bulk-uninstall-changed", R("bulk-uninstall", component: "relimiter", options: new() { ["games"] = "Relimited Game" })),
            ("install-extra", R("install", "Mfg Game", component: "UniversalMfg")),
            ("launch", R("launch", "Cloudpunk")),
            ("check-updates", R("check-updates")),
            ("update", R("update", "Cloudpunk")),
            ("dlss-versions", R("dlss-versions")),
            ("dlss-status", R("dlss-status", "Cloudpunk")),
            ("dlss-restore", R("dlss-restore", "Cloudpunk")),
            ("shaders-list", R("shaders-list")),
            ("shaders-select", R("shaders-select", options: new() { ["add"] = firstPack })),
            ("display-mode-enable", R("display-mode-edit", value: "enable")),
            ("display-mode-list", R("display-mode-list")),
            ("display-mode-options", R("display-mode-options")),
            ("display-mode-add", R("display-mode-edit", value: "add", options: new() { ["mode"] = "Couch", ["set"] = "RdxPeakNits=800" })),
            ("display-mode-set", R("display-mode-set", "Cloudpunk", value: "Couch")),
            ("display-mode-custom", R("display-mode-custom", "Cloudpunk", options: new() { ["set"] = "RdxPeakNits=600" })),
            ("display-mode-custom", R("display-mode-custom", "Cloudpunk", options: new() { ["delete"] = "true", ["force"] = "true" })),
            ("report", R("report", "Cloudpunk")),
            ("monitors", R("monitors")), // w15/driver-displays
            ("display-layout-list", R("display-layout", value: "list")),
            ("display-layout-game", R("display-layout", "Cloudpunk", value: "game", options: new() { ["layout"] = "only HDMI-A-1" })),
            ("driver-settings", R("driver-settings", "Cloudpunk", options: new() { ["bg-fps"] = "30", ["fps"] = "116" })),
            ("driver-settings-dynamic", R("driver-settings", "Cloudpunk", options: new() { ["fg-mode"] = "dynamic", ["fg-max"] = "4x", ["fg-target"] = "120" })),
            ("driver-status", R("driver-status")),
            ("settings-get", R("settings-get")),
            ("settings-set", R("settings-set", options: new() { ["language"] = "en", ["restart"] = "true" })),
            ("game-pin", R("game-pin", "Cloudpunk")),
            ("game-hide", R("game-hide", "Cloudpunk")),
            ("game-launch-args", R("game-launch-args", "Cloudpunk", value: "-dx12")),
            ("game-size", R("game-size", "Cloudpunk")),
            ("game-add", R("game-add", "Added Game", value: addFolder)),
            ("game-set-folder", R("game-set-folder", "Spare Game", value: newFolder)),
            ("refresh", R("refresh")),
            ("cache-clear", R("cache-clear", value: "staging", options: new() { ["force"] = "true" })),
            ("game-remove", R("game-remove", "Cloudpunk")),
        ];
        var upstreamMd = File.ReadAllText(FindRepoFile("UPSTREAM.md"));
        var problems = new List<string>();
        var covered = new HashSet<string>();
        foreach (var (fixtureName, request) in cases)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var reply = await ControlSocketClient.RequestAsync(request, TimeSpan.FromSeconds(2), cts.Token, SocketPath);
            if (reply is not { Ok: true, Result: { } result })
            {
                problems.Add($"{fixtureName}: {reply?.Error?.Code} {reply?.Error?.Message}");
                continue;
            }
            var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-contract", fixtureName + ".json")))!;
            var extras = fixture["linuxExtras"]!.AsArray().Select(e => e!.GetValue<string>()).ToHashSet();
            foreach (var extra in extras)
                if (!upstreamMd.Contains($"`{extra.Split('.').Last()}`", StringComparison.Ordinal))
                    problems.Add($"{fixtureName}: Linux addition '{extra}' isn't named in UPSTREAM.md");
            Compare(fixtureName, "", fixture["reply"]!, result, extras, problems);
            covered.Add(fixtureName);
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
        // Every fixture is exercised
        var all = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-contract"), "*.json").Select(Path.GetFileNameWithoutExtension);
        Assert.Empty(all.Except(covered));
    }

    private static ControlRequest R(string command, string? game = null, string? component = null, string? value = null, Dictionary<string, string>? options = null)
        => new(ControlPipe.ProtocolVersion, command, game, null, component, value, options);

    private static void Compare(string fixture, string path, JsonNode shape, JsonNode? actual, IReadOnlySet<string> extras, List<string> problems)
    {
        switch (shape)
        {
            // w15/driver-displays (G2): "=text" pins upstream's exact value (its names, e.g. "Follow global"), not only the type
            case JsonValue exact when exact.GetValue<string>().StartsWith('='):
                if (actual is not JsonValue v || v.GetValueKind() != JsonValueKind.String || v.GetValue<string>() != exact.GetValue<string>()[1..])
                    problems.Add($"{fixture}: {Display(path)} is {actual?.ToJsonString() ?? "null"}, upstream's is \"{exact.GetValue<string>()[1..]}\"");
                break;
            case JsonValue typeName:
                var allowed = typeName.GetValue<string>().Split('|');
                if (!allowed.Contains(TypeOf(actual))) problems.Add($"{fixture}: {Display(path)} is {TypeOf(actual)}, upstream's is {typeName}");
                break;
            case JsonArray element:
                if (actual is not JsonArray items) { problems.Add($"{fixture}: {Display(path)} is {TypeOf(actual)}, upstream's is an array"); break; }
                foreach (var item in items) Compare(fixture, path + "[]", element[0]!, item, extras, problems);
                break;
            case JsonObject keys:
                if (actual is not JsonObject obj) { problems.Add($"{fixture}: {Display(path)} is {TypeOf(actual)}, upstream's is an object"); break; }
                foreach (var (key, sub) in keys)
                {
                    var optional = key.EndsWith('?');
                    var name = optional ? key[..^1] : key;
                    if (!obj.ContainsKey(name))
                    {
                        if (!optional) problems.Add($"{fixture}: {Display(Join(path, name))} is missing");
                        continue;
                    }
                    Compare(fixture, Join(path, name), sub!, obj[name], extras, problems);
                }
                foreach (var (key, _) in obj)
                    if (!keys.ContainsKey(key) && !keys.ContainsKey(key + "?") && !extras.Contains(Join(path, key)))
                        problems.Add($"{fixture}: {Display(Join(path, key))} isn't upstream's (nor a listed Linux addition)");
                break;
        }
    }

    private static string Join(string path, string key) => path.Length == 0 ? key : path + "." + key;

    private static string Display(string path) => path.Length == 0 ? "the reply" : $"'{path}'";

    private static string TypeOf(JsonNode? node) => node switch
    {
        null => "null",
        JsonObject => "object",
        JsonArray => "array",
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.String => "string",
            JsonValueKind.Number => "number",
            JsonValueKind.True or JsonValueKind.False => "boolean",
            _ => "null",
        },
        _ => "null",
    };

    private static string FindRepoFile(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, name)) && File.Exists(Path.Combine(dir.FullName, "RHI-Linux.sln"))) return Path.Combine(dir.FullName, name);
        throw new FileNotFoundException(name);
    }
}
