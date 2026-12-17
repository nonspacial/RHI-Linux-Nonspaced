using RHI.Core.Models;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Overlay;

namespace RHI.Core.Tests;

/// <summary>
/// w15/overlay (#315): the game the overlay opens over (upstream ForegroundGameResolver), the overlay key in the desktop's
/// forms, and the key's registration: the portal first, KGlobalAccel only when the portal can't, never a key another program
/// holds, refused with a reason where neither is there.
/// </summary>
public sealed class OverlayShellTests
{
    private sealed class Table(params (int Pid, int Parent, string[] Args)[] rows) : IProcessTable
    {
        private readonly Dictionary<int, (int Parent, string[] Args)> _rows = rows.ToDictionary(r => r.Pid, r => (r.Parent, r.Args));
        public ProcessEntry? Get(int pid) => _rows.TryGetValue(pid, out var r) ? new ProcessEntry(pid, r.Parent, 'S', 1, "p") : null;
        public IReadOnlyList<ProcessEntry> All() => _rows.Keys.Select(p => Get(p)!.Value).ToList();
        public IReadOnlyList<string> CommandLine(int pid) => _rows.TryGetValue(pid, out var r) ? r.Args : [];
        public bool SignalIfSame(ProcessEntry entry, int signal) => false;
    }

    private static DetectedGame Game(string name, string folder, string exe) => new()
    {
        Name = name, Source = "Steam", InstallPath = folder, ExecutablePath = Path.Combine(folder, exe)
    };

    private static readonly DetectedGame Outer = Game("Outer", "/games/Outer", "Outer.exe");
    private static readonly DetectedGame Inner = Game("Inner", "/games/Outer/Inner", "Inner.exe");
    private static readonly DetectedGame[] Library = [Outer, Inner];

    private static readonly Table Processes = new(
        (1, 0, ["systemd"]),
        (5, 1, ["/opt/rhi/RHI"]),
        (10, 1, ["steam"]),
        (11, 10, ["python3", "/proton", "waitforexitandrun", "/games/Outer/Outer.exe"]),
        (12, 11, [@"Z:\games\Outer\Outer.exe"]),
        (20, 10, [@"Z:\games\Outer\Inner\bin\launcher.exe", "-x"]),  // under both folders: the deeper one wins
        (30, 1, ["/usr/bin/discord"]),
        (40, 5, [@"Z:\games\Outer\Outer.exe"]));                       // a game RHI started itself

    [Fact]
    public void Resolve_TheWindowInFront_IsMatchedByItsProcess_TheDeepestFolderWinning()
    {
        var (g, why) = OverlayGameResolver.Resolve(new FrontWindow(FrontKind.Window, 0x400001, 12), Library, [], Processes, ownPid: 5);
        Assert.Equal(NoOverlayGame.None, why);
        Assert.Same(Outer, g!.Game);
        Assert.Equal(12, g.Pid);
        Assert.False(g.LaunchedByRhi);

        (g, _) = OverlayGameResolver.Resolve(new FrontWindow(FrontKind.Window, 0x400002, 20), Library, [Inner], Processes, ownPid: 5);
        Assert.Same(Inner, g!.Game);
        Assert.True(g.LaunchedByRhi);

        (g, why) = OverlayGameResolver.Resolve(new FrontWindow(FrontKind.Window, 0x400003, 40), Library, [], Processes, ownPid: 5);
        Assert.Same(Outer, g!.Game); // started by RHI: still the game, not "RHI in front"
    }

    [Fact]
    public void Resolve_NeverOpensOverRhiOrOtherApps_AndFallsBackToTheLaunchedGameOnlyWhenNothingSays()
    {
        Assert.Equal(NoOverlayGame.RhiInFront, OverlayGameResolver.Resolve(new FrontWindow(FrontKind.Window, 1, 5), Library, [Outer], Processes, 5).Why);
        Assert.Equal(NoOverlayGame.NotAGame, OverlayGameResolver.Resolve(new FrontWindow(FrontKind.Window, 1, 30), Library, [Outer], Processes, 5).Why);
        Assert.Equal(NoOverlayGame.NotAGame, OverlayGameResolver.Resolve(new FrontWindow(FrontKind.Window, 1, 0), Library, [Outer], Processes, 5).Why);
        Assert.Equal(NoOverlayGame.NothingInFront, OverlayGameResolver.Resolve(new FrontWindow(FrontKind.None, 0, 0), Library, [], Processes, 5).Why);
        // A Wayland window in front that KWin names: RHI, another app, or nothing the compositor says (the launched game).
        Assert.Equal(NoOverlayGame.RhiInFront, OverlayGameResolver.Resolve(new FrontWindow(FrontKind.None, 0, 0), Library, [Outer], Processes, 5, compositorFront: 5).Why);
        Assert.Equal(NoOverlayGame.NotAGame, OverlayGameResolver.Resolve(new FrontWindow(FrontKind.None, 0, 0), Library, [Outer], Processes, 5, compositorFront: 30).Why);
        Assert.Same(Outer, OverlayGameResolver.Resolve(new FrontWindow(FrontKind.None, 0, 0), Library, [Outer], Processes, 5).Game!.Game);

        var (g, why) = OverlayGameResolver.Resolve(new FrontWindow(FrontKind.Unknown, 0, 0), Library, [Inner, Outer], Processes, 5);
        Assert.Equal(NoOverlayGame.None, why);
        Assert.Same(Inner, g!.Game); // the newest launch
        Assert.True(g.LaunchedByRhi);
        Assert.Equal(NoOverlayGame.NoLaunchedGame, OverlayGameResolver.Resolve(new FrontWindow(FrontKind.Unknown, 0, 0), Library, [], Processes, 5).Why);
    }

