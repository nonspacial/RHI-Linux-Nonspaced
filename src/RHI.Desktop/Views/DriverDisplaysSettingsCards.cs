using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Displays;
using RHI.Platform.Linux.Hdr;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.Views;

/// <summary>
/// w15/driver-displays: Settings › Displays › Monitors (#371, upstream 2.9.6.2 / 2.9.6.5 <c>SettingsHandler.Monitors</c>),
/// Launch &amp; presets › When a game starts › Display layout (#372, <c>SettingsHandler.DisplayLayouts</c>), Driver Settings ›
/// Driver updates (#374, <c>SettingsHandler.DriverUpdates</c>) and Driver defaults' G-Sync ⚙ and background FPS ⚙ (#373,
/// <c>SettingsHandler.GSyncMonitors</c> / <c>.BackgroundFps</c>). Every change goes through the shell's presenter; a
/// monitor change through kscreen-doctor runs off the UI thread.
/// </summary>
internal static class DriverDisplaysSettingsCards
{
    private static string T(string key) => UiLocalizationService.Text(key);
    private static string TF(string key, params object?[] args) => UiLocalizationService.Format(key, args);

    private static string Hz(double hz) => hz.ToString("0.###", CultureInfo.CurrentCulture);

    // ── Monitors ────────────────────────────────────────────────────────────

