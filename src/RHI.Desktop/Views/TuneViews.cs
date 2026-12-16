// TuneViews.cs -- #347 (upstream 2.9.6.10 MainWindow.Tune.cs dialogs, SettingsHandler.TunePresets.cs): the Tune button's menu,
// the plan preview (what Tune will do and what it skips and why), the summary, the Untune confirmation, Settings › Launch &
// presets › Tune presets, and the preset editor (a ⚙ on the shared layout, every choice saved at once).

using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using RHI.Core.Models;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Desktop.Tune;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Desktop.Views;

internal static class TuneDialogs
{
    private static string T(string key) => UiLocalizationService.Text(key);

    private static StackPanel Bullets(IEnumerable<string> lines, string name, bool dim = false)
    {
        var panel = new StackPanel { Spacing = 3, Name = name };
        foreach (var line in lines)
            panel.Children.Add(new TextBlock { Text = "• " + line, TextWrapping = TextWrapping.Wrap, FontSize = 13, Opacity = dim ? 0.7 : 1.0 });
        return panel;
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };

    /// <summary>
    /// The body of a list dialog: the intro, then each (heading, lines, dim) section. Its parts are named for tests
    /// (TuneChanges, TuneSkipped, TuneDone, TuneFailed).
    /// </summary>
    public static StackPanel Body(string intro, params (string Heading, IReadOnlyList<string> Lines, string Name, bool Dim)[] sections)
    {
        var body = new StackPanel { Spacing = 8, Name = "TuneDialogBody" };
        if (intro.Length > 0) body.Children.Add(new TextBlock { Text = intro, TextWrapping = TextWrapping.Wrap, Name = "TuneIntro" });
        foreach (var (heading, lines, name, dim) in sections)
        {
            if (lines.Count == 0) continue;
            body.Children.Add(Heading(heading));
            body.Children.Add(Bullets(lines, name, dim));
        }
        return body;
    }