    [Fact]
    public void Resolve_AWaylandWindowInFront_IsMatchedByThePidKWinGives()
    {
        var (g, why) = OverlayGameResolver.Resolve(new FrontWindow(FrontKind.None, 0, 0), Library, [], Processes, 5, compositorFront: 20);
        Assert.Equal(NoOverlayGame.None, why);
        Assert.Same(Inner, g!.Game);
        Assert.Equal(20, g.Pid);
        Assert.Equal(0, g.Window);
        (g, _) = OverlayGameResolver.Resolve(new FrontWindow(FrontKind.Unknown, 0, 0), Library, [Inner], Processes, 5, compositorFront: 12);
        Assert.Same(Outer, g!.Game); // the compositor's answer before the launched game
        Assert.False(g.LaunchedByRhi);
    }

    [Fact]
    public void Resolve_TellsLaunchedGamesByTheirKey_NotTheObject_SoALibraryReloadKeepsPause()
    {
        // The launch watch holds the card from before a library reload; the library now has an equal, new object.
        var oldInner = Game("Inner", "/games/Outer/Inner", "Inner.exe");
        Assert.NotSame(Inner, oldInner);
        var (g, _) = OverlayGameResolver.Resolve(new FrontWindow(FrontKind.Window, 0x400002, 20), Library, [oldInner], Processes, ownPid: 5);
        Assert.Same(Inner, g!.Game);
        Assert.True(g.LaunchedByRhi);
        (g, _) = OverlayGameResolver.Resolve(new FrontWindow(FrontKind.Unknown, 0, 0), Library, [oldInner], Processes, 5);
        Assert.Same(Inner, g!.Game); // the library's card, not the launch's old copy
        Assert.True(g.LaunchedByRhi);
    }

    [Fact]
    public void LaunchedGameWatch_RunningGames_ListsOnlyGamesSeenRunning_NewestFirst()
    {
        var now = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
        var running = new HashSet<string> { "Outer", "Inner" };
        var watch = new LaunchedGameWatch(g => g.Name, new Probe(g => running.Contains(g.Name)), () => now);
        var starting = Game("Starting", "/games/S", "S.exe");
        watch.Launched(Outer);
        now = now.AddSeconds(5);
        watch.Launched(Inner);
        watch.Launched(starting); // not shown up yet: starting, not running
        Assert.Equal([Inner, Outer], watch.RunningGames());
        running.Remove("Inner");
        Assert.Equal([Outer], watch.RunningGames());
    }

    private sealed class Probe(Func<DetectedGame, bool> running) : RHI.Platform.Linux.Deployment.IGameRunningProbe
    {
        public bool IsRunning(DetectedGame game) => running(game);
    }

    // ---- the key -------------------------------------------------------------------------------------------------------

    [Fact]
    public void Key_LinuxDefault_IsCtrlAltG_InEveryForm_AndUpstreamsAltGraveIsStillAKey()
    {
        var key = OverlayKey.Default; // the owner's choice, 2026-12-16 (Linux deviation: KDE uses Alt + `)
        Assert.Equal("71,1,0,1", key.ToText());
        Assert.Equal("Ctrl + Alt + G", key.Display());
        Assert.Equal("CTRL+ALT+g", key.XdgTrigger());                // the GlobalShortcuts portal's trigger
        Assert.Equal(0x04000000 | 0x08000000 | 0x47, key.QtKey());    // KGlobalAccel's Ctrl+Alt+G
        var upstream = OverlayKey.Parse(OverlayKey.UpstreamDefaultText)!.Value; // still a key anyone can pick
        Assert.Equal("192,0,0,1", upstream.ToText());
        Assert.Equal("Alt + `", upstream.Display());
        Assert.Equal("ALT+grave", upstream.XdgTrigger());
        Assert.Equal(0x08000000 | 0x60, upstream.QtKey());
        var f5 = OverlayKey.Parse("116,1,1,0")!.Value;
        Assert.Equal("CTRL+SHIFT+F5", f5.XdgTrigger());
        Assert.Equal("Ctrl + Shift + F5", f5.Display());
        Assert.Null(OverlayKey.Parse("7,0,0,1"));   // not a key RHI can hand to the desktop
        Assert.Null(OverlayKey.Parse("garbage"));
    }