    internal static Border Monitors(MainWindowViewModel vm, Action<string> show)
    {
        var presenter = vm.DriverDisplays;
        var body = new StackPanel { Spacing = 14, Name = "MonitorsBody" };
        var pending = new StackPanel { Spacing = 8, IsVisible = false, Name = "MonitorsPending" };
        var pendingText = new TextBlock { TextWrapping = TextWrapping.Wrap, Name = "MonitorsPendingText" };
        var keep = SettingsLayout.Primary(T("Dd.Keep"), name: "MonitorsKeep");
        var revert = SettingsLayout.Button(T("Dd.Revert"), name: "MonitorsRevert");
        pending.Children.Add(pendingText);
        var forget = SettingsLayout.Danger(T("Dd.Forget"), T("Dd.ForgetTip"), "MonitorsForget");
        pending.Children.Add(SettingsLayout.Buttons(keep, revert, forget));
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        var busy = false;

        void Message(string text)
        {
            body.Children.Clear();
            body.Children.Add(SettingsLayout.Help(text));
        }

        void ShowPending()
        {
            if (presenter.Monitors?.Pending is not { } p)
            {
                pending.IsVisible = false;
                timer.Stop();
                return;
            }
            var left = Math.Max(0, (int)Math.Ceiling((p.DeadlineUtc - DateTime.UtcNow).TotalSeconds));
            // r2: waiting (Keep / Revert), being put back (nothing to press), or failed (Revert retries, Forget drops it).
            pendingText.Text = p.State switch
            {
                MonitorChangeState.Restoring => TF("Dd.Restoring", p.Output, p.From.Width, p.From.Height, Hz(p.From.RefreshHz)),
                MonitorChangeState.Failed => TF("Dd.RestoreFailed", p.Output, p.From.Width, p.From.Height, Hz(p.From.RefreshHz)),
                _ => TF("Dd.KeepPrompt", p.Output, p.From.Width, p.From.Height, Hz(p.From.RefreshHz), left)
            };
            keep.IsVisible = p.State == MonitorChangeState.Waiting;
            revert.IsVisible = p.State != MonitorChangeState.Restoring;
            forget.IsVisible = p.State == MonitorChangeState.Failed;
            pending.IsVisible = true;
            if (!timer.IsEnabled) timer.Start();
        }
        timer.Tick += (_, _) => ShowPending();

        async Task Reload()
        {
            if (!presenter.CanChangeDisplays || presenter.Monitors is null)
            {
                Message(T("Dd.MonitorsKdeOnly"));
                return;
            }
            if (body.Children.Count == 0) Message(T("Dd.MonitorsReading"));
            var outputs = await presenter.ReadOutputsAsync();
            if (outputs is not { Count: > 0 })
            {
                Message(T("Dd.MonitorsUnreadable"));
                return;
            }
            Render(outputs, await Task.Run(() => ColourProfiles.List(ColourProfiles.Folders())));
        }

        void Render(IReadOnlyList<KScreenOutput> outputs, IReadOnlyList<string> files)
        {
            body.Children.Clear();
            foreach (var output in outputs) body.Children.Add(Monitor(output, files));
            ShowPending();
        }

        async Task Change(Func<MonitorService, Task<MonitorChangeResult>> change, string failed)
        {
            if (busy || presenter.Monitors is not { } service) return;
            busy = true;
            try
            {
                var result = await Task.Run(() => change(service));
                if (result.Outcome == MonitorChangeOutcome.Failed) show(failed);
                else if (result.Outcome == MonitorChangeOutcome.Busy)
                    show(result.Pending?.State == MonitorChangeState.Failed ? T("Dd.FailedFirst") : T("Dd.KeepFirst"));
            }
            finally { busy = false; }
            await Reload();
        }

        Control Monitor(KScreenOutput o, IReadOnlyList<string> files)
        {
            var panel = new StackPanel { Spacing = 6 };
            panel.Children.Add(new TextBlock
            {
                Text = o.IsMain ? TF("Dd.MainDisplay", o.Name) : o.Name, FontWeight = FontWeight.SemiBold,
            });
            var enabled = o.Enabled && o.Current is not null;
            var sizes = o.Modes.GroupBy(m => (m.Width, m.Height)).OrderByDescending(g => (long)g.Key.Width * g.Key.Height).ThenByDescending(g => g.Key.Width)
                .Select(g => g.Key).ToList();
            var res = new ComboBox
            {
                ItemsSource = sizes.Select(s => $"{s.Width} x {s.Height}").ToList(), MinWidth = 150, IsEnabled = enabled, Name = "MonitorResolution" + o.Name,
                SelectedIndex = o.Current is { } c ? sizes.IndexOf((c.Width, c.Height)) : -1,
            };
            SettingsLayout.Tip(res, T("Dd.ResolutionTip"));
            var rates = o.Current is { } cur ? o.Modes.Where(m => m.Width == cur.Width && m.Height == cur.Height).OrderByDescending(m => m.RefreshHz).ToList() : [];
            var rate = new ComboBox
            {
                ItemsSource = rates.Select(m => Hz(m.RefreshHz) + " Hz").ToList(), MinWidth = 120, IsEnabled = enabled, Name = "MonitorRefresh" + o.Name,
                SelectedIndex = rates.FindIndex(m => m.Id == o.CurrentModeId),
            };
            SettingsLayout.Tip(rate, T("Dd.RefreshTip"));
            var hdr = new ComboBox
            {
                ItemsSource = new[] { T("DmChoice.Off"), T("DmChoice.On") }, SelectedIndex = o.HdrOn ? 1 : 0, MinWidth = 90,
                IsEnabled = enabled && o.HdrCapable, Name = "MonitorHdr" + o.Name,
            };
            ToolTip.SetShowOnDisabled(hdr, true);
            SettingsLayout.Tip(hdr, o.HdrCapable ? T("Dd.HdrTip") : T("Dd.HdrUnsupportedTip"));
            var choices = ColourProfiles.Choices(o, files);
            var current = ColourProfiles.Current(o);
            var profile = new ComboBox
            {
                ItemsSource = choices.Select(ProfileLabel).ToList(), MinWidth = 170, IsEnabled = enabled && (o.IccCapable || o.HdrOn), Name = "MonitorProfile" + o.Name,
                SelectedIndex = choices.ToList().FindIndex(ch => ch.Same(current)),
            };
            ToolTip.SetShowOnDisabled(profile, true);
            SettingsLayout.Tip(profile, o.HdrOn ? T("Dd.ProfileHdrTip") : T("Dd.ProfileSdrTip"));

            res.SelectionChanged += (_, _) =>
            {
                if (res.SelectedIndex < 0 || o.Current is not { } now || sizes[res.SelectedIndex] == (now.Width, now.Height)) return;
                var size = sizes[res.SelectedIndex];
                var candidates = o.Modes.Where(m => m.Width == size.Width && m.Height == size.Height).ToList();
                var pick = candidates.OrderBy(m => Math.Abs(m.RefreshHz - now.RefreshHz)).First();
                UiExceptionGuard.Forget(Change(s => s.SetModeAsync(o, pick), TF("Dd.ModeFailed", pick.Width, pick.Height, Hz(pick.RefreshHz), o.Name)), "monitor-mode");
            };
            rate.SelectionChanged += (_, _) =>
            {
                if (rate.SelectedIndex < 0 || rates[rate.SelectedIndex].Id == o.CurrentModeId) return;
                var pick = rates[rate.SelectedIndex];
                UiExceptionGuard.Forget(Change(s => s.SetModeAsync(o, pick), TF("Dd.ModeFailed", pick.Width, pick.Height, Hz(pick.RefreshHz), o.Name)), "monitor-rate");
            };
            hdr.SelectionChanged += (_, _) =>
            {
                var on = hdr.SelectedIndex == 1;
                if (on == o.HdrOn) return;
                UiExceptionGuard.Forget(Change(s => s.SetHdrAsync(o, on), TF(on ? "Dd.HdrOnFailed" : "Dd.HdrOffFailed", o.Name)), "monitor-hdr");
            };
            profile.SelectionChanged += (_, _) =>
            {
                if (profile.SelectedIndex < 0 || choices[profile.SelectedIndex].Same(current)) return;
                var pick = choices[profile.SelectedIndex];
                UiExceptionGuard.Forget(Change(s => s.SetColourProfileAsync(o, pick), TF("Dd.ProfileFailed", o.Name, ProfileLabel(pick))), "monitor-profile");
            };

            var grid = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 12, LineSpacing = 6 };
            grid.Children.Add(Cell(T("Dd.Resolution"), res));
            grid.Children.Add(Cell(T("Dd.RefreshRate"), rate));
            grid.Children.Add(Cell(o.HdrCapable ? "HDR" : T("Dd.HdrUnsupported"), hdr));
            grid.Children.Add(Cell(T("Dd.ColourProfile"), profile));
            panel.Children.Add(grid);
            panel.Children.Add(SettingsLayout.Help(o.Current is { } m
                ? TF(o.HdrOn ? "Dd.NowHdrOn" : "Dd.NowHdrOff", m.Width, m.Height, Hz(m.RefreshHz))
                : T("Dd.Disabled")));
            return panel;
        }