    /// <summary>A window with <paramref name="body"/> scrolling under its title, and Cancel / <paramref name="accept"/> (or just OK).</summary>
    public static Window Window(string title, Control body, string? accept, out Button? acceptButton)
    {
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, ItemSpacing = 8, LineSpacing = 8, Margin = new Thickness(18, 0, 18, 18) };
        var dialog = new Window
        {
            Title = title, Width = 560, MinWidth = 300, SizeToContent = SizeToContent.Height, MaxHeight = 640, CanResize = true,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        acceptButton = null;
        if (accept is not null)
        {
            var cancel = SettingsLayout.Button(T("Win.Cancel"), name: "TuneCancel");
            cancel.IsCancel = true;
            cancel.Click += (_, _) => dialog.Close(false);
            var yes = SettingsLayout.Primary(accept, name: "TuneAccept");
            yes.Click += (_, _) => dialog.Close(true);
            buttons.Children.Add(cancel);
            buttons.Children.Add(yes);
            acceptButton = yes;
        }
        else
        {
            var ok = SettingsLayout.Primary(T("Tune.Ok"), name: "TuneOk");
            ok.IsDefault = true;
            ok.Click += (_, _) => dialog.Close(true);
            buttons.Children.Add(ok);
        }
        var grid = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        var scroll = new ScrollViewer
        {
            Content = new Border { Padding = new Thickness(18), Child = body },
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        grid.Children.Add(scroll);
        Grid.SetRow(buttons, 1);
        grid.Children.Add(buttons);
        dialog.Content = grid;
        return dialog;
    }

    /// <summary>The plan preview (upstream's ConfirmTunePlanAsync): Changes, then Skipped (dimmed) with why.</summary>
    public static Window Plan(string gameName, TunePreset preset, TunePlan plan)
        => Window(PlanTitle(gameName), PlanBody(gameName, preset, plan), T("Tune.Tune"), out _);

    public static string PlanTitle(string gameName) => UiLocalizationService.Format("Tune.PlanTitle", gameName);

    public static StackPanel PlanBody(string gameName, TunePreset preset, TunePlan plan)
        => Body(UiLocalizationService.Format("Tune.PlanIntro", preset.Name, gameName),
            (T("Tune.Changes"), plan.Running.Select(s => s.PlanLine).ToList(), "TuneChanges", false),
            (T("Tune.Skipped"), plan.Skipped.Select(s => s.SkipLine).ToList(), "TuneSkipped", true));

    public static Window Summary(string gameName, TuneOutcome outcome, IReadOnlyList<string> skipped, bool tuning)
        => Window(UiLocalizationService.Format(tuning ? "Tune.TunedTitle" : "Tune.UntunedTitle", gameName), SummaryBody(outcome, skipped, tuning), null, out _);

    /// <summary>What went in or back, what didn't and why; a line of its own when there was nothing (never an empty dialog).</summary>
    public static StackPanel SummaryBody(TuneOutcome outcome, IReadOnlyList<string> skipped, bool tuning)
    {
        var body = Body("",
            (tuning ? T("Tune.Done") : T("Tune.PutBackHeading"), outcome.Done, "TuneDone", false),
            (tuning ? T("Tune.DidntWork") : T("Tune.LeftAsItIs"), outcome.Failed, "TuneFailed", false),
            (T("Tune.Skipped"), [.. skipped, .. outcome.Skipped], "TuneSkipped", true));
        if (tuning && outcome.Done.Count == 0) body.Children.Add(new TextBlock { Text = T("Tune.NothingChanged"), TextWrapping = TextWrapping.Wrap });
        if (!tuning && outcome.Done.Count == 0 && outcome.Failed.Count == 0)
            body.Children.Add(new TextBlock { Text = T("Tune.NothingToPutBack"), TextWrapping = TextWrapping.Wrap });
        return body;
    }

    /// <summary>The Tuned button's confirmation (upstream's "Remove tuning?").</summary>
    public static Window Untune(string gameName, TunedGameState st)
    {
        var lines = TunePlanner.DescribeUndo(st);
        return Window(T("Tune.UntuneTitle"),
            Body(UiLocalizationService.Format("Tune.UntuneIntro", gameName, st.PresetName, st.TunedUtc.ToLocalTime().ToString("d MMM yyyy", UiLocalizationService.CultureFor(UiLocalizationService.CurrentLanguage))),
                (T("Tune.WillPutBack"), lines.Count > 0 ? lines : [T("Tune.NothingToPutBack")], "TuneUndo", false)),
            T("Tune.UntuneAccept"), out _);
    }

    public static Window Message(string title, string text) => Window(title, Body(text), null, out _);
}

public sealed partial class MainWindow
{
    /// <summary>The Tune / Tuned button beside the game's name (Classic+, Tabs, Spotlight).</summary>
    private void Tune_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { SelectedGame: { } game } vm || sender is not Control anchor) return;
        RunUiSafe(async () =>
        {
            if (vm.UntunePreviewFor(game) is { } st)
            {
                if (!await TuneDialogs.Untune(game.DisplayName(), st).ShowDialog<bool>(this)) return;
                // Review R2: the summary always shows (what went back, what stays and why, what is left for another Untune)
                if (await vm.UntuneWithGateAsync(game) is { } undone)
                    await TuneDialogs.Summary(game.DisplayName(), undone, [], tuning: false).ShowDialog<bool>(this);
                return;
            }
            var presets = vm.TunePresets.Visible;
            if (presets.Count == 1) { await TuneWithAsync(vm, game, presets[0]); return; }
            if (presets.Count == 0) return;
            // Several presets: a menu under the button, then Edit presets...
            var menu = new ContextMenu { Name = "TuneMenu" };
            foreach (var preset in presets)
            {
                var item = new MenuItem { Header = preset.Name, Name = "TuneMenu-" + preset.Id };
                item.Click += (_, _) => RunUiSafe(() => TuneWithAsync(vm, game, preset));
                menu.Items.Add(item);
            }
            menu.Items.Add(new Separator());
            var edit = new MenuItem { Header = UiLocalizationService.Text("Tune.EditPresets"), Name = "TuneMenuEdit" };
            edit.Click += (_, _) => OpenSettingsAt(SettingsSections.Launch);
            menu.Items.Add(edit);
            menu.Open(anchor);
        });
    }

    private async Task TuneWithAsync(MainWindowViewModel vm, DetectedGame game, TunePreset preset)
    {
        var plan = await vm.PlanSelectedTuneAsync(game, preset);
        if (plan.Blocker is not null)
        {
            await TuneDialogs.Message(UiLocalizationService.Format("Tune.CantTune", game.DisplayName()), plan.Blocker).ShowDialog<bool>(this);
            return;
        }
        if (!plan.Running.Any())
        {
            await TuneDialogs.Message(UiLocalizationService.Format("Tune.AlreadyTunedTitle", game.DisplayName()),
                UiLocalizationService.Format("Tune.NothingToDo", preset.Name) + "\n\n" + string.Join("\n", plan.Skipped.Select(s => s.SkipLine))).ShowDialog<bool>(this);
            return;
        }
        if (!await TuneDialogs.Plan(game.DisplayName(), preset, plan).ShowDialog<bool>(this)) return;
        if (await vm.TuneWithGateAsync(game, preset, plan) is not { } outcome) return;
        await TuneDialogs.Summary(game.DisplayName(), outcome, plan.Skipped.Select(s => s.SkipLine).ToList(), tuning: true).ShowDialog<bool>(this);
    }
}