    [Fact]
    public void Key_NeedsCtrlOrAlt_OrShiftWithAnFKey()
    {
        Assert.False(OverlayKey.Parse("65,0,0,0")!.Value.HasModifier);
        Assert.False(OverlayKey.Parse("65,0,1,0")!.Value.HasModifier); // Shift + A
        Assert.True(OverlayKey.Parse("116,0,1,0")!.Value.HasModifier); // Shift + F5
        Assert.True(OverlayKey.Parse("65,1,0,0")!.Value.HasModifier);
    }

    [Fact]
    public void KGlobalAccel_AKeyRhisOwnOverlayActionHolds_IsNotAnotherPrograms()
    {
        // kglobalacceld counts the asking component's own actions as holders too: the holder's action id decides.
        Assert.True(KGlobalAccelShortcuts.IsOwn(["rhi-linux", "rhi-overlay", "RHI Linux", "Open the RHI overlay"], "rhi-linux"));
        Assert.False(KGlobalAccelShortcuts.IsOwn(["kwin", "Walk Through Windows of Current Application", "KWin", "…"], "rhi-linux"));
        Assert.False(KGlobalAccelShortcuts.IsOwn(["rhi-linux", "something else"], "rhi-linux"));
        Assert.False(KGlobalAccelShortcuts.IsOwn([], "rhi-linux"));
    }

    // ---- registration -------------------------------------------------------------------------------------------------

