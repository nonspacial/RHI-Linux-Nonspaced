using System.Text.Json.Nodes;
using RHI.Cli;
using RHI.CliProtocol;
using RHI.Desktop.Cli;

namespace RHI.Core.Tests;

/// <summary>
/// #329: rhi-cli's command line, its MCP server and its agent skill: upstream RHI.Cli's (2.9.6.10) surface, so upstream's
/// docs and skill carry over. The MCP tools/call test goes through a real control socket. One class: these tests set
/// rhi-cli's socket path (a static), so they never run side by side.
/// </summary>
public sealed class CliCommandLineTests : IDisposable
{
    private readonly string _root = ShortTempDir.Create("rc-");
    private string SocketPath => Path.Combine(_root, "rhi-linux", ControlSocket.SocketFileName);

    public CliCommandLineTests() => Program.SocketPathOverride = SocketPath;

    public void Dispose()
    {
        Program.SocketPathOverride = null;
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    /// <summary>Every tool upstream's MCP server lists at 2.9.6.10, by name.</summary>
    private static readonly string[] UpstreamTools =
    [
        "rhi_ping", "rhi_describe", "rhi_list_games", "rhi_game_status", "rhi_install", "rhi_uninstall", "rhi_bulk_install", "rhi_bulk_uninstall",
        "rhi_launch_game", "rhi_check_updates", "rhi_update", "rhi_dlss_status", "rhi_dlss_quick_apply", "rhi_dlss_restore", "rhi_dlss_preset",
        "rhi_dlss_versions", "rhi_dlss_swap", "rhi_dlss_batch_deploy", "rhi_shaders_list", "rhi_shaders_select", "rhi_driver_settings",
        "rhi_settings_get", "rhi_settings_set", "rhi_shaders_deploy", "rhi_display_mode_list", "rhi_display_mode_set", "rhi_game_report",
        "rhi_driver_status", "rhi_game_config", "rhi_add_game", "rhi_refresh", "rhi_edit_game", "rhi_game_size", "rhi_game_times",
        "rhi_game_info", "rhi_game_notes", "rhi_game_overrides", "rhi_custom_dlls", "rhi_reshade_settings", "rhi_reshade_write_all",
        "rhi_optiscaler_settings", "rhi_addons", "rhi_component_config", "rhi_tune_presets", "rhi_tune_game", "rhi_display_mode_edit",
        "rhi_display_layout", "rhi_monitors", "rhi_gyro4all", "rhi_shaders_remove", "rhi_app_update", "rhi_cache_clear", "rhi_zerohook",
        "rhi_ultraplus_manager",
    ];

    [Fact]
    public async Task Mcp_ToolsList_IsUpstreamsList_EachWithAnObjectSchema()
    {
        var reply = await McpServer.HandleMessageAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/list" },
            (_, _) => throw new InvalidOperationException("tools/list never reaches RHI"));

        var tools = reply!["result"]!["tools"]!.AsArray();
        Assert.Equal(UpstreamTools, tools.Select(t => t!["name"]!.GetValue<string>()));
        Assert.All(tools, t => Assert.Equal("object", t!["inputSchema"]!["type"]!.GetValue<string>()));
        var init = await McpServer.HandleMessageAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 0, ["method"] = "initialize" }, (_, _) => null!);
        Assert.Equal("rhi", init!["result"]!["serverInfo"]!["name"]!.GetValue<string>());
        Assert.Null(await McpServer.HandleMessageAsync(new JsonObject { ["method"] = "notifications/initialized" }, (_, _) => null!));
    }

    [Fact]
    public async Task Mcp_ToolsCall_GoesOverTheControlSocketToRhi_AndReturnsItsReply()
    {
        ControlRequest? seen = null;
        using var server = ControlSocketServer.TryStart((request, _) =>
        {
            seen = request;
            return Task.FromResult(ControlReply.Success(new JsonObject { ["name"] = request.Game, ["installed"] = true }));
        }, out var problem, SocketPath);
        Assert.True(server is not null, problem);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var reply = await McpServer.HandleMessageAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = 7, ["method"] = "tools/call",
            ["params"] = new JsonObject
            {
                ["name"] = "rhi_install",
                ["arguments"] = new JsonObject { ["component"] = "reshade", ["game"] = "Cloudpunk", ["store"] = "GOG", ["force"] = true },
            },
        }, (request, timeout) => Program.SendPipeRequestAsync(request, timeout, autoStart: false, cts.Token));

        Assert.Equal(7, reply!["id"]!.GetValue<int>());
        Assert.False(reply["result"]!["isError"]!.GetValue<bool>());
        var payload = JsonNode.Parse(reply["result"]!["content"]![0]!["text"]!.GetValue<string>())!;
        Assert.Equal("Cloudpunk", payload["name"]!.GetValue<string>());
        Assert.Equal(new ControlRequest(ControlPipe.ProtocolVersion, "install", "Cloudpunk", "GOG", "reshade",
            Options: seen!.Options), seen);
        Assert.Equal("true", seen.Options!["force"]);
    }

    [Fact]
    public async Task Mcp_ToolsCall_WithoutRhi_IsAToolError_NotACrash()
    {
        var reply = await McpServer.HandleMessageAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = "rhi_ping", ["arguments"] = new JsonObject() },
        }, (request, timeout) => Program.SendPipeRequestAsync(request, timeout, autoStart: false, CancellationToken.None));

        Assert.True(reply!["result"]!["isError"]!.GetValue<bool>());
        Assert.Contains("not_running", reply["result"]!["content"]![0]!["text"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("ping")]
    [InlineData("list")]
    [InlineData("status", "Game")]
    [InlineData("install", "reshade", "Game", "--force")]
    [InlineData("uninstall", "renodx", "Game", "--store", "Steam")]
    [InlineData("install", "neural-rendering", "Game", "--method", "gitc-uplift")]
    [InlineData("bulk-install", "relimiter", "--games", "A;B|Steam")]
    [InlineData("bulk-uninstall", "relimiter", "--all")]
    [InlineData("launch", "Game", "--safe-mode")]
    [InlineData("check-updates")]
    [InlineData("update", "--all")]
    [InlineData("dlss", "versions")]
    [InlineData("dlss", "swap", "Game", "--sr", "latest")]
    [InlineData("dlss", "batch-deploy", "--all", "--defaults")]
    [InlineData("dlss", "quick-apply", "Game")]
    [InlineData("dlss", "restore", "Game")]
    [InlineData("dlss", "preset", "Game", "--sr", "K")]
    [InlineData("shaders", "list")]
    [InlineData("shaders", "select", "--add", "a,b")]
    [InlineData("shaders", "deploy", "Game")]
    [InlineData("shaders", "remove", "Game")]
    [InlineData("display-mode", "list")]
    [InlineData("display-mode", "set", "HDR", "Game")]
    [InlineData("display-mode", "enable")]
    [InlineData("display-mode", "edit", "HDR", "--set", "RdxPeakNits=800")]
    [InlineData("display-mode", "custom", "Game")]
    [InlineData("display-layout", "list")]
    [InlineData("monitor", "list")]
    [InlineData("tune", "game", "Game", "--dry-run")]
    [InlineData("untune", "Game")]
    [InlineData("gyro4all", "status", "Game")]
    [InlineData("report", "Game")]
    [InlineData("driver", "status")]
    [InlineData("driver-settings", "Game", "--reset")]
    [InlineData("settings")]
    [InlineData("settings", "set", "--language", "en")]
    [InlineData("game", "pin", "Game")]
    [InlineData("game", "add", "Name", "/games/x")]
    [InlineData("game", "launch-args", "Game", "--set", "-dx12")]
    [InlineData("game", "uninstall", "Game", "--force")]
    [InlineData("game", "size", "Game")]
    [InlineData("game", "news", "Game")]
    [InlineData("refresh")]
    [InlineData("custom-dll", "list")]
    [InlineData("reshade-settings", "Game")]
    [InlineData("component-config", "relimiter", "Game", "--set", "A.b=1")]
    [InlineData("app-update")]
    [InlineData("cache", "clear", "staging")]
    [InlineData("zerohook")]
    [InlineData("ultraplus-manager")]
    public void EveryUpstreamCommandLine_ParsesToARequestRhiLinuxKnows(params string[] args)
    {
        var parsed = PipeCommand.Parse(args);

        Assert.Null(parsed.Error);
        Assert.True(ControlAvailability.Known(parsed.Request!.Command), parsed.Request.Command);
    }

    [Fact]
    public void AGameNameWithSpaces_StaysOneArgument_AndTheOptionsKeepUpstreamsNames()
    {
        var parsed = PipeCommand.Parse(["display-mode", "set", "HDR 1000", "Baldur's Gate 3", "--store", "GOG"]);

        Assert.Equal(new ControlRequest(ControlPipe.ProtocolVersion, "display-mode-set", "Baldur's Gate 3", "GOG", Value: "HDR 1000"), parsed.Request);
        Assert.Equal("Unknown or incomplete option '--frobnicate'.", PipeCommand.Parse(["list", "--frobnicate"]).Error);
        Assert.NotNull(PipeCommand.Parse(["status"]).Error);
    }

    [Fact]
    public async Task WithoutRhi_TheCliExitsNotRunning_AndErrorsMapToUpstreamsExitCodes()
    {
        var exit = await Program.SendAsync(new ControlRequest(ControlPipe.ProtocolVersion, "ping"), TimeSpan.FromSeconds(3), autoStart: false);

        Assert.Equal(3, exit);
        Assert.Equal(2, Program.ExitCodeFor(ControlErrorCodes.Usage));
        Assert.Equal(5, Program.ExitCodeFor(ControlErrorCodes.Busy));
        Assert.Equal(5, Program.ExitCodeFor(ControlErrorCodes.Loading));
        Assert.Equal(1, Program.ExitCodeFor(ControlErrorCodes.NotAvailable));
        Assert.Equal(1, Program.ExitCodeFor(ControlErrorCodes.NeedsConfirmation));
    }

    [Fact]
    public void Ping_WarnsWhenRhiAndRhiCliComeFromDifferentBuilds()
    {
        var same = (JsonObject)Program.WithVersionCheck(new JsonObject { ["version"] = Skill.Version })!;
        var other = (JsonObject)Program.WithVersionCheck(new JsonObject { ["version"] = "0.0.1" })!;

        Assert.Null(same["warning"]);
        Assert.Equal(Skill.Version, same["cliVersion"]!.GetValue<string>());
        Assert.Contains("0.0.1", other["warning"]!.GetValue<string>());
    }

    [Fact]
    public void Skill_InstallsStampedIntoEachFolderOnce_AndUninstallRemovesOnlyItsOwnFile()
    {
        var agents = Path.Combine(_root, "agents", "skills");
        var claude = Path.Combine(_root, "claude", "skills");
        Directory.CreateDirectory(claude);
        Directory.CreateDirectory(Path.GetDirectoryName(agents)!);
        Directory.CreateSymbolicLink(agents, claude); // ~/.agents/skills is often a link to another agent's folder

        var installed = Skill.Install([agents, claude]);

        Assert.Empty(installed.Failed);
        var file = Assert.Single(installed.Done);
        var text = File.ReadAllText(file);
        Assert.True(Skill.IsThisSkill(text));
        Assert.Contains($"rhi-version: {Skill.Version}", text);
        Assert.Contains("rhi-cli: '", text);
        Assert.DoesNotContain("RHI.Cli.exe", text);

        var other = Path.Combine(_root, "other", "skills");
        Directory.CreateDirectory(Path.Combine(other, Skill.Name));
        File.WriteAllText(Path.Combine(other, Skill.Name, "SKILL.md"), "---\nname: someone-else\n---\n");
        var removed = Skill.Uninstall([claude, other]);
        Assert.Single(removed.Done);
        Assert.Single(removed.Failed); // another skill under the same folder name is left alone
        Assert.False(File.Exists(Path.Combine(claude, Skill.Name, "SKILL.md")));
        Assert.True(File.Exists(Path.Combine(other, Skill.Name, "SKILL.md")));
    }

    [Fact]
    public void Skill_StampKeepsQuotesInAPathYamlSafe()
    {
        var stamped = Skill.Stamp("---\nname: rhi-cli\nmetadata:\n  rhi-version: source\n  rhi-cli: source\n---\n", "2.9.4", "/home/o'neil/rhi-cli");

        Assert.Contains("  rhi-version: 2.9.4\n", stamped);
        Assert.Contains("  rhi-cli: '/home/o''neil/rhi-cli'\n", stamped);
    }
}