/// <summary>Settings › Launch &amp; presets › Tune presets (after Display modes): Show on game pages, the presets, Add preset.</summary>
internal sealed class TunePresetsSettingsCard
{
    private static string T(string key) => UiLocalizationService.Text(key);
    private static string TF(string key, params object?[] args) => UiLocalizationService.Format(key, args);

    private readonly MainWindowViewModel _vm;
    private readonly Func<Window?> _owner;
    private readonly StackPanel _body = new() { Spacing = 10, Name = "TunePresetsBody" };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, IsVisible = false, Name = "TunePresetsStatus", Classes = { "cogStatus" } };
    private bool _busy;

    public TunePresetsSettingsCard(MainWindowViewModel vm, Func<Window?> owner)
    {
        _vm = vm;
        _owner = owner;
        Control = SettingsLayout.Card(T("Tune.CardTitle"), T("Tune.CardShort"), T("Tune.CardMore"), [_body, _status]);
        Control.Name = "TunePresetsCard";
        Action rebuild = () => Avalonia.Threading.Dispatcher.UIThread.Post(Rebuild);
        Control.AttachedToVisualTree += (_, _) => { vm.TunePresetsChanged -= rebuild; vm.TunePresetsChanged += rebuild; };
        Control.DetachedFromVisualTree += (_, _) => vm.TunePresetsChanged -= rebuild;
        Rebuild();
    }

    public Border Control { get; }

    public void Rebuild()
    {
        _body.Children.Clear();
        var store = _vm.TunePresets;
        var presets = store.Presets;
        _body.Children.Add(SettingsLayout.Row(T("Tune.ShowOnPages"), SettingsLayout.OnOff(() => _vm.TunePresetsOn,
            v => Saved(_vm.SetTunePresetsEnabled(v)), null, null, "TunePresetsEnabled"), T("Tune.ShowOnPagesHelp"), T("Tune.ShowOnPagesTip")));
        _body.Children.Add(SettingsLayout.SubHeading(T("Tune.Presets")));
        for (var i = 0; i < presets.Count; i++)
        {
            var p = presets[i];
            var id = p.Id;
            var name = p.Name;
            var tuned = store.CountTunedWith(id);
            var label = TF(p.StepCount == 1 ? "Tune.RowOneStep" : "Tune.RowSteps", name, p.StepCount);
            if (p.StepCount == 0) label = TF("Tune.RowNothing", name);
            if (p.Hidden) label += "  " + T("Tune.RowHidden");
            if (tuned > 0) label += "  · " + TF(tuned == 1 ? "Tune.RowOneGame" : "Tune.RowGames", tuned);
            var edit = Action(SettingsLayout.Button(T("Tune.Edit"), TF("Tune.EditTip", name), "TuneEdit-" + id), () => EditAsync(id));
            var actions = new List<RowAction>
            {
                new(T("Tune.Rename"), TF("Tune.RenameTip", name), () => Run(async () =>
                {
                    if (_owner() is not { } owner) return;
                    if (await PromptNameAsync(owner, T("Tune.RenameTitle"), TF("Tune.RenamePrompt", name), T("Tune.Rename"), name, id) is { } newName
                        && Saved(_vm.RenameTunePreset(id, newName))) Status(TF("Tune.Renamed", name, newName), false);
                }), Name: "TuneRename-" + id),
                new(T("Tune.MoveUp"), T("Tune.MoveUpTip"), () => Run(() => { Saved(_vm.MoveTunePreset(id, -1)); return Task.CompletedTask; }), Enabled: i > 0, Name: "TuneUp-" + id),
                new(T("Tune.MoveDown"), T("Tune.MoveDownTip"), () => Run(() => { Saved(_vm.MoveTunePreset(id, 1)); return Task.CompletedTask; }),
                    Enabled: i < presets.Count - 1, Name: "TuneDown-" + id),
                new(p.Hidden ? T("Tune.Show") : T("Tune.Hide"), p.Hidden ? TF("Tune.ShowTip", name) : TF("Tune.HideTip", name),
                    () => Run(() => { Saved(_vm.SetTunePresetHidden(id, !p.Hidden)); return Task.CompletedTask; }), Name: "TuneHide-" + id),
            };
            if (TunePresetStore.IsBuiltIn(id))
                actions.Add(new(T("Tune.Reset"), TF("Tune.ResetTip", name), () => Run(async () =>
                {
                    if (!await SettingsLayout.ConfirmAsync(_owner(), T("Tune.ResetTitle"), TF("Tune.ResetConfirm", name), T("Tune.Reset"))) return;
                    if (Saved(_vm.ResetBuiltInTunePreset())) Status(TF("Tune.ResetDone", name), false);
                }), Danger: true, Name: "TuneReset-" + id));
            else
                actions.Add(new(T("Tune.Delete"), TF("Tune.DeleteTip", name), () => Run(async () =>
                {
                    var note = tuned > 0 ? " " + TF(tuned == 1 ? "Tune.DeleteNoteOne" : "Tune.DeleteNote", tuned) : "";
                    if (!await SettingsLayout.ConfirmAsync(_owner(), T("Tune.DeleteTitle"), TF("Tune.DeleteConfirm", name) + note, T("Tune.Delete"))) return;
                    if (Saved(_vm.DeleteTunePreset(id))) Status(TF("Tune.Deleted", name), false);
                }), Danger: true, Name: "TuneDelete-" + id));
            var row = SettingsLayout.Row(label, SettingsLayout.Buttons(edit, SettingsLayout.RowMenu(name, actions, "TuneMenu-" + id)));
            ToolTip.SetTip(row, Summary(p));
            _body.Children.Add(row);
        }
        var add = Action(SettingsLayout.Primary(T("Tune.Add"), TF("Tune.AddTip", TunePresetStore.MaxPresets), "TuneAdd"), async () =>
        {
            if (_owner() is not { } owner) return;
            if (await PromptNameAsync(owner, T("Tune.AddTitle"), T("Tune.AddPrompt"), T("Tune.AddAccept"), "", null) is not { } newName) return;
            if (_vm.AddTunePreset(newName, null, out var problem) is not { } newId) { Status(problem ?? "", true); return; }
            Status(TF("Tune.Added", newName), false);
            await EditAsync(newId);
        });
        add.IsEnabled = presets.Count < TunePresetStore.MaxPresets;
        _body.Children.Add(SettingsLayout.Block(SettingsLayout.Buttons(add)));
    }

    private async Task EditAsync(string id)
    {
        if (_owner() is not { } owner || TunePresetEditor.Build(_vm, id) is not { } cog) return;
        await cog.Build(height: 720).ShowDialog(owner);
        Rebuild();
    }

    /// <summary>What a preset does, one line per step (the row's tooltip).</summary>
    internal static string Summary(TunePreset p)
    {
        var lines = new List<string>();
        if (p.ReShade) lines.Add(TF("Tune.InstallLine", "ReShade"));
        if (p.HdrMod.Length > 0) lines.Add(TF("Tune.InstallLine", p.HdrMod == TuneHdrMod.RenoDxElseLuma ? T("Tune.RenoDxElseLuma") : p.HdrMod));
        if (p.FrameLimiter.Length > 0) lines.Add(TF("Tune.InstallLine", TuneComponentIds.Label(p.FrameLimiter)));
        if (p.DofFix) lines.Add(TF("Tune.InstallLine", "DOF Fix"));
        if (p.OptiScaler) lines.Add(TF("Tune.InstallLine", "OptiScaler") + (p.OsDllName.Length > 0 ? " (" + TF("Tune.AsName", p.OsDllName) + ")" : ""));
        foreach (var (id, opt) in p.Extras)
            lines.Add(TF("Tune.InstallLine", TuneComponentIds.Label(TuneComponentIds.ExtraPrefix + id)) + (opt.Length > 0 ? $" ({opt})" : ""));
        if (p.NrMethod.Length > 0) lines.Add(Language.L("Neural Rendering") + ": " + (p.NrMethod == TuneNr.Auto ? T("Tune.NrAuto") : TuneNrMethods.Label(p.NrMethod)));
        foreach (var slot in TuneDllSlots.All)
            if (TuneDllSlots.Want(p, slot) is { Length: > 0 } v) lines.Add($"{TuneDllSlots.Label(slot)}: {DllLabel(v)}");
        foreach (var (key, value) in TunePlanner.OrderedNvidia(p))
            lines.Add(TuneItems.Get(key) is { } item ? $"{TuneItems.PlanLabel(item)}: {item.Format(value)}" : $"{key}: {value}");
        return lines.Count == 0 ? T("Tune.DoesNothing") : string.Join("\n", lines);
    }

    internal static string DllLabel(string v) => v switch
    {
        "" => T("Tune.Leave"),
        TuneDll.Newest => T("Tune.Newest"),
        TuneDll.Custom => T("Tune.Custom"),
        TuneDll.DriverOverride => Language.L("NVIDIA Override"),
        _ => v,
    };

    private bool Saved(string? refused)
    {
        if (refused is null) return true;
        Status(refused, true);
        return false;
    }

    private async Task<string?> PromptNameAsync(Window owner, string title, string prompt, string accept, string initial, string? renamingId)
    {
        var box = new TextBox { Text = initial, MaxLength = TunePresetStore.MaxNameLength, PlaceholderText = T("Tune.NamePlaceholder"), Name = "TunePresetName" };
        var error = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Classes = { "cogStatus", "error" }, IsVisible = false };
        var ok = SettingsLayout.Primary(accept, name: "TunePresetNameAccept");
        ok.IsDefault = true;
        var cancel = SettingsLayout.Button(T("Win.Cancel"), name: "TunePresetNameCancel");
        cancel.IsCancel = true;
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, ItemSpacing = 8, LineSpacing = 8 };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(box);
        panel.Children.Add(error);
        panel.Children.Add(buttons);
        var dialog = new Window
        {
            Title = title, Width = 420, MinWidth = 280, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel,
        };
        void Check(bool showEmpty)
        {
            var problem = _vm.TunePresets.ValidateName(box.Text, renamingId);
            ok.IsEnabled = problem is null;
            error.Text = problem ?? "";
            error.IsVisible = problem is not null && (showEmpty || !string.IsNullOrWhiteSpace(box.Text));
        }
        box.TextChanged += (_, _) => Check(false);
        ok.Click += (_, _) => { if (_vm.TunePresets.ValidateName(box.Text, renamingId) is null) dialog.Close(true); else Check(true); };
        cancel.Click += (_, _) => dialog.Close(false);
        dialog.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        Check(false);
        return await dialog.ShowDialog<bool>(owner) ? box.Text!.Trim() : null;
    }

    private Button Action(Button button, Func<Task> click)
    {
        button.Click += (_, _) => Run(click);
        return button;
    }

    private void Run(Func<Task> click) => UiExceptionGuard.Forget(RunAsync(click), "tune-presets");

    /// <summary>The ⋯ menu's actions, as the menu runs them (tests).</summary>
    internal async Task RunAsync(Func<Task> click)
    {
        if (_busy) return;
        _busy = true;
        try { await click(); }
        finally { _busy = false; }
    }

    private void Status(string text, bool error)
    {
        _status.Text = text;
        _status.Classes.Set("error", error);
        _status.Classes.Set("success", !error);
        _status.IsVisible = text.Length > 0;
    }
}