    private sealed class FakeBackend(ShortcutVia name, bool available, Func<OverlayKey, ShortcutResult> bind) : IShortcutBackend
    {
        public readonly List<string> Calls = [];
        public ShortcutVia Via => name;
        public event Action? Pressed;
        public void Press() => Pressed?.Invoke();
        public Task<bool> AvailableAsync(CancellationToken cancel) { Calls.Add("available"); return Task.FromResult(available); }
        public Task<ShortcutResult> BindAsync(OverlayKey key, CancellationToken cancel) { Calls.Add("bind " + key.ToText()); return Task.FromResult(bind(key)); }
        public Task ReleaseAsync() { Calls.Add("release"); return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Register_UsesThePortal_AndFallsBackToKGlobalAccelOnlyWhenThePortalCouldNot()
    {
        var portal = new FakeBackend(ShortcutVia.Portal, true, _ => ShortcutResult.Refused(ShortcutRefusal.Failed, ShortcutVia.Portal)); // no app id
        var kga = new FakeBackend(ShortcutVia.KGlobalAccel, true, k => new ShortcutResult(true, ShortcutRefusal.None, ShortcutVia.KGlobalAccel, k.Display()));
        var service = new OverlayHotkeyService(portal, kga);
        var pressed = 0;
        service.Pressed += () => pressed++;
        var result = await service.RegisterAsync(OverlayKey.Default);
        Assert.True(result.Held);
        Assert.Equal(ShortcutVia.KGlobalAccel, result.Via);
        Assert.Same(kga, service.Active);
        portal.Press();
        kga.Press();
        Assert.Equal(1, pressed); // only the backend holding the key counts

        await service.ReleaseAsync();
        Assert.False(service.Held);
        Assert.Equal("release", kga.Calls[^1]);
    }

    [Fact]
    public async Task Register_NeverGoesRoundTheDesktop_WhenTheKeyIsTakenOrTheUserDeclined()
    {
        foreach (var refusal in new[] { ShortcutRefusal.Taken, ShortcutRefusal.Declined })
        {
            var portal = new FakeBackend(ShortcutVia.Portal, true, _ => ShortcutResult.Refused(refusal, ShortcutVia.Portal));
            var kga = new FakeBackend(ShortcutVia.KGlobalAccel, true, k => new ShortcutResult(true, ShortcutRefusal.None, ShortcutVia.KGlobalAccel));
            var service = new OverlayHotkeyService(portal, kga);
            var result = await service.RegisterAsync(OverlayKey.Default);
            Assert.False(result.Held);
            Assert.Equal(refusal, result.Refusal);
            Assert.Empty(kga.Calls);
        }
    }

    [Fact]
    public async Task Register_IsRefusedWithAReason_WithoutADesktopService_OrWithoutAModifier()
    {
        var service = new OverlayHotkeyService(new FakeBackend(ShortcutVia.Portal, false, _ => throw new InvalidOperationException()),
            new FakeBackend(ShortcutVia.KGlobalAccel, false, _ => throw new InvalidOperationException()));
        Assert.Equal(ShortcutRefusal.NoDesktopSupport, (await service.RegisterAsync(OverlayKey.Default)).Refusal);

        var portal = new FakeBackend(ShortcutVia.Portal, true, k => new ShortcutResult(true, ShortcutRefusal.None, ShortcutVia.Portal));
        service = new OverlayHotkeyService(portal);
        Assert.Equal(ShortcutRefusal.NotAKey, (await service.RegisterAsync(OverlayKey.Parse("65,0,0,0"))).Refusal);
        Assert.Empty(portal.Calls); // a key on its own is never handed to the desktop
    }

    /// <summary>The portal's dialog: the answer comes only when the user picks, or (cancelled) the bind lets go and fails.</summary>
    private sealed class DialogBackend(bool answerHeldOnCancel) : IShortcutBackend
    {
        public readonly List<string> Calls = [];
        public ShortcutVia Via => ShortcutVia.Portal;
        public event Action? Pressed { add { } remove { } }
        public Task<bool> AvailableAsync(CancellationToken cancel) => Task.FromResult(true);
        public async Task<ShortcutResult> BindAsync(OverlayKey key, CancellationToken cancel)
        {
            Calls.Add("bind");
            try { await Task.Delay(Timeout.Infinite, cancel); }
            catch (OperationCanceledException) when (!answerHeldOnCancel)
            {
                Calls.Add("closed"); // PortalShortcuts closes the Request and the session it asked for
                return ShortcutResult.Refused(ShortcutRefusal.Failed, Via);
            }
            catch (OperationCanceledException) { }
            return new ShortcutResult(true, ShortcutRefusal.None, Via); // the user picked just as it was cancelled
        }
        public Task ReleaseAsync() { Calls.Add("release"); return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Register_TurnedOffWhileThePortalDialogIsOpen_LeavesNothingBound(bool answerHeldOnCancel)
    {
        var portal = new DialogBackend(answerHeldOnCancel);
        var kga = new FakeBackend(ShortcutVia.KGlobalAccel, true, k => new ShortcutResult(true, ShortcutRefusal.None, ShortcutVia.KGlobalAccel));
        var service = new OverlayHotkeyService(portal, kga);
        using var cancel = new CancellationTokenSource();
        var register = service.RegisterAsync(OverlayKey.Default, cancel.Token);
        while (portal.Calls.Count == 0) await Task.Delay(5);
        cancel.Cancel(); // Settings: the overlay off while the dialog is up
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => register);
        Assert.False(service.Held);
        Assert.Null(service.Active);
        Assert.Empty(kga.Calls); // KGlobalAccel is never asked after a cancel
        Assert.Equal(answerHeldOnCancel ? "release" : "closed", portal.Calls[^1]);
    }

    // ---- KWin scripts ---------------------------------------------------------------------------------------------------

    [Fact]
    public void KWinScripts_PluginNamesCarryTheirRhi_AndOnlyTheseAreEverCleanedUp()
    {
        Assert.Equal(4242, KWinScripts.OwnerOf("rhi-overlay-4242-7"));
        Assert.Null(KWinScripts.OwnerOf("rhi-overlay"));      // the one name older builds used: theirs ran and unloaded in one call
        Assert.Null(KWinScripts.OwnerOf("rhi-overlay-x-1"));
        Assert.Null(KWinScripts.OwnerOf("someone-else-12-3"));
        Assert.Null(KWinScripts.OwnerOf("rhi-overlay-0-1"));
    }

    [Fact]
    public void KWinScripts_PutOnlyNumbersAndRhisOwnCaptionInAScript_AndAnswerOnlyToRhisOwnBusName()
    {
        Assert.Contains("w.pid === 1234 && w.caption === \"RHI Overlay\"", KWinActivation.Script(1234, "RHI Overlay\"; evil()"[..11]));
        Assert.Equal("\"RHI Overlay evil\"", KWinScripts.JsString("RHI Overlay\"); evil();//"));
        Assert.Contains("callDBus(\":1.42\"", KWinActiveWindow.Script(":1.42"));
        Assert.Throws<ArgumentException>(() => KWinActiveWindow.Script(":1.42\"); evil(); //"));
        Assert.Throws<ArgumentException>(() => KWinActiveWindow.Script("org.kde.KWin"));
    }

    // ---- one overlay key per desktop session (Sol round 2, S12; round 3, S16) --------------------------------------------

    /// <summary>A private session bus of the test's own (never the user's), stopped by its PID at the end; can be restarted.</summary>
    private sealed class PrivateBus : IDisposable
    {
        private System.Diagnostics.Process _daemon;
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "rb" + Guid.NewGuid().ToString("N")[..8]); // a socket path has 108 bytes
        public string Address => "unix:path=" + Path.Combine(_folder, "bus"); // no guid: the restarted daemon is the same bus to a client
        public int Connections;

        public PrivateBus()
        {
            Directory.CreateDirectory(_folder);
            _daemon = Start();
        }

        private System.Diagnostics.Process Start()
        {
            var start = new System.Diagnostics.ProcessStartInfo("dbus-daemon") { UseShellExecute = false, RedirectStandardOutput = true };
            foreach (var a in new[] { "--session", "--nofork", "--print-address", "--address=" + Address }) start.ArgumentList.Add(a);
            var daemon = System.Diagnostics.Process.Start(start)!;
            if (daemon.StandardOutput.ReadLine() is null) throw new InvalidOperationException("dbus-daemon gave no address");
            return daemon;
        }

        /// <summary>The bus goes away (every connection on it drops) and comes back.</summary>
        public void Restart()
        {
            Stop();
            try { File.Delete(Path.Combine(_folder, "bus")); } catch (IOException) { }
            _daemon = Start();
        }

        public async Task<Tmds.DBus.Protocol.DBusConnection?> ConnectAsync()
        {
            Interlocked.Increment(ref Connections);
            var c = new Tmds.DBus.Protocol.DBusConnection(Address);
            await c.ConnectAsync();
            return c;
        }

        private void Stop()
        {
            try { _daemon.Kill(); _daemon.WaitForExit(2000); } catch (InvalidOperationException) { }
            _daemon.Dispose();
        }

        public void Dispose()
        {
            Stop();
            try { Directory.Delete(_folder, true); } catch (IOException) { }
        }
    }

    private static async Task Until(Func<bool> done, int ms = 3000)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done() && clock.ElapsedMilliseconds < ms) await Task.Delay(20);
    }

