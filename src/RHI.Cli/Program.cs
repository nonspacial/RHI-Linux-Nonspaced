// rhi-cli -- drives a running RHI over its control socket and prints JSON, or runs as a native stdio MCP server
// (upstream RHI.Cli at 2.9.6.10, #329). One request per run: connect, send one line, read one line, exit. RHI does
// the work through its own code.

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RHI.CliProtocol;

namespace RHI.Cli;

public static class Program
{
    private const int ExitOk = 0, ExitError = 1, ExitUsage = 2, ExitNotRunning = 3, ExitTimeout = 4, ExitBusy = 5;

    private static readonly JsonSerializerOptions Pretty = new(ControlPipe.Json) { WriteIndented = true };

    /// <summary>Test seam: the control socket (default <see cref="ControlSocket.DefaultPath"/>).</summary>
    internal static string? SocketPathOverride { get; set; }

    private static string? SocketPath => SocketPathOverride ?? ControlSocket.DefaultPath(out _);

    internal static readonly string Usage = $"""
        Usage: rhi-cli <command> [arguments] [--store <store>] [--timeout <seconds>] [--start]

          ping                                  Is RHI running? Its version and game count
          list                                  Every game: name, store, folder, installed components
          status <game>                         One game: folder, API, engine, every component
          install <component> <game> [--force]  Install the way the component's button does (--force skips prompts)
          uninstall <component> <game>          Remove it the way the button does
          install neural-rendering <game> [--method gitc-uplift] [--addon-version 2.1.0] [--nr-dll-version 310.9.16] [--force]
                                                Install a Neural Rendering method like the section's Install button
                                                (default: the method the section shows; another method is replaced)
          bulk-install <component> (--all | --games "A;B") [--store <store>] [--force] [--reinstall]
                                                Install, update, or reinstall a component across multiple/all games in one batch
          bulk-uninstall <component> (--all | --games "A;B") [--store <store>]
                                                Uninstall a component across multiple/all games in one batch
          launch <game> [--safe-mode]           Launch a game through RHI (display mode + args + tracking)
                                                --safe-mode: without the mods RHI installed, until the game closes
          check-updates                         Check for component/mod updates across the library
          update <game> | update --all          Update outdated components on one game or all games
          dlss versions                         List available DLSS/Streamline versions from manifest
          dlss status <game>                    Detected DLSS DLL versions and NVAPI presets
          dlss swap <game> [--sr 310.9.16|latest] [--rr ...] [--fg ...] [--nr ...] [--streamline latest]
                                                Swap individual DLSS and Streamline DLL versions in a game
          dlss batch-deploy (--all | --games "A;B") [--sr latest] [--rr ...] [--fg ...] [--nr ...] [--streamline latest] [--sr-preset K] [--defaults]
                                                Batch deploy DLSS/Streamline DLLs and presets across multiple or all games
          dlss quick-apply <game>               Apply RHI's default DLSS DLLs, presets, and render scales
          dlss restore <game>                   Restore backed-up DLSS DLLs and reset NVAPI presets
          dlss preset <game> [--sr K] [--rr E] [--fg ...] [--nr ...] [--sr-scale 67] [--rr-scale 67]
                                                Set per-game NVIDIA DLSS presets / render scales
          shaders list                          List all ReShade shader packs (cached, selected, repo URL)
          shaders select [--add id1,id2] [--remove id3]
                                                Enable or disable global ReShade shader packs
          shaders deploy <game>                 Download (if needed) and deploy selected shader packs
          display-mode list                     List defined RHI Display Modes
          shaders remove <game>                 Remove RHI's shader packs from a game and set its Shaders to Off
          display-mode set <mode> [<game>]      Switch all games or one game to <mode> (or "Off")
          display-mode enable|disable|options   Turn Display Modes on or off, or list what a mode can change
          display-mode add|edit <mode> [--set Name=Value]... [--unset "A;B"]
          display-mode rename <mode> <new name> | move <mode> up|down | delete <mode> [--force]
                                                Create and edit Display Modes
          display-mode custom <game> [--set Name=Value]... [--unset "A;B"] [--delete [--force]]
                                                Read, set or delete one game's Custom mode
          display-layout list                   Which displays are on while a game runs, and the saved layouts
          display-layout default <layout> | game <game> [<layout>|settings]
                                                Set it for every game or one game: off, extend, duplicate,
                                                "only <monitor>" or a saved layout's name
          display-layout save <name> | rename <name> <new name> | delete <name> [--force]
                                                Save the current display layout, rename or delete a saved one
          monitor list                          Monitors with HDR state and colour profiles
          monitor color-profile <monitor> [<profile>]
                                                Read or switch a monitor's colour profile
          tune list | tune options              Tune presets and tuned games | every setting a preset can have
          tune game <game> [--preset "RHI Tuned"] [--dry-run] [--force]
                                                Set a game up with a Tune preset (--dry-run: only show the plan)
          untune <game> [--dry-run]             Undo what Tune changed in a game
          tune preset add|edit <name> [--copy-from <preset>|empty] [--set Name=Value]... [--unset "A;B"]
          tune preset rename <name> <new name> | move <name> up|down | hide|show|reset|delete <name> [--force]
                                                Create and edit Tune presets
          gyro4all status|install|adopt|uninstall|fix-runtimes <game> [--dll-name winmm.dll|version.dll|gyro4all.asi] [--force]
                                                Gyro aiming: install, or take over a copy installed by hand
          report <game>                         Return RHI's diagnostic report (Markdown, in the JSON reply)
          driver status | driver check          Show (or refresh) installed vs. latest NVIDIA driver
          driver-settings <game> [--fps 120|off] [--vsync ...] [--low-latency Ultra] [--power ...] [--smooth-motion On|Off] [--fg-mode Default|Fixed|Dynamic] [--fg-count 2x..6x|app] [--fg-max 3x..6x|global] [--fg-target max|120|global] [--bg-fps global|off|30]
                                                Read or set per-game NVIDIA Driver Settings & Multi Frame Gen
          driver-settings <game> --reset [--force]
                                                Reset a game's NVIDIA profile (not on Linux: no driver profile under Wine/Proton)
          settings                              Show RHI's current global settings snapshot
          settings set [--language {CliText.Languages}] [--beta on|off] [--driver-branch GameReady|Studio] [--default-* ...] [--global-bg-fps off|30] [--reshade-banner shown|hidden] [--check-dxvk on|off] [--check-luma on|off] [--restart]
                                                Change global RHI settings (pass --restart to apply language)
          game hide|unhide|pin|unpin <game>     Hide/unhide or pin/unpin a game
          game mods-back <game>                 End safe mode by hand (they come back on their own when the game closes)
          game add <name> <path>                Manually add a game by folder or .exe path
          game launch-args <game> [--set "<args>" | --clear]
                                                Read, set, or clear per-game launch arguments
          game remove <game> [--uninstall-components] [--force]
                                                Remove a game from RHI
          game uninstall <game> [--keep-folder] [--ask-in-steam] [--force]
                                                Uninstall the game itself and clean up after it (--ask-in-steam: let Steam do it)
          game set-folder <game> <path> [--move-mods] [--force] | game reset-folder <game> [--move-mods]
                                                Change a game's install folder, or go back to the detected one
          game overrides <game> [--exe <path>|auto] [--api dx8..dx12|vulkan|opengl|auto] [--bitness 32|64|auto] [--exclude-updates dxvk,luma] [--include-updates ...] [--force]
                                                Read or set the launch executable, graphics API and bitness
          game size <game>                      Size of the whole game folder on disk
          game times <game>                     How long it takes to beat (from IGDB), and how long you've played it
          game activity <game>                  When you played it: per day, and the last sessions
          game changes <game>                   Components installed, updated or removed, and updates of the game
          game news <game>                      The game's news from Steam (games from other stores too, if they're on Steam)
          game about <game>                     Description, release date, developer, genres and reviews from Steam
          game notes <game> [--set "<text>" | --clear]
                                                Read, replace or remove your notes for a game
          refresh [<game>] [--full]             Rescan for games and components (--full drops every cache, or only the named game's)
          custom-dll list [<game>]              DLLs in RHI's custom DLL folder, and the ones in a game
          custom-dll install <dll> <game> [--as dxgi.dll] [--force]
          custom-dll uninstall <dll>|all <game>
          reshade-settings <game> [--channel stable|nightly|no-addons|legacy|legacy-no-addons|custom|6.3.3] [--legacy-version 6.3.3]
                   [--custom-file <dll>] [--dll-name d3d11.dll|default] [--shaders global|custom|off|id1,id2|global+id1,id2]
                   [--presets "A.ini;B.ini" [--preset-shaders]] [--ini <file>] [--force]
                                                Read or set a game's ReShade channel, DLL name, shaders and presets;
                                                --ini replaces its ReShade.ini with one from RHI's reshade-inis folder
          reshade-write-all                     Write RHI's saved ReShade settings to every game's reshade.ini
          optiscaler-settings <game> [--channel Nightly] [--release latest|<tag>|yyyymmdd] [--dll-name <dll>|default] [--reinstall] [--force]
                                                Read or set a game's OptiScaler version and DLL name
          addons <game> [--mode global|select|global+select|off] [--select "A;B"] [--force]
                                                Read or set which ReShade add-ons a game gets
                                                (global+select = the global ones plus the selected ones)
          component-config <component> <game> [--filter <text>] [--set Section.Key=Value]... [--dll-name <dll>] [--force]
                                                Read or change the settings file of relimiter, display-commander, optiscaler,
                                                bfi-presenter, 20-30-fg-unlock or hsf (--dll-name: display-commander only)
          app-update [check|install|stable] [--force]
                                                Update RHI itself, or go from a beta back to the stable version
          cache clear staging|nvidia-shaders [--force]
                                                Delete RHI's downloaded files or NVIDIA's shader caches
          zerohook [status|open|update|remove] [--force]
          ultraplus-manager [status|open|install] [--force]
                                                The top bar's ZeroHook and Ultra+ Mod Manager
          mcp [--start]                         Run as a native stdio MCP server for AI clients
          skill [--install|--uninstall] [--dir <dir>]
                                                Print or install/remove the agent skill
          describe                              Commands, exit codes, and what the running RHI can install
          --version                             rhi-cli's version (always the same as its RHI's)

        Options:
          --store <store>                       Disambiguate games owned on multiple stores (Steam, Heroic, Lutris, Manual...)
          --timeout <seconds>                   Override request timeout
          --start                               Start RHI --minimized and wait until ready if not running

        Components and extras come from RHI: run describe for their names. Any spelling works
        (case, spaces, dashes and underscores are ignored). Game names are as RHI shows them.
        RHI Linux has upstream's commands; one it can't do (yet) answers the error not_available.
        """;