/// <summary>
/// A preset's ⚙ (upstream ShowTunePresetEditorAsync): "Leave" = Tune doesn't touch it; every choice saves at once; two per
/// row. The lists are the Linux ones: the driver settings without a Wine/Proton equivalent aren't offered (a note says so).
/// </summary>
internal static class TunePresetEditor
{
    private static string T(string key) => UiLocalizationService.Text(key);
    private static string TF(string key, params object?[] args) => UiLocalizationService.Format(key, args);

    public static CogDialog? Build(MainWindowViewModel vm, string id)
    {
        if (vm.TunePresets.Get(id) is not { } preset) return null;
        var cog = new CogDialog(TF("Tune.EditorTitle", preset.Name));
        cog.AddIntro(T("Tune.EditorIntro"));
        bool Save()
        {
            if (vm.UpdateTunePreset(preset) is { } refused) { cog.SetError(refused); return false; }
            cog.ClearStatus();
            return true;
        }
        CogCell Choice(string label, string help, IReadOnlyList<string> labels, int index, Action<int> set, string name)
            => cog.CompactCombo(label, help, labels, Math.Max(0, index), i => { set(i); return Task.FromResult(Save()); }, name: name);
        string[] leaveInstall = [T("Tune.Leave"), T("Tune.InstallWord")];

        // ── Components ──
        cog.AddSection(T("Tune.SectionComponents"));
        string[] hdrValues = [TuneHdrMod.None, TuneHdrMod.RenoDx, TuneHdrMod.Luma, TuneHdrMod.RenoDxElseLuma];
        string[] limValues = [TuneLimiter.None, TuneLimiter.ReLimiter, TuneLimiter.DisplayCommander];
        cog.AddCompactGrid(
            Choice("ReShade", T("Tune.ReShadeHelp"), leaveInstall, preset.ReShade ? 1 : 0, i => preset.ReShade = i == 1, "TuneReShade"),
            Choice(T("Tune.HdrMod"), T("Tune.HdrModHelp"), [T("Tune.None"), "RenoDX", "Luma", T("Tune.RenoDxElseLuma")],
                Array.IndexOf(hdrValues, preset.HdrMod), i => preset.HdrMod = hdrValues[i], "TuneHdrMod"),
            Choice(T("Tune.Limiter"), T("Tune.LimiterHelp"), [T("Tune.None"), "ReLimiter", "Display Commander"],
                Array.IndexOf(limValues, preset.FrameLimiter), i => preset.FrameLimiter = limValues[i], "TuneLimiter"),
            Choice("DOF Fix", T("Tune.DofHelp"), leaveInstall, preset.DofFix ? 1 : 0, i => preset.DofFix = i == 1, "TuneDofFix"));

        // ── OptiScaler ──
        cog.AddSection("OptiScaler");
        var osNames = new List<string> { "" };
        osNames.AddRange(OptiScalerDeploymentService.ProxyNames);
        if (preset.OsDllName.Length > 0 && !osNames.Contains(preset.OsDllName, StringComparer.OrdinalIgnoreCase)) osNames.Add(preset.OsDllName);
        cog.AddCompactGrid(
            Choice("OptiScaler", T("Tune.OsHelp"), leaveInstall, preset.OptiScaler ? 1 : 0, i => preset.OptiScaler = i == 1, "TuneOptiScaler"),
            Choice(T("Tune.DllName"), T("Tune.OsNameHelp"), osNames.Select(n => n.Length == 0 ? T("Tune.Default") : n).ToList(),
                osNames.FindIndex(n => n.Equals(preset.OsDllName, StringComparison.OrdinalIgnoreCase)), i => preset.OsDllName = osNames[i], "TuneOsName"));

        // ── More Extras ── (the ones RHI Linux has; the others are named in the note)
        cog.AddSection(T("Tune.SectionExtras"));
        var cells = new List<CogCell?>();
        var notHere = new List<string>();
        foreach (var extraId in TuneComponentIds.ExtraOrder)
        {
            var target = TuneComponentIds.ExtraTarget(extraId);
            if (target?.Managed is null) { if (target is not null) notHere.Add(target.Label); continue; }
            var xid = extraId;
            preset.Extras.TryGetValue(xid, out var current);
            var names = vm.TuneExtraNames(null, xid);
            var options = new List<string> { "" };
            if (names is not null) options.AddRange(names);
            if (!string.IsNullOrEmpty(current) && !options.Contains(current, StringComparer.OrdinalIgnoreCase)) options.Add(current);
            ComboBox? optionCombo = null;
            cells.Add(cog.CompactCombo(target.Label, TF("Tune.ExtraHelp", target.Label), leaveInstall, preset.Extras.ContainsKey(xid) ? 1 : 0, i =>
            {
                if (i == 1) preset.Extras[xid] = options[Math.Max(0, optionCombo?.SelectedIndex ?? 0)];
                else preset.Extras.Remove(xid);
                if (optionCombo is not null) optionCombo.IsEnabled = i == 1;
                return Task.FromResult(Save());
            }, name: "TuneExtra-" + xid));
            if (names is null) { cells.Add(null); continue; }
            var cell = cog.CompactCombo(T("Tune.DllName"), T("Tune.ExtraNameHelp"), options.Select(o => o.Length == 0 ? T("Tune.Default") : o).ToList(),
                Math.Max(0, options.FindIndex(o => o.Equals(current ?? "", StringComparison.OrdinalIgnoreCase))), i =>
                {
                    if (!preset.Extras.ContainsKey(xid)) return Task.FromResult(true);
                    preset.Extras[xid] = options[i];
                    return Task.FromResult(Save());
                }, isEnabled: preset.Extras.ContainsKey(xid), name: "TuneExtraName-" + xid);
            optionCombo = cell.Setting as ComboBox;
            cells.Add(cell);
        }
        cog.AddCompactGrid([.. cells]);
        if (notHere.Count > 0) cog.AddNote(TF("Tune.ExtrasNotHere", string.Join(", ", notHere)));

        // ── Neural Rendering ──
        cog.AddSection(Language.L("Neural Rendering"));
        var methods = new List<string> { TuneNr.None, TuneNr.Auto };
        methods.AddRange(TuneNrMethods.All);
        if (preset.NrMethod.Length > 0 && !methods.Contains(preset.NrMethod, StringComparer.OrdinalIgnoreCase)) methods.Add(preset.NrMethod); // a retired method stays shown
        cog.AddCompactGrid(
            Choice(T("Tune.Method"), T("Tune.MethodHelp"), methods.Select(m => m == TuneNr.None ? T("Tune.Leave") : m == TuneNr.Auto ? T("Tune.NrAuto") : TuneNrMethods.Label(m)).ToList(),
                methods.FindIndex(m => m.Equals(preset.NrMethod, StringComparison.OrdinalIgnoreCase)), i =>
                {
                    if (preset.NrMethod != methods[i]) preset.NrAddonVersion = "";
                    preset.NrMethod = methods[i];
                }, "TuneNrMethod"),
            null);
        cog.AddNote(T("Tune.NrNote"));

        // ── DLSS and Streamline files ──
        cog.AddSection(T("Tune.SectionDlls"));
        CogCell Dll(string label, string help, string slot, bool driverOverride)
        {
            var values = new List<string> { TuneDll.Leave, TuneDll.Newest };
            if (driverOverride) values.Add(TuneDll.DriverOverride);
            values.AddRange(vm.TuneDllVersions(slot));
            var current = TuneDllSlots.Want(preset, slot);
            if (current.Length > 0 && !values.Contains(current, StringComparer.OrdinalIgnoreCase)) values.Add(current); // a version no longer listed, or Custom
            return Choice(label, help, values.Select(TunePresetsSettingsCard.DllLabel).ToList(), values.FindIndex(v => v.Equals(current, StringComparison.OrdinalIgnoreCase)), i =>
            {
                switch (slot)
                {
                    case TuneDllSlots.Sr: preset.DlssSr = values[i]; break;
                    case TuneDllSlots.Rr: preset.DlssRr = values[i]; break;
                    case TuneDllSlots.Fg: preset.DlssFg = values[i]; break;
                    default: preset.Streamline = values[i]; break;
                }
            }, "TuneDll-" + slot);
        }
        cog.AddCompactGrid(
            Dll(T("Tune.Sr"), T("Tune.SrHelp"), TuneDllSlots.Sr, true),
            Dll(T("Tune.Rr"), T("Tune.RrHelp"), TuneDllSlots.Rr, true),
            Dll(T("Tune.Fg"), T("Tune.FgHelp"), TuneDllSlots.Fg, true),
            Dll("Streamline", T("Tune.SlHelp"), TuneDllSlots.Sl, false));
        cog.AddNote(T("Tune.DllNote"));

        // ── NVIDIA settings (the game's launch settings on Linux) ──
        foreach (var group in new[] { TuneItemGroup.DlssPresets, TuneItemGroup.DlssScale, TuneItemGroup.Mfg, TuneItemGroup.Driver })
        {
            cog.AddSection(TuneItems.GroupLabel(group));
            var items = new List<CogCell?>();
            foreach (var item in TuneItems.All.Where(i => i.Group == group))
            {
                var key = item.Key;
                var choices = item.Choices();
                var values = new List<string?> { null };
                var labels = new List<string> { T("Tune.Leave") };
                foreach (var (l, v) in choices) { labels.Add(l); values.Add(v); }
                preset.Nvidia.TryGetValue(key, out var cur);
                if (cur is not null && !values.Contains(cur)) { labels.Add(item.Format(cur)); values.Add(cur); }
                items.Add(Choice(item.Label(), item.Help(), labels, values.IndexOf(cur), i =>
                {
                    if (values[i] is { } v) preset.Nvidia[key] = v;
                    else preset.Nvidia.Remove(key);
                }, "TuneItem-" + key));
            }
            if (items.Count % 2 == 1) items.Add(null);
            cog.AddCompactGrid([.. items]);
            if (group == TuneItemGroup.Driver) cog.AddNote(T("Tune.DriverNote"));
        }
        return cog;
    }
}