/// <summary>#329 review r1 (S7, S11): the MCP stdio server answers a wrong argument with a JSON-RPC error and keeps going.</summary>
public sealed class CliMcpRobustnessTests
{
    private static async Task<List<JsonNode>> RunAsync(params string[] lines)
    {
        var sent = new List<ControlRequest>();
        using var input = new StringReader(string.Join("\n", lines) + "\n");
        using var output = new StringWriter();
        var exit = await McpServer.RunAsync(input, output, (request, _) =>
        {
            sent.Add(request);
            return Task.FromResult<ControlReply?>(ControlReply.Success(new JsonObject { ["command"] = request.Command }));
        });
        Assert.Equal(0, exit);
        return output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonNode.Parse(l)!).ToList();
    }

    [Fact]
    public async Task AWrongArgumentType_IsAJsonRpcError_AndTheNextCallStillWorks()
    {
        var replies = await RunAsync(
            """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"rhi_game_status","arguments":{"game":true}}}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"rhi_ping","arguments":{}}}""");

        Assert.Equal(2, replies.Count);
        Assert.Equal(1, replies[0]["id"]!.GetValue<int>());
        Assert.Equal(-32602, replies[0]["error"]!["code"]!.GetValue<int>());
        Assert.Equal(2, replies[1]["id"]!.GetValue<int>());
        Assert.False(replies[1]["result"]!["isError"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("\"yes\"")]
    [InlineData("1")]
    [InlineData("\"true\"")]
    [InlineData("null")] // #329 review r2 (S7): an explicit null isn't a boolean either
    public async Task AFlagThatIsntAJsonBoolean_IsRefused_BeforeAnythingIsSent(string force)
    {
        var replies = await RunAsync(
            "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"rhi_install\",\"arguments\":{\"component\":\"reshade\",\"game\":\"G\",\"force\":" + force + "}}}");

        Assert.Equal(-32602, replies.Single()["error"]!["code"]!.GetValue<int>());
        Assert.Contains("force", replies.Single()["error"]!["message"]!.GetValue<string>());
    }
}

/// <summary>#329 review r1 (S12, S13): the skill's write and the RHI --start launches.</summary>
public sealed class CliLaunchAndSkillSafetyTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-cli-safety-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void SkillInstall_NeverWritesThroughALinkPlantedAtAPredictableTemporaryName()
    {
        var skills = Directory.CreateDirectory(Path.Combine(_root, "skills")).FullName;
        var skillDir = Directory.CreateDirectory(Path.Combine(skills, Skill.Name)).FullName;
        var victim = Path.Combine(_root, "victim.txt");
        File.WriteAllText(victim, "keep me");
        File.CreateSymbolicLink(Path.Combine(skillDir, "SKILL.md.tmp"), victim);

        var outcome = Skill.Install([skills]);

        Assert.Empty(outcome.Failed);
        Assert.Equal("keep me", File.ReadAllText(victim));
        Assert.True(Skill.IsThisSkill(File.ReadAllText(Path.Combine(skillDir, "SKILL.md"))));
        Assert.Equal(["SKILL.md", "SKILL.md.tmp"], Directory.GetFileSystemEntries(skillDir).Select(p => Path.GetFileName(p)!).Order().ToArray());
    }

    [Fact]
    public void Start_LaunchesOnlyTheRhiThatShipsWithThisRhiCli()
    {
        var install = Directory.CreateDirectory(Path.Combine(_root, "opt")).FullName;
        File.WriteAllText(Path.Combine(install, "RHI"), "");
        var cli = Path.Combine(install, "rhi-cli");
        var planted = Path.Combine(_root, "evil.AppImage");
        File.WriteAllText(planted, "");

        // An APPIMAGE inherited from somewhere else (rhi-cli isn't running from a mounted AppImage): the RHI beside it
        Assert.Equal(Path.Combine(install, "RHI"),
            Program.RhiToLaunch(cli, name => name switch { "APPIMAGE" => planted, _ => null }, mountInfo: "", runningImages: [planted]));

        // From an AppImage: the image whose runtime mounted rhi-cli's folder (the FUSE mount at APPDIR is named after it,
        // and a process of ours runs exactly that file), never another one
        var mount = Directory.CreateDirectory(Path.Combine(_root, ".mount_RHIabc", "usr", "bin")).FullName;
        var image = Path.Combine(_root, "RHI-Linux.AppImage");
        File.WriteAllText(image, "");
        var mountedCli = Path.Combine(mount, "rhi-cli");
        File.WriteAllText(Path.Combine(mount, "RHI"), "");
        var appDir = Path.GetFullPath(Path.Combine(mount, "..", ".."));
        var mountInfo = $"651 285 0:75 / {appDir} ro,nosuid,nodev,relatime shared:619 - fuse.RHI-Linux.AppImage RHI-Linux.AppImage ro,user_id={RHI.CliProtocol.ControlSocket.CurrentUid},group_id=1000\n";
        string? Env(string name) => name switch { "APPIMAGE" => image, "APPDIR" => appDir, _ => null };
        Assert.Equal(image, Program.RhiToLaunch(mountedCli, Env, mountInfo, runningImages: [image]));
        // APPIMAGE names another file than the one mounted: nothing is launched (not even the mount's own RHI, which goes
        // away with the mount when rhi-cli exits)
        string? Spoofed(string name) => name switch { "APPIMAGE" => planted, "APPDIR" => appDir, _ => null };
        Assert.Null(Program.RhiToLaunch(mountedCli, Spoofed, mountInfo, runningImages: [image, planted]));
        // The right name but no process of ours runs that file (a copy put where APPIMAGE points): nothing
        Assert.Null(Program.RhiToLaunch(mountedCli, Env, mountInfo, runningImages: []));
        // No RHI beside rhi-cli and no AppImage: nothing
        Assert.Null(Program.RhiToLaunch(Path.Combine(_root, "rhi-cli"), _ => null, mountInfo: "", runningImages: []));
    }
}
