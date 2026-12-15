using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.DisplayModes;
using RHI.Platform.Linux.Displays;
using RHI.Platform.Linux.Hdr;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// w15/driver-displays (#371 Monitors, #372 Display layout on launch, #373 Texture Filtering / G-SYNC per monitor /
/// background FPS limit, #374 NVIDIA Linux driver check), the platform side. kscreen-doctor never runs: a fake runner
/// answers with recorded <c>kscreen-doctor -j</c> / <c>-o</c> output (a desktop's two monitors, one with HDR, and a
/// nested virtual KWin's two outputs) and records every argument vector RHI would run.
/// </summary>
public sealed class DriverDisplaysPlatformTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rhi-dd-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        foreach (var process in _sleepers)
            try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { }
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string ChangesRoot => Path.Combine(_root, "state", "monitor-change");

    private MonitorChangeStore Store() => new(ChangesRoot);

    private string[] ChangeFolders() => Directory.Exists(ChangesRoot) ? Directory.GetDirectories(ChangesRoot) : [];

    /// <summary>A real process standing for another process (a watchdog), whose cmdline can carry the watchdog flag and folder.</summary>
    private readonly List<System.Diagnostics.Process> _sleepers = [];

    private System.Diagnostics.Process Sleeper(params string[] extra)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("/bin/sh") { UseShellExecute = false };
        // A loop, so sh never execs into sleep (which would drop the flag and folder from its cmdline); a killed one leaves at most a 1 s sleep.
        foreach (var a in new[] { "-c", "while :; do sleep 1; done" }.Concat(extra)) psi.ArgumentList.Add(a);
        var process = System.Diagnostics.Process.Start(psi)!;
        _sleepers.Add(process); // killed in Dispose too, whatever an assertion did
        return process;
    }

    private static ProcessOwner OwnerOf(System.Diagnostics.Process process)
    {
        for (var i = 0; i < 50 && RHI.Platform.Linux.Hdr.DisplayModeSwitcher.ProcessStartTicks(process.Id) is null; i++) Thread.Sleep(10);
        return new(process.Id, RHI.Platform.Linux.Hdr.DisplayModeSwitcher.ProcessStartTicks(process.Id));
    }

    private static readonly ProcessOwner Dead = new(int.MaxValue - 7, 1);

    internal static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "kscreen", name));

    /// <summary>A kscreen-doctor that answers -j / -o from recorded text and records what else it is asked to run.</summary>
    internal sealed class FakeKScreen
    {
        public string Json;
        public string? Text;
        public readonly List<IReadOnlyList<string>> Applied = [];
        public Func<IReadOnlyList<string>, ExternalProcessResult>? Answer;
        /// <summary>Like KWin, a mode that was applied shows in the next read (off: a refusal that still exits 0).</summary>
        public bool TakesModes = true;
        public readonly string Bin;

        public FakeKScreen(string root, string json, string? text = null)
        {
            Json = json;
            Text = text;
            Bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
            File.WriteAllText(Path.Combine(Bin, KScreenDoctorRunner.Tool), "");
        }

        public KScreenDoctorRunner Runner() => new(name => name == "PATH" ? Bin : null, (tool, args, _) =>
        {
            Assert.Equal(Path.Combine(Bin, KScreenDoctorRunner.Tool), tool);
            lock (Applied)
            {
                if (args is ["-j"]) return Task.FromResult(new ExternalProcessResult(0, Json, ""));
                if (args is ["-o"]) return Task.FromResult(Text is null ? new ExternalProcessResult(1, "", "no") : new ExternalProcessResult(0, Text, ""));
                Applied.Add(args.ToArray());
            }
            // The mode is taken before the answer (a time-out after KWin switched still switched).
            if (TakesModes && args is [var a] && System.Text.RegularExpressions.Regex.Match(a, @"^output\.(?<o>[^.]+)\.mode\.(?<m>[A-Za-z0-9_-]+)$") is { Success: true } m)
                SetCurrent(m.Groups["o"].Value, m.Groups["m"].Value);
            return Task.FromResult(Answer?.Invoke(args) ?? new ExternalProcessResult(0, "", ""));
        });

        public void SetCurrent(string output, string modeId)
        {
            lock (Applied)
            {
                var root = System.Text.Json.Nodes.JsonNode.Parse(Json)!;
                foreach (var o in root["outputs"]!.AsArray())
                    if ((string?)o!["name"] == output && o["modes"]!.AsArray().Any(x => (string?)x!["id"] == modeId)) o["currentModeId"] = modeId;
                Json = root.ToJsonString();
            }
        }

        public string Current(string output)
        {
            lock (Applied) return (string)System.Text.Json.Nodes.JsonNode.Parse(Json)!["outputs"]!.AsArray().Single(o => (string?)o!["name"] == output)!["currentModeId"]!;
        }

        public string[][] Modes() { lock (Applied) return Applied.Select(a => a.ToArray()).ToArray(); }
    }

    private static IReadOnlyList<KScreenOutput> TwoMonitors()
        => KScreenOutputs.Parse(Fixture("two-monitors-hdr.json"), Fixture("two-monitors-hdr.o.txt"));

    // ---- reading -----------------------------------------------------------------------------------------------

    [Fact]
    public void Parse_TwoMonitorsOneWithHdr_MainFirst_WithTheirCapabilitiesAndColourSources()
    {
        var outputs = TwoMonitors();
        Assert.Equal(["HDMI-A-1", "DP-2"], outputs.Select(o => o.Name));
        var tv = outputs[0];
        Assert.True(tv.IsMain);
        Assert.Equal((3840, 2160, "33"), (tv.Current!.Width, tv.Current.Height, tv.Current.Id));
        Assert.Equal(143.988, Math.Round(tv.Current.RefreshHz, 3));
        Assert.Equal("3840x2160@144", tv.Current.Name);
        Assert.True(tv.HdrCapable && tv.HdrOn);
        Assert.True(tv.VrrCapable);
        Assert.Equal(VrrPolicy.Automatic, tv.Vrr);
        Assert.Equal(ColourProfileSource.SRgb, tv.ColourSource);
        Assert.Equal(ColourProfileSource.Icc, tv.HdrColourSource);
        Assert.Equal("/home/user/.local/share/icc/tv-hdr.icc", tv.HdrIccProfilePath);
        Assert.Equal(1.25, tv.Scale);

        var desk = outputs[1];
        Assert.False(desk.HdrCapable);
        Assert.False(desk.VrrCapable);
        Assert.True(desk.IccCapable);
        Assert.Equal(ColourProfileSource.Edid, desk.ColourSource);
        Assert.Equal((0, 226), (desk.X, desk.Y));
    }

    [Fact]
    public void Parse_TheNestedVirtualKWinsRecordedAnswer_AndItsMirror()
    {
        var outputs = KScreenOutputs.Parse(Fixture("nested-kwin-two-virtual.json"), Fixture("nested-kwin-two-virtual.o.txt"));
        Assert.Equal(["Virtual-0", "Virtual-1"], outputs.Select(o => o.Name)); // priority 1 (the main display) first
        Assert.All(outputs, o => Assert.False(o.HdrCapable || o.VrrCapable || o.IccCapable));
        Assert.Empty(ColourProfiles.Choices(outputs[0], ["/usr/share/color/icc/a.icc"])); // no colour profiles to offer there
        var mirrored = KScreenOutputs.Parse(Fixture("nested-kwin-mirrored.json"));
        var layout = DisplayLayouts.Capture(mirrored);
        Assert.Equal("Virtual-1", layout.Outputs.Single(o => o.Name == "Virtual-0").MirrorOf);
        Assert.Equal("Duplicate: Virtual-1 + Virtual-0", layout.Summary);
    }

    [Theory]
    [InlineData("DP.1")]
    [InlineData("DP-1;reboot")]
    [InlineData("")]
    public void Parse_RefusesAnOutputNameItCouldNotPassBack(string name)
    {
        var json = Fixture("two-monitors-hdr.json").Replace("\"DP-2\"", System.Text.Json.JsonSerializer.Serialize(name));
        Assert.Throws<UnsafeKScreenAnswerException>(() => KScreenOutputs.Parse(json));
    }

    [Fact]
    public void G1_OffKde_XrandrAndMutter_ListTheMonitorsReadOnly()
    {
        // Recorded: xrandr --query in the nested KWin's Xwayland (two virtual outputs).
        var x = ReadOnlyMonitors.ParseXrandr(Fixture("nested-xwayland-xrandr.txt"));
        Assert.Equal([new ReadOnlyMonitor("Virtual-0", true, 1280, 800, 59.81), new ReadOnlyMonitor("Virtual-1", false, 1280, 800, 59.81)], x);
        // Mutter's GetCurrentState as busctl --json=short writes it (written from Mutter's D-Bus interface: no GNOME here).
        var m = ReadOnlyMonitors.ParseMutter(Fixture("mutter-getcurrentstate.busctl.json"));
        Assert.Equal(["DP-1", "HDMI-1"], m.Select(o => o.Name)); // the laptop panel has no current mode: it is off
        Assert.True(m[0].Main);
        Assert.Equal((3840, 2160, 119.88, "LG Electronics 65\""), (m[1].Width, m[1].Height, Math.Round(m[1].RefreshHz, 2), m[1].Model));
        var wlr = ReadOnlyMonitors.ParseWlr("""[{"name":"DP-3","enabled":true,"modes":[{"width":2560,"height":1440,"refresh":165.0,"current":true}]}]""");
        Assert.Equal([new ReadOnlyMonitor("DP-3", false, 2560, 1440, 165)], wlr);

        string? Env(string n) => n == "DISPLAY" ? ":0" : null;
        Assert.Equal(ReadOnlyMonitorTool.Mutter, ReadOnlyMonitors.ToolFor(new(true, "GNOME", false, null, false), Env));
        Assert.Equal(ReadOnlyMonitorTool.Xrandr, ReadOnlyMonitors.ToolFor(new(false, "XFCE", false, null, false), Env));
        Assert.Equal(ReadOnlyMonitorTool.WlrRandr, ReadOnlyMonitors.ToolFor(new(true, "sway", false, null, false), Env));
        Assert.Equal(ReadOnlyMonitorTool.None, ReadOnlyMonitors.ToolFor(new(true, "KDE", false, null, false), Env));
        var (program, arguments) = ReadOnlyMonitors.Command(ReadOnlyMonitorTool.Mutter);
        Assert.Equal("busctl", program);
        Assert.Equal(["--user", "--json=short", "call", "org.gnome.Mutter.DisplayConfig", "/org/gnome/Mutter/DisplayConfig",
            "org.gnome.Mutter.DisplayConfig", "GetCurrentState"], arguments);
    }

    // ---- changing one monitor ----------------------------------------------------------------------------------

    private MonitorService Service(FakeKScreen fake, Func<TimeSpan, CancellationToken, Task>? delay = null, Func<string, bool>? startWatchdog = null,
        ProcessOwner? self = null, Func<int, string?>? cmdline = null, Action<int>? kill = null)
        => new(fake.Runner(), delay ?? ((_, token) => Task.Delay(Timeout.Infinite, token)), store: Store(), startWatchdog: startWatchdog ?? (_ => true),
            self: self, cmdline: cmdline, kill: kill);

    [Fact]
    public async Task SetMode_RunsOneArgumentVector_AndGoesBackAfter15Seconds_WithoutKeep()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        var due = new TaskCompletionSource();
        TimeSpan? asked = null;
        var service = Service(fake, (span, token) => { asked = span; return due.Task.WaitAsync(token); });
        var reverted = new TaskCompletionSource<(PendingModeChange, bool)>();
        service.Reverted += (p, ok) => reverted.TrySetResult((p, ok));
        var tv = TwoMonitors()[0];

        var result = await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "31"));

        Assert.Equal(MonitorChangeOutcome.Changed, result.Outcome);
        Assert.Equal(["output.HDMI-A-1.mode.31"], fake.Modes().Single());
        Assert.Equal(TimeSpan.FromSeconds(15), asked);
        Assert.Equal(15, MonitorService.RevertSeconds);
        Assert.Equal(MonitorChangeState.Waiting, service.Pending!.State);
        Assert.Equal(MonitorChangeOutcome.Busy, (await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "32"))).Outcome);

        due.SetResult(); // 15 s later, no Keep
        var (back, ok) = await reverted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(ok);
        Assert.Equal("33", back.From.Id);
        Assert.Equal(["output.HDMI-A-1.mode.33"], fake.Modes()[1]); // by id: two 120 Hz modes share one name
        Assert.Equal("33", fake.Current("HDMI-A-1"));
        Assert.Null(service.Pending);
        Assert.Empty(ChangeFolders());
    }

    [Fact]
    public async Task SetMode_Keep_StopsTheRevert_AndRevertNowPutsItBackAtOnce()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        var due = new TaskCompletionSource();
        var service = Service(fake, (_, token) => due.Task.WaitAsync(token));
        var tv = TwoMonitors()[0];
        await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "31"));
        Assert.True(service.Keep());
        due.TrySetResult();
        await Task.Delay(50);
        Assert.Single(fake.Modes());
        Assert.Null(service.Pending);
        Assert.Empty(ChangeFolders());
        Assert.False(service.Keep());

        tv = KScreenOutputs.Parse(fake.Json)[0];
        service = Service(fake); // its timer never fires
        await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "50"));
        Assert.True(await service.RevertNowAsync());
        Assert.Equal(["output.HDMI-A-1.mode.31"], fake.Modes()[^1]);
        Assert.Empty(ChangeFolders());
    }

    [Fact]
    public async Task S1_RhiQuitsBeforeKeep_ItsWatchdogPutsTheModeBack()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        string? folder = null;
        var service = Service(fake, startWatchdog: f => { folder = f; return true; });
        var tv = TwoMonitors()[0];
        Assert.Equal(MonitorChangeOutcome.Changed, (await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "31"))).Outcome);
        Assert.True(File.Exists(Path.Combine(folder!, "record.json"))); // recorded before it was applied
        service = null; // RHI quits without Keep

        // The watchdog, another process (a live stand-in's pid), at the deadline.
        using var watchdog = Sleeper(MonitorWatchdog.Flag, folder!);
        var code = await MonitorWatchdog.RunAsync(folder!, fake.Runner(), Store(), OwnerOf(watchdog), delay: _ => Task.CompletedTask);
        watchdog.Kill();

        Assert.Equal(0, code);
        Assert.Equal("33", fake.Current("HDMI-A-1"));
        Assert.Empty(ChangeFolders());
    }

    [Fact]
    public async Task S1_Keep_KillsOnlyThatChangesWatchdog_CheckedByItsCmdline()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        string? folder = null;
        var service = new MonitorService(fake.Runner(), (_, token) => Task.Delay(Timeout.Infinite, token), store: Store(), startWatchdog: f => { folder = f; return true; });
        var tv = TwoMonitors()[0];
        await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "31"));
        using var watchdog = Sleeper(MonitorWatchdog.Flag, folder!);
        Store().WriteWatchdog(Path.GetFileName(folder!), OwnerOf(watchdog));
        Assert.True(service.Keep());
        Assert.True(watchdog.WaitForExit(5000)); // killed
        Assert.Empty(ChangeFolders());

        // A process at a recorded pid that isn't this change's watchdog is left alone.
        tv = KScreenOutputs.Parse(fake.Json)[0];
        await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "33"));
        using var stranger = Sleeper();
        Store().WriteWatchdog(Path.GetFileName(folder!), OwnerOf(stranger));
        Assert.True(service.Keep());
        Assert.False(stranger.WaitForExit(300));
        stranger.Kill();
    }

    [Fact]
    public async Task S1_AnApplyThatTimedOutButTookEffect_IsPutBack_AndNothingIsLeft()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        // KWin switched, then kscreen-doctor hung (the runner's time limit).
        fake.Answer = args => args.Contains("output.HDMI-A-1.mode.31") ? throw new TimeoutException("kscreen-doctor did not finish") : new(0, "", "");
        var started = 0;
        var service = Service(fake, startWatchdog: _ => ++started > 0);
        var tv = TwoMonitors()[0];

        var result = await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "31"));

        Assert.Equal(MonitorChangeOutcome.Failed, result.Outcome);
        Assert.Equal(1, started); // its watchdog was running before the apply
        Assert.Equal([["output.HDMI-A-1.mode.31"], ["output.HDMI-A-1.mode.33"]], fake.Modes());
        Assert.Equal("33", fake.Current("HDMI-A-1"));
        Assert.Null(service.Pending);
    }

    [Fact]
    public async Task S2_AFailedRestore_StaysFailed_ForARetry_AndBlocksANewChange()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        var service = Service(fake);
        var reverted = new List<bool>();
        service.Reverted += (_, ok) => reverted.Add(ok);
        var tv = TwoMonitors()[0];
        await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "31"));
        fake.Answer = _ => new(0, "", "Output with name or uuid HDMI-A-1 not found.");
        fake.TakesModes = false;

        Assert.False(await service.RevertNowAsync());
        Assert.Equal(MonitorChangeState.Failed, service.Pending!.State); // durable: Revert / Forget show
        var blocked = await service.SetModeAsync(KScreenOutputs.Parse(fake.Json)[0], tv.Modes.Single(m => m.Id == "32"));
        Assert.Equal((MonitorChangeOutcome.Busy, MonitorChangeState.Failed), (blocked.Outcome, blocked.Pending!.State));
        Assert.False(service.Keep()); // the screen isn't showing a change to keep any more

        fake.Answer = null;
        fake.TakesModes = true;
        Assert.True(await service.RevertNowAsync());
        Assert.Null(service.Pending);
        Assert.Equal([false, true], reverted);
    }

    [Fact]
    public async Task S2_AFailedChange_CanBeForgotten()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        var service = Service(fake);
        var tv = TwoMonitors()[0];
        await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "31"));
        Assert.False(service.Forget()); // only a failed change
        fake.TakesModes = false;
        await service.RevertNowAsync();
        Assert.True(service.Forget());
        Assert.Null(service.Pending);
        Assert.Equal("31", fake.Current("HDMI-A-1")); // left as it is
    }

    [Fact]
    public async Task S6_KeepingChangeA_ThenChangeB_AsWatchdogNeverTouchesB_AndBStillGoesBack()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        var folders = new List<string>();
        var service = Service(fake, startWatchdog: f => { folders.Add(f); return true; });
        var tv = TwoMonitors()[0];
        await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "31"));   // A
        var aWakes = new TaskCompletionSource();
        using var aProcess = Sleeper(MonitorWatchdog.Flag, folders[0]);
        var aWatchdog = MonitorWatchdog.RunAsync(folders[0], fake.Runner(), Store(), OwnerOf(aProcess), delay: _ => aWakes.Task);
        Assert.True(service.Keep());                                          // kept after 2 s (A's watchdog is a stand-in: not killed)
        await service.SetModeAsync(KScreenOutputs.Parse(fake.Json)[0], tv.Modes.Single(m => m.Id == "50")); // B, before A's 15 s
        Assert.NotEqual(folders[0], folders[1]);

        aWakes.SetResult(); // A's deadline
        Assert.Equal(0, await aWatchdog);
        Assert.Equal("50", fake.Current("HDMI-A-1")); // A's watchdog left B alone
        Assert.Equal(MonitorChangeState.Waiting, service.Pending!.State);

        using var bProcess = Sleeper(MonitorWatchdog.Flag, folders[1]);
        Assert.Equal(0, await MonitorWatchdog.RunAsync(folders[1], fake.Runner(), Store(), OwnerOf(bProcess), delay: _ => Task.CompletedTask));
        Assert.Equal("31", fake.Current("HDMI-A-1")); // B went back on its own schedule, to A's kept mode
        Assert.Empty(ChangeFolders());
        aProcess.Kill();
        bProcess.Kill();
    }

    [Fact]
    public async Task S7_ASlowWatchdogRestore_AndRhisTimer_RunOneRestore_AndNoNewChangeMeanwhile()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        string? folder = null;
        var due = new TaskCompletionSource();
        var service = Service(fake, delay: (_, token) => due.Task.WaitAsync(token), startWatchdog: f => { folder = f; return true; });
        var tv = TwoMonitors()[0];
        await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "31"));
        var slow = new ManualResetEventSlim();
        var restores = 0;
        fake.Answer = args =>
        {
            if (args.Contains("output.HDMI-A-1.mode.33")) { Interlocked.Increment(ref restores); slow.Wait(TimeSpan.FromSeconds(10)); }
            return new(0, "", "");
        };
        using var watchdogProcess = Sleeper(MonitorWatchdog.Flag, folder!);
        var watchdog = Task.Run(() => MonitorWatchdog.RunAsync(folder!, fake.Runner(), Store(), OwnerOf(watchdogProcess), delay: _ => Task.CompletedTask));
        for (var i = 0; i < 100 && service.Pending?.State != MonitorChangeState.Restoring; i++) await Task.Delay(20);
        Assert.Equal(MonitorChangeState.Restoring, service.Pending!.State);

        var reverted = new TaskCompletionSource<bool>();
        service.Reverted += (_, ok) => reverted.TrySetResult(ok);
        due.SetResult(); // RHI's own timer fires while the watchdog is still restoring
        await Task.Delay(300);
        var blocked = await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "32"));
        Assert.Equal((MonitorChangeOutcome.Busy, MonitorChangeState.Restoring), (blocked.Outcome, blocked.Pending!.State));

        slow.Set();
        Assert.Equal(0, await watchdog);
        Assert.True(await reverted.Task.WaitAsync(TimeSpan.FromSeconds(10))); // RHI waited for the watchdog's result
        Assert.Equal(1, restores);
        Assert.Null(service.Pending);
        watchdogProcess.Kill();
    }

    [Fact]
    public async Task S8_ACrashAfterTheClaim_BeforeTheRestore_IsFinishedAtTheNextStart_NeverTakenForKeep()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        var service = Service(fake);
        var tv = TwoMonitors()[0];
        await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "31"));
        var id = service.Pending!.Id;
        Assert.True(Store().TryClaim(id, Dead)); // the restorer claimed it, then died before kscreen-doctor ran
        Assert.Equal(MonitorChangeState.Waiting, Store().State(id)); // a dead owner's claim: still to finish, not "kept"

        var next = Service(fake);
        Assert.True(await next.RecoverAsync());
        Assert.Equal("33", fake.Current("HDMI-A-1"));
        Assert.Empty(ChangeFolders());
    }

    [Fact]
    public async Task S8_AClaimIsNeverTakenFromALiveOwner()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        var service = Service(fake);
        var tv = TwoMonitors()[0];
        await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "31"));
        var id = service.Pending!.Id;
        using var owner = Sleeper();
        Assert.True(Store().TryClaim(id, OwnerOf(owner)));
        Assert.False(Store().TryClaim(id, ProcessOwner.Self));
        Assert.Equal(MonitorChangeState.Restoring, Store().State(id));
        owner.Kill();
        owner.WaitForExit();
        Assert.True(Store().TryClaim(id, ProcessOwner.Self)); // its owner is gone: taken over
    }

    [Fact]
    public async Task S9_AfterAReboot_RecoveryMatchesSizeAndRefresh_NotTheOldId()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        var tv = TwoMonitors()[0];
        await Service(fake).SetModeAsync(tv, tv.Modes.Single(m => m.Id == "31")); // left behind
        // After the reboot: id 33 is now 3840x2160@60, and the 143.988 Hz mode is id 77.
        fake.Json = fake.Json.Replace("\"id\":\"33\"", "\"id\":\"77\"").Replace("\"id\":\"32\"", "\"id\":\"33\"");
        Assert.True(await Service(fake).RecoverAsync());
        Assert.Equal(["output.HDMI-A-1.mode.77"], fake.Modes()[^1]);
        Assert.Equal("77", fake.Current("HDMI-A-1"));

        // No mode with that size and refresh rate any more: failed, with the reason, and nothing changed.
        await Service(fake).SetModeAsync(KScreenOutputs.Parse(fake.Json)[0], KScreenOutputs.Parse(fake.Json)[0].Modes.Single(m => m.Id == "31"));
        var applied = fake.Modes().Length;
        fake.Json = fake.Json.Replace("143.98800659179688", "100");
        Assert.False(await Service(fake).RecoverAsync());
        Assert.Equal(applied, fake.Modes().Length);
        var failed = Service(fake).Pending!;
        Assert.Equal(MonitorChangeState.Failed, failed.State);
        Assert.Contains("no longer offers 3840x2160@143.988", failed.Reason);
    }

    [Fact]
    public async Task S10_AnExitZeroThatDidNotSwitch_IsFailed_AndKeptForARetry()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        var service = Service(fake);
        var tv = TwoMonitors()[0];
        await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "31"));
        fake.TakesModes = false; // kscreen-doctor exits 0, says nothing, KWin keeps the new mode
        Assert.False(await service.RevertNowAsync());
        Assert.Equal(MonitorChangeState.Failed, service.Pending!.State);
        Assert.Contains("is not at 3840x2160@143.988", service.Pending.Reason);
        fake.TakesModes = true;
        Assert.True(await service.RevertNowAsync());
        Assert.Equal("33", fake.Current("HDMI-A-1"));
    }

    // ---- review r3: a restore that another process holds, claims, retries -------------------------------------

    [Fact]
    public async Task R3_S1_TheWatchdog_StaysWhileRhiRestores_AndFinishesItWhenRhiDies()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        string? folder = null;
        var service = Service(fake, startWatchdog: f => { folder = f; return true; });
        var tv = TwoMonitors()[0];
        await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "31"));
        var id = service.Pending!.Id;
        var rhi = Sleeper();
        Assert.True(Store().TryClaim(id, OwnerOf(rhi))); // RHI is putting it back…
        var watchdogProcess = Sleeper(MonitorWatchdog.Flag, folder!);
        var watchdog = MonitorWatchdog.RunAsync(folder!, fake.Runner(), Store(), OwnerOf(watchdogProcess), delay: _ => Task.CompletedTask);
        await Task.Delay(600);
        Assert.False(watchdog.IsCompleted); // the watchdog stays while RHI restores
        rhi.Kill();
        rhi.WaitForExit(); // …and crashes before it is done

        Assert.Equal(0, await watchdog.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("33", fake.Current("HDMI-A-1"));
        Assert.Empty(ChangeFolders());
    }

    [Fact]
    public async Task R3_S7_AClaimWhoseOwnerCantBeRead_IsNeverTakenOver()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        var service = Service(fake);
        var tv = TwoMonitors()[0];
        await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "31"));
        var id = service.Pending!.Id;
        File.WriteAllText(Path.Combine(Store().Folder(id), "restoring"), ""); // seen before its owner was in it
        Assert.False(Store().TryClaim(id, ProcessOwner.Self));
        Assert.Equal(MonitorChangeState.Restoring, Store().State(id));
        Assert.Equal(false, await Service(fake).RecoverAsync()); // startup leaves it alone too
        Assert.Single(fake.Modes());
    }

    [Fact]
    public async Task R3_S7_ClaimsAreSerialised_AndPublishedWhole()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        var service = Service(fake);
        var tv = TwoMonitors()[0];
        await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "31"));
        var id = service.Pending!.Id;
        Assert.True(Store().TryClaim(id, Dead)); // a stale claim
        var folder = Store().Folder(id);
        using (new FileStream(Path.Combine(folder, "claim.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            Assert.False(Store().TryClaim(id, ProcessOwner.Self)); // someone else is taking it over right now
        Assert.True(Store().TryClaim(id, ProcessOwner.Self)); // then it can be taken over
        Assert.Equal(ProcessOwner.Self, Store().ClaimOwner(id)); // whole, with its owner
        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
        Assert.False(Store().TryClaim(id, Dead)); // never from a live owner
    }

    [Fact]
    public async Task R3_S8_ARetryThatDies_IsFinishedAtTheNextStart_NotLeftAsFailed()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        var service = Service(fake);
        var tv = TwoMonitors()[0];
        await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "31"));
        fake.TakesModes = false;
        Assert.False(await service.RevertNowAsync());
        var id = service.Pending!.Id;
        Assert.Equal(MonitorChangeState.Failed, Store().State(id));
        fake.TakesModes = true;

        Assert.True(Store().TryClaim(id, Dead)); // the retry claims it, then dies
        Assert.Equal(MonitorChangeState.Waiting, Store().State(id)); // not "failed": unfinished
        Assert.True(await Service(fake).RecoverAsync());
        Assert.Equal("33", fake.Current("HDMI-A-1"));
    }

    [Fact]
    public async Task R3_S11_RhiWaitingForAWatchdogThatDies_TakesItOver_AndOnlyARealRestoreSaysSo()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        var service = Service(fake);
        var notices = new List<bool>();
        service.Reverted += (_, ok) => { lock (notices) notices.Add(ok); };
        var tv = TwoMonitors()[0];
        await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "31"));
        var watchdog = Sleeper();
        Assert.True(Store().TryClaim(service.Pending!.Id, OwnerOf(watchdog))); // the watchdog is restoring

        var revert = service.RevertNowAsync();
        await Task.Delay(600);
        Assert.False(revert.IsCompleted); // RHI waits for it
        watchdog.Kill();
        watchdog.WaitForExit(); // it dies before kscreen-doctor ran

        Assert.True(await revert.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(["output.HDMI-A-1.mode.33"], fake.Modes()[^1]); // RHI took it over and put it back itself
        Assert.Equal("33", fake.Current("HDMI-A-1"));
        Assert.Equal([true], notices);

        // The other process ended (its folder went) but the mode is not back: no success notice.
        await service.SetModeAsync(KScreenOutputs.Parse(fake.Json)[0], tv.Modes.Single(m => m.Id == "31"));
        var other = Sleeper();
        var id = service.Pending!.Id;
        Assert.True(Store().TryClaim(id, OwnerOf(other)));
        var second = service.RevertNowAsync();
        await Task.Delay(400);
        Store().Delete(id);
        Assert.False(await second.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal([true], notices);
    }

    // ---- review r4 -------------------------------------------------------------------------------------------

    [Fact]
    public async Task R4_S1_TheWatchdogWaits_WithNoTimeLimit_WhileTheOtherOwnerLives()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        string? folder = null;
        var service = Service(fake, startWatchdog: f => { folder = f; return true; });
        var tv = TwoMonitors()[0];
        await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "31"));
        var hungRhi = Sleeper();
        Assert.True(Store().TryClaim(service.Pending!.Id, OwnerOf(hungRhi))); // RHI claimed, then hung
        var watchdogProcess = Sleeper(MonitorWatchdog.Flag, folder!);
        var polls = 0;
        // Each look takes no time: far more than ten minutes' worth of looks pass during this test.
        var watchdog = MonitorWatchdog.RunAsync(folder!, fake.Runner(), Store(), OwnerOf(watchdogProcess), delay: _ => Task.CompletedTask,
            poll: _ => { Interlocked.Increment(ref polls); return Task.Delay(1); });
        for (var i = 0; i < 400 && Volatile.Read(ref polls) < 4000; i++) await Task.Delay(25);
        Assert.True(Volatile.Read(ref polls) >= 4000, $"only {polls} looks");
        Assert.False(watchdog.IsCompleted); // still there, however long RHI hangs

        hungRhi.Kill(); // RHI is force-quit at last
        hungRhi.WaitForExit();
        Assert.Equal(0, await watchdog.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("33", fake.Current("HDMI-A-1"));
    }

    [Fact]
    public async Task R4_S1_RhisOwnWait_StaysBounded()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        var tv = TwoMonitors()[0];
        var service = Service(fake);
        await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "31"));
        var other = Sleeper();
        Assert.True(Store().TryClaim(service.Pending!.Id, OwnerOf(other)));
        var restorer = new MonitorRestorer(fake.Runner(), Store(), ProcessOwner.Self);
        Assert.Equal(MonitorRestoreOutcome.InProgress,
            await restorer.RestoreToEndAsync(service.Pending!.Id, _ => Task.CompletedTask, TimeSpan.FromSeconds(2)).WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task R4_S8_ARetryThatCrashesWhileClaiming_IsStillRecoveredAtTheNextStart()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        var service = Service(fake);
        var tv = TwoMonitors()[0];
        await service.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "31"));
        fake.TakesModes = false;
        Assert.False(await service.RevertNowAsync());
        var id = service.Pending!.Id;
        Assert.Equal(MonitorChangeState.Failed, Store().State(id));
        fake.TakesModes = true;

        // The retry crashes half way through claiming (between its two steps).
        var crashing = new MonitorChangeStore(ChangesRoot) { BetweenClaimSteps = () => throw new IOException("power cut") };
        Assert.Throws<IOException>(() => crashing.TryClaim(id, Dead));
        Assert.Equal(MonitorChangeState.Waiting, Store().State(id)); // not left as "failed" behind a dead claim

        Assert.True(await Service(fake).RecoverAsync());
        Assert.Equal("33", fake.Current("HDMI-A-1"));
    }

    [Fact]
    public async Task Hdr_ColourProfile_AndAdaptiveSync_EachRunTheirOwnFlags_AndNothingForAMonitorWithoutThem()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        var service = Service(fake);
        var (tv, desk) = (TwoMonitors()[0], TwoMonitors()[1]);

        Assert.Equal(MonitorChangeOutcome.Changed, (await service.SetHdrAsync(tv, on: false)).Outcome);
        Assert.Equal(MonitorChangeOutcome.Unchanged, (await service.SetHdrAsync(tv, on: true)).Outcome);
        Assert.Equal(MonitorChangeOutcome.NotSupported, (await service.SetHdrAsync(desk, on: true)).Outcome);

        Assert.Equal(MonitorChangeOutcome.Changed, (await service.SetColourProfileAsync(tv, new(ColourProfileSource.Icc, "/usr/share/color/icc/My TV.icc"))).Outcome);
        Assert.Equal(MonitorChangeOutcome.Changed, (await service.SetColourProfileAsync(desk, new(ColourProfileSource.SRgb, null))).Outcome);
        Assert.Equal(MonitorChangeOutcome.NotSupported, (await service.SetColourProfileAsync(tv, new(ColourProfileSource.SRgb, null))).Outcome);
        Assert.Equal(MonitorChangeOutcome.Failed, (await service.SetColourProfileAsync(desk, new(ColourProfileSource.Icc, "relative.icc"))).Outcome);

        Assert.Equal(MonitorChangeOutcome.Changed, (await service.SetVrrAsync(tv, VrrPolicy.Always)).Outcome);
        Assert.Equal(MonitorChangeOutcome.NotSupported, (await service.SetVrrAsync(desk, VrrPolicy.Always)).Outcome);

        Assert.Equal<IReadOnlyList<string>[]>(
        [
            ["output.HDMI-A-1.hdr.disable"],
            ["output.HDMI-A-1.hdrIccProfile./usr/share/color/icc/My TV.icc", "output.HDMI-A-1.hdrColorProfileSource.ICC"],
            ["output.DP-2.colorProfileSource.sRGB"],
            ["output.HDMI-A-1.vrrpolicy.always"],
        ], fake.Applied.ToArray());
    }

    [Fact]
    public void ColourProfiles_ListTheModesChoices_HdrWithoutSrgb_AndReadOnlyTheFolderItself()
    {
        var icc = Directory.CreateDirectory(Path.Combine(_root, "share", "icc")).FullName;
        File.WriteAllText(Path.Combine(icc, "b.ICM"), "");
        File.WriteAllText(Path.Combine(icc, "a.icc"), "");
        File.WriteAllText(Path.Combine(icc, "notes.txt"), "");
        Directory.CreateDirectory(Path.Combine(icc, "deeper"));
        File.WriteAllText(Path.Combine(icc, "deeper", "c.icc"), "");
        var files = ColourProfiles.List([icc, Path.Combine(_root, "missing")]);
        Assert.Equal(["a.icc", "b.ICM"], files.Select(Path.GetFileName));

        var (tv, desk) = (TwoMonitors()[0], TwoMonitors()[1]);
        var hdr = ColourProfiles.Choices(tv, files);
        Assert.DoesNotContain(hdr, c => c.Source == ColourProfileSource.SRgb);
        Assert.Contains(hdr, c => c.Path == "/home/user/.local/share/icc/tv-hdr.icc"); // the one in use stays listed
        Assert.Equal(ColourProfileSource.SRgb, ColourProfiles.Choices(desk, files)[0].Source);
        Assert.Equal(new ColourProfileChoice(ColourProfileSource.Edid, null), ColourProfiles.Current(desk));
        Assert.Equal(["/usr/share/color/icc"],
            ColourProfiles.Folders(n => n switch { "XDG_DATA_HOME" => "relative", "XDG_DATA_DIRS" => "data/share:/usr/share", _ => null })
                .Skip(1));
    }

    /// <summary>
    /// libkscreen 6.8 doctor.cpp, as it reads an argument: <c>op.split('.')</c>, then for iccprofile / hdrIccProfile
    /// <c>profilePath = ops[3]; for (i = 4; i &lt; ops.size(); i++) profilePath += "." + ops[i];</c>.
    /// </summary>
    private static (string Output, string Setting, string Path) AsDoctorReadsIt(string argument)
    {
        var ops = argument.Split('.');
        Assert.True(ops.Length >= 4 && ops[0] == "output");
        var path = ops[3];
        for (var i = 4; i < ops.Length; i++) path += "." + ops[i];
        return (ops[1], ops[2], path);
    }

    [Theory]
    [InlineData("/home/user/.local/share/icc/x.icc")]
    [InlineData("/usr/share/color/icc/colord/sRGB.v4.icc")]
    [InlineData("/home/user/My Profiles/tv..calibrated.ICM")]
    public void G4_AnIccPathWithDots_ComesBackWhole_AsKScreenDoctorJoinsIt(string path)
    {
        Assert.Equal(("DP-2", "iccprofile", path), AsDoctorReadsIt(KScreenCommands.IccProfile("DP-2", path, hdr: false)));
        Assert.Equal(("HDMI-A-1", "hdrIccProfile", path), AsDoctorReadsIt(KScreenCommands.IccProfile("HDMI-A-1", path, hdr: true)));
    }

    // ---- display layout ----------------------------------------------------------------------------------------

    [Fact]
    public void Layout_Choices_BuildTheirArguments()
    {
        var outputs = TwoMonitors();
        Assert.Equal(["output.HDMI-A-1.enable", "output.HDMI-A-1.position.1920,0", "output.HDMI-A-1.mirror.none", "output.DP-2.disable"],
            DisplayLayouts.Arguments(DisplayLayouts.Target("Only|HDMI-A-1", outputs, [])!));
        Assert.Equal(["output.HDMI-A-1.enable", "output.HDMI-A-1.position.1920,0", "output.HDMI-A-1.mirror.none",
                      "output.DP-2.enable", "output.DP-2.position.1920,0", "output.DP-2.mirror.HDMI-A-1"],
            DisplayLayouts.Arguments(DisplayLayouts.Target("Clone", outputs, [])!));
        // Extend: side by side in their order on the desktop, at the TV's scaled width.
        var mirrored = KScreenOutputs.Parse(Fixture("nested-kwin-mirrored.json"));
        Assert.Equal(["output.Virtual-0.enable", "output.Virtual-0.position.0,0", "output.Virtual-0.mirror.none",
                      "output.Virtual-1.enable", "output.Virtual-1.position.1280,0", "output.Virtual-1.mirror.none"],
            DisplayLayouts.Arguments(DisplayLayouts.Target("Extend", mirrored, [])!));
        Assert.Null(DisplayLayouts.Target("Off", outputs, []));
        Assert.Null(DisplayLayouts.Target("Only|DP-9", outputs, []));
        Assert.Null(DisplayLayouts.Target("Saved|gone", outputs, []));
        Assert.Null(DisplayLayouts.Normalize("Only|DP.1"));
        Assert.Throws<ArgumentException>(() => KScreenCommands.Disable("DP.1"));
        Assert.Empty(DisplayLayouts.Arguments(new DisplayLayoutSnapshot { Outputs = [new("DP-2", false)] })); // never all off
    }

    [Fact]
    public async Task LayoutSwitch_RecordsTheLayoutFirst_ThenSwitches_AndRestoreRunsItsArgumentsAndForgets()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        var statePath = Path.Combine(_root, "state", "display-layout.json");
        string? recordedBeforeSwitch = null;
        fake.Answer = _ => { recordedBeforeSwitch ??= File.Exists(statePath) ? File.ReadAllText(statePath) : null; return new(0, "", ""); };
        var switcher = new DisplayLayoutSwitcher(fake.Runner(), statePath, (_, _) => false);

        var result = await switcher.SwitchAsync("Only|HDMI-A-1", []);

        Assert.Equal(DisplayLayoutSwitchOutcome.Switched, result.Outcome);
        Assert.NotNull(recordedBeforeSwitch);
        Assert.Contains("DP-2", recordedBeforeSwitch);
        Assert.Equal(["output.HDMI-A-1.enable", "output.HDMI-A-1.position.1920,0", "output.HDMI-A-1.mirror.none", "output.DP-2.disable"], fake.Applied[0]);
        Assert.Equal(DisplayLayoutSwitchOutcome.EarlierSwitchPending, (await switcher.SwitchAsync("Clone", [])).Outcome);
        var back = DisplayLayoutSwitcher.RestoreArguments(result.State!);
        Assert.Equal(["output.HDMI-A-1.enable", "output.HDMI-A-1.position.1920,0", "output.HDMI-A-1.mirror.none",
                      "output.DP-2.enable", "output.DP-2.position.0,226", "output.DP-2.mirror.none"], back);

        // The fake still answers with both on: RHI puts the layout back by running it, then forgets.
        fake.Json = Fixture("two-monitors-hdr.json").Replace("\"enabled\": true, \"followPreferredMode\": false,\n      \"iccProfilePath\": \"\", \"icon\": \"\", \"id\": 1",
            "\"enabled\": false, \"followPreferredMode\": false,\n      \"iccProfilePath\": \"\", \"icon\": \"\", \"id\": 1");
        Assert.Equal(DisplayLayoutRestoreOutcome.Restored, await switcher.RestoreAsync());
        Assert.Equal(back, fake.Applied[1]);
        Assert.False(File.Exists(statePath));
        Assert.Equal(DisplayLayoutRestoreOutcome.NothingToRestore, await switcher.RestoreAsync());
    }

    [Fact]
    public async Task LayoutSwitch_AlreadyInPlace_ChangesNothing_AndARestoreAlreadyDoneOnlyForgets()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        var statePath = Path.Combine(_root, "display-layout.json");
        var switcher = new DisplayLayoutSwitcher(fake.Runner(), statePath, (_, _) => false);
        var saved = new SavedDisplayLayout { Id = "abc123", Name = "Desk", Layout = DisplayLayouts.Capture(TwoMonitors()) };
        Assert.Equal(DisplayLayoutSwitchOutcome.AlreadyInPlace, (await switcher.SwitchAsync("Saved|abc123", [saved])).Outcome);
        Assert.Empty(fake.Applied);
        Assert.False(File.Exists(statePath));

        Assert.Equal(DisplayLayoutSwitchOutcome.Switched, (await switcher.SwitchAsync("Clone", [])).Outcome);
        // The launch shell put it back already: the outputs read as before, nothing more runs.
        Assert.Equal(DisplayLayoutRestoreOutcome.Restored, await switcher.RestoreAsync());
        Assert.Single(fake.Applied);
    }

    [Fact]
    public async Task LayoutSwitch_ThatFails_PutsTheLayoutBack_AndRecoveryWaitsForTheRecordedGame()
    {
        var fake = new FakeKScreen(_root, Fixture("two-monitors-hdr.json"));
        var statePath = Path.Combine(_root, "display-layout.json");
        fake.Answer = args => args.Contains("output.DP-2.disable") ? new(1, "", "Wrong input") : new(0, "", "");
        var running = true;
        var switcher = new DisplayLayoutSwitcher(fake.Runner(), statePath, (_, _) => running);
        Assert.Equal(DisplayLayoutSwitchOutcome.Failed, (await switcher.SwitchAsync("Only|HDMI-A-1", [])).Outcome);
        Assert.Equal(2, fake.Applied.Count); // the switch, then the layout from before
        Assert.False(File.Exists(statePath));

        fake.Answer = null;
        Assert.Equal(DisplayLayoutSwitchOutcome.Switched, (await switcher.SwitchAsync("Only|HDMI-A-1", [])).Outcome);
        switcher.AttachGame(Environment.ProcessId);
        var recovery = switcher.RecoverAsync(TimeSpan.FromMilliseconds(20));
        await Task.Delay(100);
        Assert.False(recovery.IsCompleted); // the game still runs
        running = false;
        fake.Json = Fixture("two-monitors-hdr.json").Replace("\"name\": \"DP-2\", \"pos\": {\"x\": 0, \"y\": 226}", "\"name\": \"DP-2\", \"pos\": {\"x\": 5, \"y\": 5}");
        Assert.Equal(DisplayLayoutRestoreOutcome.Restored, await recovery.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(File.Exists(statePath));
    }

    [Fact]
    public void LayoutStore_SavesRenamesDeletes_AndRefusesBadNames()
    {
        var store = new DisplayLayoutStore(Path.Combine(_root, "display-layouts.json"));
        var layout = DisplayLayouts.Capture(TwoMonitors());
        var desk = store.Add("Desk", layout);
        Assert.Equal("There's already a layout called 'desk'.", store.BadName("desk", null));
        Assert.Null(store.BadName("desk", desk.Id));
        Assert.NotNull(store.BadName(new string('x', 41), null));
        Assert.NotNull(store.BadName("  ", null));
        Assert.True(store.Rename(desk.Id, "TV corner"));
        Assert.Equal("TV corner", store.GetAll().Single().Name);
        Assert.Equal("Extend: HDMI-A-1, DP-2", store.GetAll().Single().Layout.Summary);
        Assert.True(store.Delete(desk.Id));
        Assert.Empty(store.GetAll());
    }

    [Fact]
    public void DisplayModes_CarryTheLayout_AndPutTheGamesOwnBack()
    {
        var item = DisplayModeItems.Get(DisplayModeItemKeys.DisplayLayout)!;
        Assert.Equal(DisplayModeGroup.Launch, item.Group);
        var state = new LinuxGameLibraryState();
        var values = DisplayModeLaunchValues.From(state, "g");
        Assert.Equal("settings", DisplayModeLaunchSettings.Read(values, DisplayModeItemKeys.DisplayLayout));
        Assert.Null(DisplayModeLaunchSettings.Write(values, DisplayModeItemKeys.DisplayLayout, "Only|HDMI-A-1"));
        Assert.NotNull(DisplayModeLaunchSettings.Write(values, DisplayModeItemKeys.DisplayLayout, "Only|bad.name"));
        Assert.True(values.Changed);
        values.ApplyTo(state, "g");
        Assert.Equal("Only|HDMI-A-1", state.DriverDisplay!["g"].DisplayLayout);

        var back = DisplayModeLaunchValues.From(state, "g");
        Assert.Null(DisplayModeLaunchSettings.Write(back, DisplayModeItemKeys.DisplayLayout, "settings"));
        back.ApplyTo(state, "g");
        Assert.Null(state.DriverDisplay); // follow Settings again: nothing kept
    }

    // ---- texture filtering and the background FPS limit -------------------------------------------------------

    private static DetectedGame Game(string runner = "Proton", string source = "Wine", string command = "wine Game.exe")
        => new() { Name = "Game", InstallPath = "/games/g", Source = source, Runner = runner, LaunchCommand = command };

    private static readonly LinuxHdrHostSnapshot Host = new(true, "KDE", true, null, false) { KScreenDoctorAvailable = true };

    [Fact]
    public void TextureFiltering_IsDxvkConfigAtLaunch_WrittenWhenSet_AndGoneAtDefault()
    {
        var service = new LinuxHdrLaunchProfileService(environment: _ => null);
        var set = new GameDriverDisplaySettings { LodBias = -5, Anisotropy = 16 };
        var plan = service.BuildPlan(Game(), null, Host, null, driverDisplay: set);

        const string expected = "d3d9.samplerLodBias = -0.625; d3d11.samplerLodBias = -0.625; d3d9.samplerAnisotropy = 16; d3d11.samplerAnisotropy = 16";
        Assert.Equal(expected, plan.Environment["DXVK_CONFIG"]);
        Assert.True(plan.AppliesAtLaunch);
        Assert.Contains("DXVK_CONFIG='" + expected + "'", plan.LaunchOptions);
        Assert.Equal(expected, plan.LaunchVariables["DXVK_CONFIG"]);

        var none = service.BuildPlan(Game(), null, Host, null, driverDisplay: new GameDriverDisplaySettings());
        Assert.False(none.Environment.ContainsKey("DXVK_CONFIG"));
        Assert.False(none.HasLaunchVariables);
        Assert.Equal("%command%", none.LaunchOptions);

        Assert.Equal("d3d9.samplerLodBias = 1.000; d3d11.samplerLodBias = 1.000", TextureFiltering.DxvkConfig(new() { LodBias = 8 })); // never a '+'
        Assert.Null(TextureFiltering.ValidLodBias(-17)); // DXVK stops at -2.0
        Assert.Equal(0u, TextureFiltering.ValidAnisotropy(3));
        Assert.Empty(service.BuildPlan(Game(runner: "Native Linux", source: "Manual"), null, Host, null, driverDisplay: set).TextureEnvironment);
    }

    [Fact]
    public void TextureFiltering_KeepsTheUsersOwnDxvkConfig_InFront()
    {
        var service = new LinuxHdrLaunchProfileService(environment: n => n == "DXVK_CONFIG" ? "dxgi.syncInterval = 0;" : null);
        var plan = service.BuildPlan(Game(), null, Host, null, driverDisplay: new GameDriverDisplaySettings { Anisotropy = 8 });
        Assert.Equal("dxgi.syncInterval = 0; d3d9.samplerAnisotropy = 8; d3d11.samplerAnisotropy = 8", plan.Environment["DXVK_CONFIG"]);
    }

    [Fact]
    public void BackgroundFps_IsGamescopesUnfocusedRate_OnlyInAGamescopeLaunch()
    {
        var service = new LinuxHdrLaunchProfileService(environment: _ => null);
        var gamescope = new LinuxHdrGameProfile { Mode = LinuxHdrModes.Gamescope };
        Assert.Equal("gamescope -o 30 --hdr-enabled --", service.BuildPlan(Game(), gamescope, Host, null, backgroundFps: 30).CommandPrefix);
        Assert.Equal("gamescope --hdr-enabled --", service.BuildPlan(Game(), gamescope, Host, null).CommandPrefix);
        Assert.Null(service.BuildPlan(Game(), null, Host, null, backgroundFps: 30).CommandPrefix);
        Assert.Equal(30u, BackgroundFpsLimit.Effective(null, 30));
        Assert.Null(BackgroundFpsLimit.Effective(0, 30)); // the game's Off beats Settings
        Assert.Equal(60u, BackgroundFpsLimit.Effective(60, 0));
        Assert.Null(BackgroundFpsLimit.Effective(null, 4));
    }

    [Fact]
    public void LibraryState_KeepsOnlyWhatIsSet_AndMovesItWithTheGame()
    {
        var state = new LinuxGameLibraryState
        {
            DriverDisplay = new(StringComparer.OrdinalIgnoreCase)
            {
                ["a"] = new() { LodBias = -99, Anisotropy = 3, DisplayLayout = "nonsense" },
                ["b"] = new() { BackgroundFps = 0, DisplayLayout = "clone" },
            }
        }.Normalize();
        Assert.Equal(["b"], state.DriverDisplay!.Keys);
        Assert.Equal((0u, "Clone"), (state.DriverDisplay["b"].BackgroundFps!.Value, state.DriverDisplay["b"].DisplayLayout));
    }

    // ---- NVIDIA Linux driver ----------------------------------------------------------------------------------

    [Fact]
    public async Task NvidiaDriverCheck_SaysWhenNvidiaHasANewerLinuxDriver_AndInstallsNothing()
    {
        var asked = 0;
        var updates = new NvidiaLinuxDriverUpdates(fetchLatest: _ => { asked++; return Task.FromResult("620.73.04 620.73.04/NVIDIA-Linux-x86_64-620.73.04.run\n"); },
            installed: () => "595.58.03");
        var status = await updates.CheckAsync();
        Assert.True(status.UpdateAvailable);
        Assert.Equal("620.73.04", status.Latest);
        Assert.Equal("https://download.nvidia.com/XFree86/Linux-x86_64/620.73.04/README/index.html", status.DetailsUrl);

        var newer = await new NvidiaLinuxDriverUpdates(fetchLatest: _ => Task.FromResult("620.73.04 x"), installed: () => "620.85.02").CheckAsync();
        Assert.False(newer.UpdateAvailable); // a beta newer than NVIDIA's production line is not "behind"

        var none = new NvidiaLinuxDriverUpdates(fetchLatest: _ => { asked++; return Task.FromResult("620.73.04"); }, installed: () => null);
        Assert.False((await none.CheckAsync()).Applicable);
        Assert.Equal(1, asked); // no NVIDIA driver: NVIDIA is not asked

        Assert.Null(NvidiaLinuxDriverUpdates.ParseLatest("<html>"));
        Assert.Null((await new NvidiaLinuxDriverUpdates(fetchLatest: _ => throw new HttpRequestException("x"), installed: () => "595.58.03").CheckAsync()).Latest);
        Assert.True(NvidiaLinuxDriverUpdates.Compare("595.100", "595.58.03") > 0);
    }
}