    [Fact]
    public async Task KeyName_LostWithItsConnection_DeactivatesTheKey_AndThatRhisCleanUpNeverTakesTheNewOwnersKey()
    {
        // Sol round 4 (S19): A's ownership connection drops (here: A's connection to the bus closed under it)
        using var bus = new PrivateBus();
        Tmds.DBus.Protocol.DBusConnection? aConnection = null;
        var kgaA = new FakeBackend(ShortcutVia.KGlobalAccel, true, k => new ShortcutResult(true, ShortcutRefusal.None, ShortcutVia.KGlobalAccel));
        var kgaB = new FakeBackend(ShortcutVia.KGlobalAccel, true, k => new ShortcutResult(true, ShortcutRefusal.None, ShortcutVia.KGlobalAccel));
        await using var a = new OverlayHotkeyService(kgaA) { KeyOwner = new OverlayKeyOwner(async () => aConnection = await bus.ConnectAsync()) };
        await using var b = new OverlayHotkeyService(kgaB) { KeyOwner = new OverlayKeyOwner(bus.ConnectAsync) };
        Assert.True((await a.RegisterAsync(OverlayKey.Default)).Held);
        aConnection!.Dispose();
        await Until(() => !a.Held);
        Assert.False(a.Held);                        // A no longer treats the key as its own
        Assert.Equal("release", kgaA.Calls[^1]);     // and let go of the backend
        Assert.False(a.KeyOwner!.Owned);

        Assert.True((await b.RegisterAsync(OverlayKey.Default)).Held); // B takes the name and binds
        var cleaned = 0;
        await a.CleanUpLeftoverAsync(() => { cleaned++; return Task.CompletedTask; });
        Assert.Equal(0, cleaned); // A's clean-up never releases B's key
    }

    [Fact]
    public async Task KeyName_LostWhenTheBusGoes_IsTakenAgainOnANewConnection_OnceTheBusIsBack()
    {
        using var bus = new PrivateBus();
        await using var owner = new OverlayKeyOwner(bus.ConnectAsync);
        var lost = 0;
        owner.Lost += () => Interlocked.Increment(ref lost);
        Assert.True(await owner.TryOwnAsync());
        bus.Restart();
        await Until(() => lost > 0);
        Assert.Equal(1, lost);
        Assert.False(owner.Owned);
        Assert.True(await owner.TryOwnAsync()); // a dead connection is never reused
        Assert.Equal(2, bus.Connections);
    }

    [Fact]
    public async Task KeyName_LostOnTheBus_IsNoticed_AndAStaleOwnedFlagIsNeverTrusted()
    {
        using var bus = new PrivateBus();
        Tmds.DBus.Protocol.DBusConnection? connection = null;
        await using var owner = new OverlayKeyOwner(async () => connection = await bus.ConnectAsync());
        var lost = 0;
        owner.Lost += () => Interlocked.Increment(ref lost);
        Assert.True(await owner.TryOwnAsync());
        // The name goes from under it (NameLost from the bus): released on its connection behind its back
        await connection!.CallMethodAsync(Bus.Call(connection, Bus.DBusName, "/org/freedesktop/DBus", Bus.DBusName, "ReleaseName", "s",
            (ref Tmds.DBus.Protocol.MessageWriter w) => w.WriteString(OverlayKeyOwner.Name)));
        await Until(() => lost > 0);
        Assert.Equal(1, lost);
        Assert.False(owner.Owned);
        Assert.True(await owner.ConfirmAsync() == false);
        Assert.True(await owner.TryOwnAsync()); // asked for again, on the live connection
        Assert.True(await owner.ConfirmAsync());
    }

    [Fact]
    public async Task KeyName_AStaleOwnedFlag_IsCheckedWithTheBus_BeforeOwningOrCleaningUp()
    {
        // The loss's news hasn't arrived (watches off): A still thinks it owns the name, B has it
        using var bus = new PrivateBus();
        Tmds.DBus.Protocol.DBusConnection? aConnection = null;
        var aOwner = new OverlayKeyOwner(async () => aConnection = await bus.ConnectAsync()) { Watch = false };
        var kgaA = new FakeBackend(ShortcutVia.KGlobalAccel, true, k => new ShortcutResult(true, ShortcutRefusal.None, ShortcutVia.KGlobalAccel));
        await using var a = new OverlayHotkeyService(kgaA) { KeyOwner = aOwner };
        await using var b = new OverlayKeyOwner(bus.ConnectAsync);
        Assert.True(await aOwner.TryOwnAsync());
        await aConnection!.CallMethodAsync(Bus.Call(aConnection, Bus.DBusName, "/org/freedesktop/DBus", Bus.DBusName, "ReleaseName", "s",
            (ref Tmds.DBus.Protocol.MessageWriter w) => w.WriteString(OverlayKeyOwner.Name)));
        Assert.True(await b.TryOwnAsync());
        Assert.True(aOwner.Owned);                  // stale
        Assert.False(await aOwner.ConfirmAsync());  // the bus says otherwise
        var cleaned = 0;
        await a.CleanUpLeftoverAsync(() => { cleaned++; return Task.CompletedTask; });
        Assert.Equal(0, cleaned);                   // never B's key
        Assert.False(await aOwner.TryOwnAsync());   // asked again: B owns it
    }