        keep.Click += (_, _) =>
        {
            if (presenter.Monitors?.Keep() == false) show(T("Dd.KeepTooLate"));
            ShowPending();
        };
        forget.Click += async (_, _) =>
        {
            if (presenter.Monitors is not { } service) return;
            if (!await SettingsLayout.ConfirmAsync(TopLevel.GetTopLevel(body) as Window, T("Dd.Forget"), T("Dd.ForgetConfirm"), T("Dd.Forget"))) return;
            service.Forget();
            ShowPending();
        };
        revert.Click += (_, _) => UiExceptionGuard.Forget(Change(async s => { await s.RevertNowAsync(); return new(MonitorChangeOutcome.Changed); }, T("Dd.RevertFailed")), "monitor-revert");
        if (presenter.Monitors is { } monitors)
        {
            void OnReverted(PendingModeChange p, bool ok) => Dispatcher.UIThread.Post(() =>
            {
                show(ok ? TF("Dd.WentBack", p.Output, p.From.Width, p.From.Height, Hz(p.From.RefreshHz))
                        : TF("Dd.RevertFailedFor", p.Output, p.From.Width, p.From.Height));
                UiExceptionGuard.Forget(Reload(), "monitors-reload");
            });
            body.AttachedToVisualTree += (_, _) => monitors.Reverted += OnReverted;
            body.DetachedFromVisualTree += (_, _) => { monitors.Reverted -= OnReverted; timer.Stop(); };
        }
        // The monitors read last show at once (read at start-up, and again after each change); without them they are read
        // when Settings builds the card (upstream reads them in the background as Settings opens).
        if (presenter.CanChangeDisplays && presenter.Monitors is not null && presenter.Outputs.Count > 0)
            Render(presenter.Outputs, ColourProfiles.List(ColourProfiles.Folders()));
        else if (!presenter.CanChangeDisplays && presenter.ReadOnly is { } readOnly)
            RenderReadOnly(readOnly.Tool, readOnly.Monitors); // G1: off KDE Plasma, the list as the desktop reports it
        else
        {
            Message(presenter.CanChangeDisplays ? T("Dd.MonitorsReading") : T("Dd.MonitorsKdeOnly"));
            if (presenter.CanChangeDisplays) UiExceptionGuard.Forget(Reload(), "monitors-read");
            else UiExceptionGuard.Forget(ReadOnlyLater(), "monitors-read-only");
        }