    public static async Task<int> Main(string[] args)
    {
        UseUtf8();
        switch (args.FirstOrDefault())
        {
            case null:
                Console.Out.WriteLine(Usage);
                return ExitUsage;
            case "-h" or "--help" or "help":
                Console.Out.WriteLine(Usage);
                return ExitOk;
            case "--version":
                Console.Out.WriteLine($"rhi-cli {Skill.Version}");
                return ExitOk;
            case "describe":
                return await DescribeAsync();
            case "skill":
                return RunSkill(args[1..]);
            case "mcp":
                bool mcpAutoStart = args.Skip(1).Contains("--start", StringComparer.OrdinalIgnoreCase);
                return await McpServer.RunAsync(mcpAutoStart);
        }

        var parsed = PipeCommand.Parse(args);
        if (parsed.Error is { } usageError)
            return Fail(ExitUsage, "usage", usageError, "Run rhi-cli --help.");
        return await SendAsync(parsed.Request!, parsed.Timeout, parsed.AutoStart);
    }

    /// <summary>UTF-8 out and err, so game names keep their ™ and accents whatever the locale says.</summary>
    private static void UseUtf8()
    {
        var utf8 = new UTF8Encoding(false);
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true });
        Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
    }

    // ── skill ────────────────────────────────────────────────────────────────

    internal static int RunSkill(string[] args)
    {
        bool install = false, uninstall = false;
        var dirs = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--install") install = true;
            else if (args[i] == "--uninstall") uninstall = true;
            else if (args[i] == "--dir" && i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1])) dirs.Add(args[++i]);
            else return Fail(ExitUsage, "usage", $"Unknown or incomplete option '{args[i]}' for 'skill'.", "Run rhi-cli --help.");
        }
        if (install && uninstall)
            return Fail(ExitUsage, "usage", "Pick one of --install and --uninstall.", "Run rhi-cli --help.");

        if (!install && !uninstall && dirs.Count == 0)
        {
            Console.Out.Write(Skill.Text());
            return ExitOk;
        }

        var targets = dirs.Count > 0 ? dirs : Skill.DefaultTargets();
        var outcome = uninstall ? Skill.Uninstall(targets) : Skill.Install(targets);
        var result = new JsonObject
        {
            ["skill"] = Skill.Name,
            ["version"] = Skill.Version,
            [uninstall ? "removed" : "installed"] = new JsonArray(outcome.Done.Select(f => (JsonNode)f).ToArray()),
        };
        if (outcome.Failed.Count > 0)
            result["failed"] = new JsonArray(outcome.Failed.Select(f => (JsonNode)f).ToArray());
        Console.Out.WriteLine(result.ToJsonString(Pretty));
        return outcome.Failed.Count == 0 ? ExitOk : ExitError;
    }

    // ── Socket commands ──────────────────────────────────────────────────────

    internal static async Task<int> SendAsync(ControlRequest request, TimeSpan timeout, bool autoStart)
    {
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            ControlReply? reply;
            try
            {
                reply = await SendPipeRequestAsync(request, timeout, autoStart, cts.Token);
            }
            catch (ControlBusyException)
            {
                return Fail(ExitBusy, ControlErrorCodes.Busy, "RHI is running, but all its connections are busy.",
                            "Nothing was sent; retry in a few seconds.");
            }
            catch (ControlUnavailableException ex)
            {
                return Fail(ExitNotRunning, "not_running", ex.Sentence,
                            "Run rhi-cli from your desktop session, where XDG_RUNTIME_DIR is your private /run/user/<uid> folder.");
            }
            catch (TimeoutException)
            {
                return Fail(ExitNotRunning, "not_running", "RHI isn't running, or its RHI.Cli setting is off.",
                            "Start RHI (or pass --start), or turn on Settings › General › RHI.Cli (scripts and agents), then retry.");
            }

            if (reply == null)
                return Fail(ExitError, "internal", "RHI closed the connection without a reply.", "Check RHI's log.");
            if (!reply.Ok)
            {
                var error = reply.Error ?? new ControlError(ControlErrorCodes.Internal, "RHI sent an error without details.");
                return Fail(ExitCodeFor(error.Code), error.Code, error.Message, error.Hint);
            }

            var result = request.Command == "ping" ? WithVersionCheck(reply.Result) : reply.Result;
            Console.Out.WriteLine(result?.ToJsonString(Pretty) ?? "null");
            return ExitOk;
        }
        catch (OperationCanceledException)
        {
            return Fail(ExitTimeout, "timeout", $"No reply within {timeout.TotalSeconds:0} s.",
                        "An install may still be running in RHI: run status before retrying, or raise --timeout.");
        }
        catch (UnauthorizedAccessException)
        {
            return Fail(ExitError, "access_denied", "RHI refused the connection.",
                        "rhi-cli only talks to an RHI running as your user, over a socket only you can open.");
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException)
        {
            return Fail(ExitError, "internal", "The connection to RHI broke.", "Retry; RHI's log says why when it was RHI's side.");
        }
        catch (JsonException)
        {
            return Fail(ExitError, "internal", "RHI's reply wasn't valid JSON.", "Use the rhi-cli that came with this RHI.");
        }
    }

    /// <summary>Sends a request to RHI, optionally starting RHI --minimized and waiting until it is ready.</summary>
    internal static async Task<ControlReply?> SendPipeRequestAsync(
        ControlRequest request, TimeSpan timeout, bool autoStart, CancellationToken cancellationToken)
    {
        try
        {
            return await RequestAsync(request, timeout, cancellationToken);
        }
        catch (TimeoutException ex) when (autoStart && ex is not ControlUnavailableException)
        {
            if (!TryLaunchRhiMinimized()) throw;
            await WaitForRhiReadyAsync(timeout, cancellationToken);
            return await RequestAsync(request, timeout, cancellationToken);
        }
    }

    /// <summary>
    /// The RHI this rhi-cli came with, started minimised and detached (its own session, no terminal, no output into a
    /// pipe or an MCP client's stdout): the AppImage itself when rhi-cli runs from one ($APPIMAGE; its mount goes away
    /// when rhi-cli exits), else the RHI executable beside rhi-cli. Never anything else.
    /// </summary>
    /// <summary>
    /// S13: the RHI this rhi-cli ships with, or null. From an AppImage (rhi-cli runs from under <c>$APPDIR</c>): the image
    /// <c>$APPIMAGE</c> names, only when <c>$APPDIR</c> is our FUSE mount named after that file and a process of ours runs
    /// exactly that file (its runtime, serving the mount); never the mount's own RHI, which goes away with the mount.
    /// Otherwise the RHI executable beside rhi-cli. Never an inherited path.
    /// </summary>
    /// <param name="mountInfo">The text of /proc/self/mountinfo.</param>
    /// <param name="runningImages">The files our processes run (/proc/&lt;pid&gt;/exe of this user's processes).</param>
    internal static string? RhiToLaunch(string? processPath, Func<string, string?> environment, string mountInfo, IReadOnlyCollection<string> runningImages)
    {
        if (string.IsNullOrEmpty(processPath)) return null;
        var self = Path.GetFullPath(processPath);
        var appDir = environment("APPDIR");
        if (!string.IsNullOrEmpty(appDir) && Path.IsPathRooted(appDir)
            && self.StartsWith(Path.GetFullPath(appDir).TrimEnd('/') + "/", StringComparison.Ordinal))
        {
            var image = environment("APPIMAGE");
            if (string.IsNullOrEmpty(image) || !Path.IsPathRooted(image) || !File.Exists(image)) return null;
            var real = RealFile(image);
            var mountPoint = Path.GetFullPath(appDir).TrimEnd('/');
            var ours = $"user_id={RHI.CliProtocol.ControlSocket.CurrentUid},";
            var mounted = mountInfo.Split('\n').Any(line =>
            {
                var fields = line.Split(' ');
                var dash = Array.IndexOf(fields, "-");
                return dash > 4 && dash + 3 < fields.Length && fields[4] == mountPoint
                       && fields[dash + 1] == "fuse." + Path.GetFileName(real) && fields[dash + 3].Contains(ours, StringComparison.Ordinal);
            });
            return mounted && runningImages.Any(exe => RealFile(exe) == real) ? image : null;
        }
        var beside = Path.Combine(Path.GetDirectoryName(self)!, "RHI");
        return File.Exists(beside) ? beside : null;
    }

    private static string RealFile(string path)
    {
        try { return new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? Path.GetFullPath(path); }
        catch (IOException) { return Path.GetFullPath(path); }
    }

    /// <summary>The files this user's processes run (/proc/&lt;pid&gt;/exe; another user's can't be read).</summary>
    private static IReadOnlyCollection<string> RunningImages()
    {
        var images = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dir in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(dir), out _)) continue;
            try
            {
                if (new FileInfo(Path.Combine(dir, "exe")).LinkTarget is { } exe) images.Add(exe);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return images;
    }

    private static bool TryLaunchRhiMinimized()
    {
        string mountInfo;
        try { mountInfo = File.ReadAllText("/proc/self/mountinfo"); }
        catch (IOException) { mountInfo = ""; }
        var rhi = RhiToLaunch(Environment.ProcessPath, Environment.GetEnvironmentVariable, mountInfo,
                              Environment.GetEnvironmentVariable("APPDIR") is { Length: > 0 } ? RunningImages() : []);
        if (rhi is null) return false;
        if (!File.Exists(rhi)) return false;
        try
        {
            var start = new ProcessStartInfo("/bin/sh")
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(rhi)!,
            };
            // $0 is the program: never part of the script text
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("if command -v setsid >/dev/null 2>&1; then setsid \"$0\" --minimized; else \"$0\" --minimized; fi </dev/null >/dev/null 2>&1 &");
            start.ArgumentList.Add(rhi);
            using var shell = Process.Start(start);
            shell?.WaitForExit(5000);
            return shell != null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return false;
        }
    }

    private static async Task WaitForRhiReadyAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        var ping = new ControlRequest(ControlPipe.ProtocolVersion, "ping");
        while (DateTime.UtcNow < deadline && !cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(500, cancellationToken);
            try
            {
                var reply = await RequestAsync(ping, TimeSpan.FromSeconds(2), cancellationToken);
                if (reply is { Ok: true, Result: JsonObject obj } && obj["loading"]?.GetValue<bool>() == false)
                    return;
            }
            catch (TimeoutException) { /* still starting */ }
            catch (ControlBusyException) { /* starting, and busy */ }
            catch (IOException) { /* socket opening */ }
        }
        throw new TimeoutException("RHI did not finish starting within the timeout.");
    }

    /// <summary>Connects (TimeoutException when nothing answers in 2 s), sends the request and reads the reply.</summary>
    private static Task<ControlReply?> RequestAsync(ControlRequest request, TimeSpan timeout, CancellationToken cancellationToken)
        => ControlSocketClient.RequestAsync(request, TimeSpan.FromMilliseconds(Math.Min(2000, timeout.TotalMilliseconds)), cancellationToken, SocketPath);

    /// <summary>The commands and codes, plus what the running RHI can install (its names come from RHI, not from here).</summary>
    private static async Task<int> DescribeAsync()
    {
        var info = Describe();
        var timeout = TimeSpan.FromSeconds(10);
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            var reply = await RequestAsync(new ControlRequest(ControlPipe.ProtocolVersion, "describe"), timeout, cts.Token);
            info["rhi"] = reply is { Ok: true } ? reply.Result?.DeepClone() : reply?.Error?.Message ?? "RHI sent no reply.";
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException
                                      or OperationCanceledException or JsonException or System.Net.Sockets.SocketException)
        {
            info["rhi"] = "Start RHI to list the components and extras it can install (" + ex.GetType().Name + ").";
        }
        Console.Out.WriteLine(info.ToJsonString(Pretty));
        return ExitOk;
    }

    /// <summary>rhi-cli and RHI ship together; a different version means an old copy of one of them.</summary>
    internal static JsonNode? WithVersionCheck(JsonNode? ping)
    {
        if (ping is not JsonObject result) return ping;
        var rhiVersion = result["version"]?.GetValue<string>();
        result["cliVersion"] = Skill.Version;
        if (rhiVersion != null && rhiVersion != Skill.Version)
            result["warning"] = $"rhi-cli {Skill.Version} is talking to RHI {rhiVersion}. "
                              + "Use the rhi-cli that came with that RHI, then run 'rhi-cli skill --install'.";
        return result;
    }

    internal static int ExitCodeFor(string code) => code switch
    {
        ControlErrorCodes.Usage => ExitUsage,
        ControlErrorCodes.Busy or ControlErrorCodes.Loading => ExitBusy,
        _ => ExitError,
    };

    private static int Fail(int exit, string code, string message, string? hint = null)
    {
        var error = new JsonObject { ["code"] = code, ["message"] = message };
        if (hint != null) error["hint"] = hint;
        Console.Error.WriteLine(new JsonObject { ["error"] = error }.ToJsonString(ControlPipe.Json));
        return exit;
    }

    private static JsonObject Describe() => new()
    {
        ["version"] = Skill.Version,
        ["protocol"] = ControlPipe.ProtocolVersion,
        ["commands"] = new JsonArray(
            "ping", "list", "status <game>", "install <component> <game>", "uninstall <component> <game>",
            "launch <game> [--safe-mode]", "check-updates", "update <game> | update --all",
            "dlss status|quick-apply|restore|preset <game>",
            "shaders list | shaders deploy <game>",
            "display-mode list | display-mode set <mode> [<game>]",
            "report <game>", "driver status | driver check",
            "game hide|unhide|pin|unpin|launch-args|mods-back <game>",
            "game add <name> <path>",
            "game remove|uninstall|reset-folder|overrides <game>", "game set-folder <game> <path>",
            "refresh [<game>] [--full]",
            "custom-dll list [<game>]", "custom-dll install|uninstall <dll> <game>",
            "reshade-settings <game>", "reshade-write-all", "optiscaler-settings <game>", "addons <game>",
            "component-config <component> <game> [--set Section.Key=Value]",
            "mcp [--start]",
            "skill [--install|--uninstall] [--dir <skills dir>]", "describe", "--version"),
        ["options"] = new JsonArray("--store <store>", "--timeout <seconds>", "--start"),
        ["exitCodes"] = new JsonObject
        {
            ["0"] = "ok: the result is on stdout",
            ["1"] = "error: not_found, ambiguous, refused, failed, needs_confirmation, not_available, access_denied, version_mismatch, internal",
            ["2"] = "usage",
            ["3"] = "not_running",
            ["4"] = "timeout: an install may still be running in RHI",
            ["5"] = "busy (another change running, or all connections taken) or loading: nothing was done, retry",
        },
        ["errors"] = "stderr: {\"error\":{\"code\",\"message\",\"hint\"}}",
    };
}