    [Fact]
    public async Task KeyName_IsOwnedByOneRhiOnTheSessionBus_WhateverItsEnvironment_AndFreedWhenItsConnectionGoes()
    {
        using var bus = new PrivateBus();
        var first = new OverlayKeyOwner(bus.ConnectAsync);
        await using var second = new OverlayKeyOwner(bus.ConnectAsync); // another copy, started without XDG_RUNTIME_DIR: same bus
        Assert.True(await first.TryOwnAsync());
        Assert.True(await first.TryOwnAsync()); // owned already
        Assert.False(await second.TryOwnAsync());
        await first.ReleaseAsync();
        Assert.True(await second.TryOwnAsync());
        await second.ReleaseAsync();

        Assert.True(await first.TryOwnAsync());
        await first.DisposeAsync(); // its connection closed, as the bus sees a process that died
        Assert.True(await second.TryOwnAsync());
    }

    [Fact]
    public async Task KeyName_ACrashedHoldersNameIsFreed_ByTheBus()
    {
        using var bus = new PrivateBus();
        // A real other process owns the name on the private bus (dbus-test-tool's black hole claims it and stays)
        var start = new System.Diagnostics.ProcessStartInfo("dbus-test-tool") { UseShellExecute = false };
        foreach (var a in new[] { "black-hole", "--session", "--name=" + OverlayKeyOwner.Name }) start.ArgumentList.Add(a);
        start.Environment["DBUS_SESSION_BUS_ADDRESS"] = bus.Address;
        using var holder = System.Diagnostics.Process.Start(start)!;
        using (var watch = (await bus.ConnectAsync())!)
        {
            var wait = System.Diagnostics.Stopwatch.StartNew(); // until the holder has claimed it (asked, never taken)
            while (await Bus.OwnerOfAsync(watch, OverlayKeyOwner.Name) is null && wait.ElapsedMilliseconds < 5000) await Task.Delay(20);
            Assert.NotNull(await Bus.OwnerOfAsync(watch, OverlayKeyOwner.Name));
        }
        await using var mine = new OverlayKeyOwner(bus.ConnectAsync);
        Assert.False(await mine.TryOwnAsync()); // a live holder keeps it
        holder.Kill(); // SIGKILL: it runs no code (only the process this test started)
        holder.WaitForExit();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!await mine.TryOwnAsync() && clock.ElapsedMilliseconds < 3000) await Task.Delay(20);
        Assert.True(mine.Owned); // the bus freed the dead holder's name
    }

    [Fact]
    public async Task TwoRhis_OnlyOneHoldsTheKey_AndTheStartCleanUpNeverTakesALiveOnesKey()
    {
        using var bus = new PrivateBus();
        var kgaA = new FakeBackend(ShortcutVia.KGlobalAccel, true, k => new ShortcutResult(true, ShortcutRefusal.None, ShortcutVia.KGlobalAccel));
        var kgaB = new FakeBackend(ShortcutVia.KGlobalAccel, true, k => new ShortcutResult(true, ShortcutRefusal.None, ShortcutVia.KGlobalAccel));
        await using var a = new OverlayHotkeyService(kgaA) { KeyOwner = new OverlayKeyOwner(bus.ConnectAsync) };
        await using var b = new OverlayHotkeyService(kgaB) { KeyOwner = new OverlayKeyOwner(bus.ConnectAsync) };
        Assert.True((await a.RegisterAsync(OverlayKey.Default)).Held);

        var cleaned = 0;
        await b.CleanUpLeftoverAsync(() => { cleaned++; return Task.CompletedTask; }); // B starts with its overlay off
        Assert.Equal(0, cleaned);                                                      // A's key is A's
        var refused = await b.RegisterAsync(OverlayKey.Default);
        Assert.False(refused.Held);
        Assert.Equal(ShortcutRefusal.Taken, refused.Refusal);
        Assert.Empty(kgaB.Calls); // the desktop is never asked for the key A holds

        await a.ReleaseAsync();
        await b.CleanUpLeftoverAsync(() => { cleaned++; return Task.CompletedTask; }); // nobody holds it: a leftover may go
        Assert.Equal(1, cleaned);
        Assert.True((await b.RegisterAsync(OverlayKey.Default)).Held);
    }

    [Fact]
    public void SessionFolder_IsTheRuntimeFolder_ElseTheConfigFolder()
    {
        Assert.Equal("/run/user/1000/rhi-linux", OverlaySessionFolder.For(n => n == "XDG_RUNTIME_DIR" ? "/run/user/1000" : null, "/cfg/a"));
        Assert.Equal("/cfg/a", OverlaySessionFolder.For(_ => null, "/cfg/a"));
    }

    // ---- KWin scripts' records (Sol round 2, S15) ----------------------------------------------------------------------

    [Fact]
    public async Task KWinScriptRecords_TwoRhisAdding100Each_Keep200_AndTheSweepTakesOnlyThoseWhoseRhiIsGone()
    {
        var folder = Path.Combine(Path.GetTempPath(), "rhi-kwin-records-" + Guid.NewGuid().ToString("N"));
        try
        {
            var a = new ProcessEntry(4100, 1, 'S', 41000, "RHI");
            var b = new ProcessEntry(4200, 1, 'S', 42000, "RHI");
            await Task.WhenAll(
                Task.Run(() => Parallel.For(1, 101, n => KWinScripts.NoteLoaded(folder, $"rhi-overlay-4100-{n}", a))),
                Task.Run(() => Parallel.For(1, 101, n => KWinScripts.NoteLoaded(folder, $"rhi-overlay-4200-{n}", b))));
            Assert.Equal(200, Directory.GetFiles(folder).Length);

            // RHI 4100 runs; 4200's number now belongs to another program (another start time): its plugins are abandoned
            var table = new Table((4100, 1, ["RHI"]), (4200, 1, ["something else"]));
            var live = new Dictionary<int, ulong> { [4100] = 41000, [4200] = 99 };
            var gone = KWinScripts.Abandoned(folder, new StartTimes(table, live));
            Assert.Equal(100, gone.Count);
            Assert.All(gone, p => Assert.StartsWith("rhi-overlay-4200-", p));

            KWinScripts.ForgetLoaded(folder, "rhi-overlay-4100-1");
            File.WriteAllText(Path.Combine(folder, "notes.txt"), "not one of RHI's");
            Assert.Equal(199, Directory.GetFiles(folder).Length - 1);
            Assert.Equal(100, KWinScripts.Abandoned(folder, new StartTimes(table, live)).Count); // other files are left alone
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }

    private sealed class StartTimes(IProcessTable inner, Dictionary<int, ulong> starts) : IProcessTable
    {
        public ProcessEntry? Get(int pid) => inner.Get(pid) is { } e && starts.TryGetValue(pid, out var t) ? e with { StartTime = t } : null;
        public IReadOnlyList<ProcessEntry> All() => inner.All();
        public IReadOnlyList<string> CommandLine(int pid) => inner.CommandLine(pid);
        public bool SignalIfSame(ProcessEntry entry, int signal) => false;
    }

    // ---- council r1 (Astra 8): KWin's active window, watched by one script ---------------------------------------------

    /// <summary>
    /// KWin's scripting on the test's private bus: owns org.kde.KWin, loads a script file, and "runs" it the way KWin would
    /// for RHI's watch: calls its Active method with the window in front, now and at each change.
    /// </summary>
    private sealed class FakeKWin : Tmds.DBus.Protocol.IPathMethodHandler, IDisposable
    {
        private readonly Tmds.DBus.Protocol.DBusConnection _connection;
        private string? _script;
        private (string Name, string Path)? _target;
        public int Loads, Runs, Unloads;
        public int Front { get; set; }

        private FakeKWin(Tmds.DBus.Protocol.DBusConnection connection) => _connection = connection;

        public static async Task<FakeKWin> StartAsync(PrivateBus bus, int front)
        {
            var kwin = new FakeKWin((await bus.ConnectAsync())!) { Front = front };
            kwin._connection.AddMethodHandler(kwin);
            await kwin._connection.CallMethodAsync(Bus.Call(kwin._connection, Bus.DBusName, "/org/freedesktop/DBus", Bus.DBusName, "RequestName", "su",
                (ref Tmds.DBus.Protocol.MessageWriter w) => { w.WriteString(KWinScripts.Service); w.WriteUInt32(4); }), (m, _) => m.GetBodyReader().ReadUInt32());
            return kwin;
        }

        public string Path => "/Scripting";
        public bool HandlesChildPaths => true;

        public async ValueTask HandleMethodAsync(Tmds.DBus.Protocol.MethodContext context)
        {
            var request = context.Request;
            switch (request.MemberAsString)
            {
                case "loadScript":
                    var reader = request.GetBodyReader();
                    _script = File.ReadAllText(reader.ReadString());
                    Loads++;
                    using (var w = context.CreateReplyWriter("i")) { w.WriteInt32(1); context.Reply(w.CreateMessage()); }
                    return;
                case "run":
                    Runs++;
                    var m = System.Text.RegularExpressions.Regex.Match(_script!, "callDBus\\(\"(:[0-9.]+)\", \"([^\"]+)\"");
                    _target = (m.Groups[1].Value, m.Groups[2].Value);
                    using (var w = context.CreateReplyWriter(null)) context.Reply(w.CreateMessage());
                    await ActivateAsync(Front); // the script reports the window in front at once
                    return;
                case "unloadScript":
                    Unloads++;
                    using (var w = context.CreateReplyWriter("b")) { w.WriteBool(true); context.Reply(w.CreateMessage()); }
                    return;
                default:
                    context.ReplyUnknownMethodError();
                    return;
            }
        }

        /// <summary>A window of <paramref name="pid"/> is activated: the loaded script's windowActivated handler calls back.</summary>
        public async Task ActivateAsync(int pid)
        {
            Front = pid;
            if (_target is not { } target) return;
            await _connection.CallMethodAsync(Bus.Call(_connection, target.Name, target.Path, "org.rhi_linux.Overlay", "Active", "i",
                (ref Tmds.DBus.Protocol.MessageWriter w) => w.WriteInt32(pid)));
        }

        public void Dispose() => _connection.Dispose();
    }

    private static async Task<int?> PidSoon(KWinActiveWindowWatch watch, int? wanted)
    {
        for (var i = 0; i < 100 && watch.Pid != wanted; i++) await Task.Delay(20);
        return watch.Pid;
    }

    [Fact]
    public async Task KWinsActiveWindow_IsWatchedByOneScript_EveryChangeReachesRhi_AndOnlyKWinIsBelieved()
    {
        using var bus = new PrivateBus();
        using var kwin = await FakeKWin.StartAsync(bus, front: 4242);
        var folder = Directory.CreateTempSubdirectory("rhi-kwin-watch-").FullName;
        var records = Path.Combine(folder, "records");
        try
        {
            await using var watch = new KWinActiveWindowWatch(bus.ConnectAsync, Path.Combine(folder, "scripts"), records);
            Assert.True(await watch.StartAsync());
            Assert.Equal(4242, await PidSoon(watch, 4242));

            await kwin.ActivateAsync(777); // a native Wayland window in front: XWayland doesn't know it, KWin does
            Assert.Equal(777, await PidSoon(watch, 777));
            await kwin.ActivateAsync(4242); // back to the XWayland game
            Assert.Equal(4242, await PidSoon(watch, 4242));
            for (var i = 0; i < 20; i++) _ = watch.Pid; // the passthrough's checks read it
            Assert.Equal((1, 1), (kwin.Loads, kwin.Runs)); // one script, not one per check
            Assert.Single(Directory.GetFiles(records)); // recorded while loaded (a crash's clean-up finds it)

            // Another program on the bus pretending to be KWin is not believed
            using var other = (await bus.ConnectAsync())!;
            await Assert.ThrowsAnyAsync<Tmds.DBus.Protocol.DBusExceptionBase>(async () => await other.CallMethodAsync(Bus.Call(other, watch.BusName!,
                "/org/rhi_linux/overlay/active_window_watch", "org.rhi_linux.Overlay", "Active", "i", (ref Tmds.DBus.Protocol.MessageWriter w) => w.WriteInt32(1))));
            Assert.Equal(4242, watch.Pid);

            await watch.DisposeAsync();
            Assert.Equal(1, kwin.Unloads);
            Assert.Empty(Directory.GetFiles(records));
            Assert.Null(watch.Pid);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task WithoutKWin_TheWatchDoesntRun_AndThePassthroughKeepsToX11()
    {
        using var bus = new PrivateBus();
        var folder = Directory.CreateTempSubdirectory("rhi-kwin-watch-").FullName;
        try
        {
            await using var watch = new KWinActiveWindowWatch(bus.ConnectAsync, Path.Combine(folder, "scripts"), Path.Combine(folder, "records"));
            Assert.False(await watch.StartAsync());
            Assert.Null(watch.Pid);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void ThePassthroughAndTheResolver_ReadTheWindowInFrontOneWay_BothDirectionsBetweenXWaylandAndWayland()
    {
        // XWayland game in front, then a native Wayland window (no X11 window active: KWin's watch says which), and back
        Assert.Equal(12, OverlayGameResolver.FrontPid(new FrontWindow(FrontKind.Window, 0x400001, 12), compositorFront: 777));
        Assert.Equal(777, OverlayGameResolver.FrontPid(new FrontWindow(FrontKind.None, 0, 0), compositorFront: 777));
        Assert.Equal(777, OverlayGameResolver.FrontPid(new FrontWindow(FrontKind.Unknown, 0, 0), compositorFront: 777));
        Assert.Equal(0, OverlayGameResolver.FrontPid(new FrontWindow(FrontKind.None, 0, 0), compositorFront: null)); // no KWin: as before
    }

    [Fact]
    public void TheWatchScript_ReportsNowAndAtEveryActivation_ToRhisOwnNameOnly()
    {
        var script = KWinActiveWindowWatch.Script(":1.42");
        Assert.Contains("workspace.windowActivated.connect(rhiReport)", script);
        Assert.Contains("workspace.clientActivated.connect(rhiReport)", script); // Plasma 5
        Assert.Contains("callDBus(\":1.42\"", script);
        Assert.Throws<ArgumentException>(() => KWinActiveWindowWatch.Script(":1.42\"); evil(); //"));
    }
}