        async Task ReadOnlyLater()
        {
            if (await presenter.ReadReadOnlyAsync() is { } list) RenderReadOnly(list.Tool, list.Monitors);
        }

        void RenderReadOnly(ReadOnlyMonitorTool tool, IReadOnlyList<ReadOnlyMonitor> monitors)
        {
            body.Children.Clear();
            foreach (var m in monitors)
            {
                var panel = new StackPanel { Spacing = 4, Name = "MonitorReadOnly" + m.Name };
                var title = m.Model is null ? m.Name : $"{m.Name} ({m.Model})";
                panel.Children.Add(new TextBlock { Text = m.Main ? TF("Dd.MainDisplay", title) : title, FontWeight = FontWeight.SemiBold });
                panel.Children.Add(SettingsLayout.Help(TF("Dd.NowReadOnly", m.Width, m.Height, Hz(m.RefreshHz))));
                body.Children.Add(panel);
            }
            body.Children.Add(SettingsLayout.Help(TF("Dd.MonitorsReadOnly", tool switch
            {
                ReadOnlyMonitorTool.Mutter => "GNOME (Mutter)",
                ReadOnlyMonitorTool.WlrRandr => "wlr-randr",
                _ => "xrandr"
            })));
        }

        var calibrate = SettingsLayout.Button(T("Dd.DisplaySettings"), T("Dd.DisplaySettingsTip"), "MonitorsDisplaySettings");
        calibrate.IsVisible = presenter.CanChangeDisplays;
        calibrate.Click += (_, _) => { if (!KdeDisplaySettings.TryOpen()) show(T("Dd.DisplaySettingsFailed")); };
        return SettingsLayout.Card(T("Dd.Monitors"), T("Dd.MonitorsShort"), TF("Dd.MonitorsMore", MonitorService.RevertSeconds),
            [SettingsLayout.Block(body), SettingsLayout.Block(pending), SettingsLayout.Block(SettingsLayout.Buttons(calibrate))]);
    }

    internal static string ProfileLabel(ColourProfileChoice choice) => choice.Source switch
    {
        ColourProfileSource.SRgb => T("Dd.ProfileNone"),
        ColourProfileSource.Edid => T("Dd.ProfileEdid"),
        _ => Path.GetFileNameWithoutExtension(choice.Path ?? "")
    };

    private static Control Cell(string label, Control control)
    {
        var cell = new StackPanel { Spacing = 3 };
        cell.Children.Add(new TextBlock { Text = label, Classes = { "muted" }, FontSize = 11 });
        cell.Children.Add(control);
        return cell;
    }

    // ── When a game starts › Display layout ─────────────────────────────────

    /// <summary>The row (the choice and Save current layout); <see cref="LayoutRow.Value"/> is what Save writes.</summary>
    internal sealed class LayoutRow
    {
        private readonly ComboBox _choice;
        private IReadOnlyList<DisplayModeChoice> _items = [];

        public LayoutRow(MainWindowViewModel vm, LinuxAppSettings settings, Action<string> show, Action changed)
        {
            var presenter = vm.DriverDisplays;
            _choice = new ComboBox { MinWidth = 230, MaxDropDownHeight = 300, Name = "DisplayLayoutDefault" };
            SettingsLayout.Tip(_choice, T("Dd.LayoutDefaultTip"));
            var save = SettingsLayout.Button(T("Dd.SaveLayout"), T("Dd.SaveLayoutTip"), "DisplayLayoutSave");
            var name = new TextBox { PlaceholderText = T("Dd.LayoutName"), Width = 160, MaxLength = DisplayLayoutStore.MaxNameLength, Name = "DisplayLayoutName" };
            _presenter = presenter;
            void Fill(string value) => Set(value);
            Fill(settings.DisplayLayoutDefault);
            _choice.AttachedToVisualTree += (_, _) => UiExceptionGuard.Forget(Refresh(), "layouts-read");
            async Task Refresh()
            {
                var value = Value(settings.DisplayLayoutDefault);
                await presenter.ReadOutputsAsync();
                Fill(value);
            }
            save.Click += (_, _) => UiExceptionGuard.Forget(SaveCurrent(), "layout-save");
            async Task SaveCurrent()
            {
                if (presenter.LayoutStore is not { } store) return;
                var title = name.Text?.Trim();
                switch (store.Problem(title, null))
                {
                    case DisplayLayoutStore.NameProblem.Empty: show(T("Dd.LayoutNameEmpty")); return;
                    case DisplayLayoutStore.NameProblem.TooLong: show(TF("Dd.LayoutNameTooLong", DisplayLayoutStore.MaxNameLength)); return;
                    case DisplayLayoutStore.NameProblem.Taken: show(TF("Dd.LayoutNameTaken", title)); return;
                }
                if (await presenter.ReadOutputsAsync() is not { Count: > 0 } outputs) { show(T("Dd.MonitorsUnreadable")); return; }
                SavedDisplayLayout saved;
                try { saved = store.Add(title!, DisplayLayouts.Capture(outputs)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    RHI.Core.Services.AppLog.Warn("display-layout", "could not save the layout", ex);
                    show(T("Dd.LayoutNotSaved"));
                    return;
                }
                // Upstream: saving also makes it the default for every game.
                Fill(DisplayLayouts.SavedPrefix + saved.Id);
                name.Text = "";
                changed();
                show(TF("Dd.LayoutSavedAs", saved.Name, saved.Layout.Summary));
            }
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            line.Children.Add(name);
            line.Children.Add(save);
            var panel = new StackPanel { Spacing = 6 };
            panel.Children.Add(_choice);
            panel.Children.Add(line);
            Control = presenter.CanChangeDisplays ? panel : SettingsLayout.Help(T("Dd.LayoutKdeOnly"));
        }

        public Control Control { get; }

        private readonly DriverDisplaysPresenter _presenter;

        /// <summary>Shows <paramref name="value"/> (a load, Save current layout, Reset settings: S5).</summary>
        public void Set(string value)
        {
            _items = _presenter.LayoutChoices(follow: false, keep: value);
            _choice.ItemsSource = _items.Select(i => i.Label).ToList();
            _choice.SelectedIndex = Math.Max(0, _items.ToList().FindIndex(i => i.Value.Equals(value, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>The default Save writes (the saved value while the row has no list, off KDE).</summary>
        public string Value(string saved)
            => _choice.SelectedIndex is var i && i >= 0 && i < _items.Count ? _items[i].Value : saved;
    }

    // ── Driver updates ──────────────────────────────────────────────────────

    internal static Border DriverUpdates(MainWindowViewModel vm, Action<string> show)
    {
        var presenter = vm.DriverDisplays;
        var line = new TextBlock { TextWrapping = TextWrapping.Wrap, Name = "DriverUpdatesLine" };
        var check = SettingsLayout.Button(T("Dd.CheckNow"), T("Dd.CheckNowTip"), "DriverUpdatesCheck");
        var notes = SettingsLayout.Button(T("Dd.ReleaseNotes"), T("Dd.ReleaseNotesTip"), "DriverUpdatesNotes");
        var dismiss = SettingsLayout.Button(T("Dd.Dismiss"), T("Dd.DismissTip"), "DriverUpdatesDismiss");
        void Sync()
        {
            var status = presenter.Driver?.Status;
            line.Text = status switch
            {
                null or { Applicable: false } => T("Dd.DriverNone"),
                { Latest: null } => TF("Dd.DriverLoaded", status.Installed),
                { UpdateAvailable: true } => DriverDisplaysPresenter.DriverNotice(status),
                _ => TF("Dd.DriverCurrent", status.Installed, status.Latest)
            };
            notes.IsVisible = status?.DetailsUrl is not null;
            dismiss.IsVisible = status is { UpdateAvailable: true } && status.Latest != vm.NvidiaDriverNoticeDismissed;
            check.IsEnabled = presenter.Driver is not null && status is { Applicable: true };
        }
        check.Click += async (_, _) =>
        {
            if (presenter.Driver is not { } driver) return;
            check.IsEnabled = false;
            line.Text = T("Dd.Checking");
            await Task.Run(() => driver.CheckAsync());
            Sync();
        };
        notes.Click += (_, _) =>
        {
            if (presenter.Driver?.Status.DetailsUrl is { } url && !LinuxDesktopOpener.TryOpenUri(url, out var error))
                show(UiLocalizationService.Present(error));
        };
        dismiss.Click += (_, _) =>
        {
            var latest = presenter.Driver?.Status.Latest;
            if (vm.SaveDriverDisplaySettings(s => s.NvidiaDriverNoticeDismissed = latest) is { } refused) show(refused);
            Sync();
        };
        Sync();
        return SettingsLayout.Card(T("Dd.DriverUpdates"), T("Dd.DriverUpdatesShort"), T("Dd.DriverUpdatesMore"),
            [SettingsLayout.Block(line), SettingsLayout.Block(SettingsLayout.Buttons(check, notes, dismiss))]);
    }

    // ── Driver defaults: G-Sync ⚙ and the background FPS ⚙ ──────────────────

    /// <summary>
    /// G-Sync with its ⚙ (upstream 2.9.6.3 "G-SYNC on each monitor"): a flyout listing each monitor's Adaptive Sync policy
    /// (KWin's Never / Automatic / Always), changed at once through kscreen-doctor.
    /// </summary>
    internal static Control GSyncRow(MainWindowViewModel vm, Action<string> show)
    {
        var presenter = vm.DriverDisplays;
        var cog = new Button { Content = "⚙", Classes = { "rhi" }, Padding = new Avalonia.Thickness(8, 2), Name = "GSyncMonitorsCog" };
        SettingsLayout.Tip(cog, T("Dd.GSyncCogTip"));
        var list = new StackPanel { Spacing = 8, MinWidth = 320, Name = "GSyncMonitorsList" };
        var flyout = new Flyout { Content = list, Placement = PlacementMode.BottomEdgeAlignedLeft };
        FlyoutBase.SetAttachedFlyout(cog, flyout);
        var policies = new[] { VrrPolicy.Never, VrrPolicy.Automatic, VrrPolicy.Always };
        string Policy(VrrPolicy p) => T(p switch { VrrPolicy.Never => "Dd.VrrNever", VrrPolicy.Always => "Dd.VrrAlways", _ => "Dd.VrrAutomatic" });
        async Task Fill()
        {
            list.Children.Clear();
            list.Children.Add(SettingsLayout.Help(T("Dd.GSyncHelp")));
            var outputs = await presenter.ReadOutputsAsync();
            if (outputs is null) { list.Children.Add(SettingsLayout.Help(presenter.CanChangeDisplays ? T("Dd.MonitorsUnreadable") : T("Dd.MonitorsKdeOnly"))); return; }
            foreach (var o in outputs)
            {
                var combo = new ComboBox
                {
                    ItemsSource = policies.Select(Policy).ToList(), SelectedIndex = Array.IndexOf(policies, o.Vrr), MinWidth = 140,
                    IsEnabled = o.VrrCapable, Name = "GSync" + o.Name,
                };
                ToolTip.SetShowOnDisabled(combo, true);
                SettingsLayout.Tip(combo, o.VrrCapable ? T("Dd.VrrTip") : T("Dd.VrrUnsupported"));
                combo.SelectionChanged += async (_, _) =>
                {
                    if (combo.SelectedIndex < 0) return;
                    var policy = policies[combo.SelectedIndex];
                    // S3: by name, against a fresh read, one at a time (never the snapshot the flyout opened with)
                    var outcome = await Task.Run(() => presenter.SetVrrAsync(o.Name, policy));
                    if (outcome == MonitorChangeOutcome.Failed) show(TF("Dd.VrrFailed", o.Name));
                    else if (outcome == MonitorChangeOutcome.Changed) show(TF("Dd.VrrSet", o.Name, Policy(policy)));
                };
                list.Children.Add(SettingsLayout.Row(o.Name, combo));
            }
        }
        cog.Click += (_, _) =>
        {
            UiExceptionGuard.Forget(Fill(), "gsync-monitors");
            FlyoutBase.ShowAttachedFlyout(cog);
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(new TextBlock { Text = T("Dd.GSyncValue"), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(cog);
        return row;
    }

    /// <summary>Settings' background FPS limit, behind the ⚙ beside FPS Limit (upstream 2.9.6.8).</summary>
    internal sealed class BackgroundFpsRow
    {
        private readonly ComboBox _choice;
        private readonly List<(string Label, uint Value)> _items;

        public BackgroundFpsRow(LinuxAppSettings settings)
        {
            _items = [(T("Fps.Off"), 0u)];
            _items.AddRange(BackgroundFpsLimit.Presets.Select(p => ($"{p} FPS", p)));
            if (BackgroundFpsLimit.Valid(settings.GlobalBackgroundFpsLimit) is { } own && !BackgroundFpsLimit.Presets.Contains(own)) _items.Add(($"{own} FPS", own));
            _choice = new ComboBox { ItemsSource = _items.Select(i => i.Label).ToList(), MinWidth = 140, Name = "GlobalBackgroundFps" };
            SettingsLayout.Tip(_choice, T("Dd.BgTip"));
            Set(settings.GlobalBackgroundFpsLimit);
            _choice.SelectionChanged += (_, _) => Changed?.Invoke();
            var cog = new Button { Content = "⚙", Classes = { "rhi" }, Padding = new Avalonia.Thickness(8, 2), Name = "GlobalBackgroundFpsCog" };
            SettingsLayout.Tip(cog, T("Dd.BgCogTip"));
            var panel = new StackPanel { Spacing = 6, MinWidth = 300 };
            panel.Children.Add(new TextBlock { Text = T("Dd.BgTitle"), FontWeight = FontWeight.SemiBold });
            panel.Children.Add(_choice);
            panel.Children.Add(SettingsLayout.Help(T("Dd.BgHelp")));
            FlyoutBase.SetAttachedFlyout(cog, new Flyout { Content = panel, Placement = PlacementMode.BottomEdgeAlignedLeft });
            cog.Click += (_, _) => FlyoutBase.ShowAttachedFlyout(cog);
            Cog = cog;
        }

        /// <summary>The ⚙ that goes beside Settings' FPS Limit.</summary>
        public Button Cog { get; }

        /// <summary>The choice changed (in a flyout, outside the page: Settings saves it soon).</summary>
        public event Action? Changed;

        public uint Value => _choice.SelectedIndex is var i && i >= 0 && i < _items.Count ? _items[i].Value : 0;

        public void Set(uint fps) => _choice.SelectedIndex = Math.Max(0, _items.FindIndex(i => i.Value == fps));
    }
}
