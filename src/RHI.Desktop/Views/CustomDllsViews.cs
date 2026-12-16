using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Desktop.Views;

/// <summary>
/// #348 (upstream 2.9.6.3 DetailPanelBuilder.Extras.CustomDlls.cs): the Extras row "Custom DLLs", last in Extras. Info opens the
/// custom DLL folder; Install / Manage opens the picker (a tick and an "Install as" name per DLL of the game's bitness; Apply
/// installs, removes and renames to match); the ⚙ shows each DLL's state with Remove and Open folder; ✕ removes them all.
/// </summary>
public sealed class CustomDllsRow : ContentControl
{
    private static string T(string key) => UiLocalizationService.Text(key);
    private static string TF(string key, params object?[] args) => UiLocalizationService.Format(key, args);

    private readonly TextBlock _status = new() { Classes = { "installedText" }, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Name = "CustomDllsStatus" };
    private readonly TextBlock _blocked = new() { Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, Name = "CustomDllsBlocked" };
    private readonly Button _info = new() { Name = "CustomDllsInfo", Classes = { "rhi" }, Padding = new Thickness(10, 6) };
    private readonly Button _install = new() { Name = "CustomDllsInstall", Classes = { "rhi" }, Padding = new Thickness(12, 6) };
    private readonly Button _gear = new() { Name = "CustomDllsSettings", Classes = { "rhi" }, Content = "⚙", Padding = new Thickness(10, 6) };
    private readonly Button _remove = new() { Name = "CustomDllsRemove", Classes = { "rhi", "remove" }, Content = "✕", Padding = new Thickness(10, 6) };
    private MainWindowViewModel? _vm;

    public CustomDllsRow()
    {
        IsVisible = false;
        _info.Content = T("Cdll.Info");
        var name = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        name.Children.Add(new TextBlock { Text = T("Cdll.Title"), FontWeight = FontWeight.SemiBold });
        name.Children.Add(new TextBlock { Text = T("Cdll.Subtitle"), Classes = { "muted" }, FontSize = 10 });
        ToolTip.SetTip(name, T("Cdll.Tip"));
        ToolTip.SetTip(_info, T("Cdll.InfoTip"));
        ToolTip.SetTip(_gear, T("Cdll.SettingsTitle"));
        ToolTip.SetTip(_remove, T("Cdll.RemoveAllTip"));
        var buttons = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
        foreach (var control in new Control[] { _info, _install, _gear, _remove }) buttons.Children.Add(control);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*,Auto"), ColumnSpacing = 10 };
        grid.Children.Add(name);
        grid.Children.Add(_status);
        Grid.SetColumn(_status, 1);
        grid.Children.Add(buttons);
        Grid.SetColumn(buttons, 2);
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new Border { Height = 1, Classes = { "dividerStrong" }, Margin = new Thickness(0, 4) });
        panel.Children.Add(grid);
        panel.Children.Add(_blocked);
        Content = panel;

        _info.Click += (_, _) => Run(() => { OpenFolder(); return Task.CompletedTask; });
        _install.Click += (_, _) => Run(async () =>
        {
            if (_vm?.SelectedGame is not { } game || TopLevel.GetTopLevel(this) is not Window owner) return;
            var picker = CustomDllDialogs.Picker(_vm, game);
            if (await picker.Window.ShowDialog<bool>(owner)) await _vm.ApplyCustomDllsAsync(game, picker.Choices());
        });
        _gear.Click += (_, _) => Run(async () =>
        {
            if (_vm?.SelectedGame is not { } game || TopLevel.GetTopLevel(this) is not Window owner) return;
            var states = await Task.Run(() => _vm.CustomDlls.States(game));
            await CustomDllDialogs.Settings(_vm, game, states, OpenFolder).Build(height: 520).ShowDialog(owner);
        });
        _remove.Click += (_, _) => Run(async () =>
        {
            if (_vm?.SelectedGame is not { } game) return;
            var installed = _vm.CustomDlls.Installed(game);
            if (installed.Count == 0) return;
            if (!await SettingsLayout.ConfirmAsync(TopLevel.GetTopLevel(this) as Window, T("Cdll.RemoveAllTitle"),
                    TF("Cdll.RemoveAllConfirm", installed.Count, game.DisplayName()), T("Cdll.Remove"))) return;
            await _vm.ApplyCustomDllsAsync(game, installed.Select(i => new CustomDllChoice(i.Source, false, "")).ToList());
        });
    }

    private void OpenFolder()
    {
        if (_vm is null) return;
        var folder = _vm.CustomDlls.EnsureFolder();
        if (!MainWindow.TryOpenFolder(folder, out var error)) _vm.StatusText = ErrorLineText.FolderNotOpened(error);
    }

    private void Run(Func<Task> action) => UiExceptionGuard.Forget(action(), "custom-dlls");

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) { _vm.PropertyChanged -= OnVmChanged; _vm.CustomDllsChanged -= Sync; }
        _vm = DataContext as MainWindowViewModel ?? (DataContext as PanelViewModel)?.Shell;
        if (_vm is not null) { _vm.PropertyChanged += OnVmChanged; _vm.CustomDllsChanged += Sync; }
        Sync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_vm is not null) { _vm.PropertyChanged -= OnVmChanged; _vm.CustomDllsChanged -= Sync; }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmChanged;
            _vm.PropertyChanged += OnVmChanged;
            _vm.CustomDllsChanged -= Sync;
            _vm.CustomDllsChanged += Sync;
        }
        Sync();
    }

    private void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.SelectedGame) or nameof(MainWindowViewModel.IsBusy)) Sync();
    }

    private void Sync()
    {
        var game = _vm?.SelectedGame;
        IsVisible = game is not null && _vm!.ShowCustomDllsRow(game);
        if (!IsVisible || game is null) return;
        var installed = _vm!.CustomDlls.Installed(game);
        var blocked = _vm.CustomDllBlocked(game);
        _status.Text = installed.Count == 0 ? T("Cdll.Ready") : TF("Cdll.InstalledCount", installed.Count);
        ToolTip.SetTip(_status, installed.Count == 0 ? null : string.Join("\n", installed.Select(i => TF("Cdll.AsLine", i.Source, i.InstalledAs))));
        _install.Content = installed.Count == 0 ? T("Vm.Install") : T("Cdll.Manage");
        ToolTip.SetTip(_install, installed.Count == 0 ? T("Cdll.InstallTip") : T("Cdll.ManageTip"));
        _blocked.Text = blocked ?? "";
        _blocked.IsVisible = blocked is not null;
        var canAct = blocked is null && !_vm.IsBusy;
        _install.IsEnabled = canAct;
        _gear.IsEnabled = !_vm.IsBusy;
        _remove.IsVisible = installed.Count > 0;
        _remove.IsEnabled = !_vm.IsBusy;
    }
}

internal static class CustomDllDialogs
{
    private static string T(string key) => UiLocalizationService.Text(key);
    private static string TF(string key, params object?[] args) => UiLocalizationService.Format(key, args);

    public sealed record PickerParts(Window Window, StackPanel List, Func<IReadOnlyList<CustomDllChoice>> Choices);

    /// <summary>The picker: every DLL in the folder of the game's bitness, ticked when it is in the game, with its "Install as" name.</summary>
    public static PickerParts Picker(MainWindowViewModel vm, DetectedGame game)
    {
        var service = vm.CustomDlls;
        var game32 = GameArchitecture.Of(game) == PeArchitecture.X86;
        var sources = service.ListSources();
        var installed = service.Installed(game);
        var free = service.FreeNames(game);
        var list = new StackPanel { Spacing = 8, Name = "CustomDllsList" };
        var rows = new List<(string Source, CheckBox Tick, ComboBox Name)>();
        foreach (var source in sources)
        {
            var current = installed.FirstOrDefault(i => i.Source.Equals(source.FileName, StringComparison.OrdinalIgnoreCase));
            var usable = source.Usable && source.Is64Bit != game32;
            var names = free.Concat(current is null ? [] : [current.InstalledAs])
                .Where(n => current is not null && n.Equals(current.InstalledAs, StringComparison.OrdinalIgnoreCase)
                            || !installed.Any(i => i.InstalledAs.Equals(n, StringComparison.OrdinalIgnoreCase)))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var tick = new CheckBox { Content = source.Label, IsChecked = current is not null, IsEnabled = usable || current is not null, Name = "CustomDllTick-" + source.FileName };
            var combo = new ComboBox { ItemsSource = names, MinWidth = 160, Name = "CustomDllAs-" + source.FileName };
            combo.SelectedItem = current?.InstalledAs ?? names.FirstOrDefault(n => n.Equals(source.FileName, StringComparison.OrdinalIgnoreCase)) ?? names.FirstOrDefault();
            combo.IsEnabled = tick.IsChecked == true;
            tick.IsCheckedChanged += (_, _) => combo.IsEnabled = tick.IsChecked == true;
            Avalonia.Automation.AutomationProperties.SetName(combo, TF("Cdll.InstallAsFor", source.FileName));
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
            row.Children.Add(tick);
            var asPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            asPanel.Children.Add(new TextBlock { Text = T("Cdll.InstallAs"), VerticalAlignment = VerticalAlignment.Center, Classes = { "muted" } });
            asPanel.Children.Add(combo);
            Grid.SetColumn(asPanel, 1);
            row.Children.Add(asPanel);
            list.Children.Add(row);
            if (!usable)
                list.Children.Add(new TextBlock
                {
                    Text = source.Problem is { } p ? TF("Cdll.Unusable", p) : TF("Cdll.WrongBitness", source.Is64Bit ? 64 : 32), Classes = { "muted" }, FontSize = 11,
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(28, 0, 0, 0),
                });
            rows.Add((source.FileName, tick, combo));
        }
        // An installed DLL whose file left the folder can still be taken out
        foreach (var gone in installed.Where(i => !sources.Any(s => s.FileName.Equals(i.Source, StringComparison.OrdinalIgnoreCase))))
        {
            var tick = new CheckBox { Content = TF("Cdll.SourceGone", gone.Source, gone.InstalledAs), IsChecked = true, Name = "CustomDllTick-" + gone.Source };
            list.Children.Add(tick);
            rows.Add((gone.Source, tick, new ComboBox { ItemsSource = new[] { gone.InstalledAs }, SelectedIndex = 0 }));
        }
        var intro = new TextBlock { Text = sources.Count == 0 ? TF("Cdll.FolderEmpty", service.FolderPath) : T("Cdll.PickerIntro"), TextWrapping = TextWrapping.Wrap };
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(intro);
        body.Children.Add(list);
        var window = TuneDialogs.Window(TF("Cdll.PickerTitle", game.DisplayName()), body, T("Cdll.Apply"), out var apply);
        if (apply is not null) apply.IsEnabled = rows.Count > 0;
        return new PickerParts(window, list, () => rows.Select(r => new CustomDllChoice(r.Source, r.Tick.IsChecked == true, r.Name.SelectedItem as string ?? "")).ToList());
    }

    /// <summary>The row's ⚙: each DLL's state with Remove, and Open folder.</summary>
    public static CogDialog Settings(MainWindowViewModel vm, DetectedGame game, IReadOnlyList<(CustomDllInstall Install, CustomDllState State)> states, Action openFolder)
    {
        var cog = new CogDialog(T("Cdll.Title"), game.DisplayName());
        cog.AddSection(T("Cdll.ThisGame"));
        if (states.Count == 0) cog.AddEmpty(T("Cdll.NoneInstalled"));
        foreach (var (install, state) in states)
        {
            var source = install.Source;
            var remove = cog.MakeButton(T("Cdll.Remove"), CogButtonKind.Danger, async () =>
            {
                var line = await vm.RemoveCustomDllAsync(game, source);
                cog.SetStatus(line);
            }, name: "CustomDllRemove-" + source);
            cog.AddRow(TF("Cdll.AsLine", source, install.InstalledAs), remove, StateText(state));
        }
        cog.AddSection(T("Cdll.Folder"));
        cog.AddNote(vm.CustomDlls.FolderPath);
        cog.AddButtons(cog.MakeButton(T("Cdll.OpenFolder"), CogButtonKind.Secondary, openFolder, name: "CustomDllOpenFolder"));
        cog.AddNote(T("Cdll.UpdateNote"));
        return cog;
    }

    public static string StateText(CustomDllState state) => state switch
    {
        CustomDllState.UpToDate => T("Cdll.StateUpToDate"),
        CustomDllState.UpdatePending => T("Cdll.StatePending"),
        CustomDllState.SourceMissing => T("Cdll.StateSourceMissing"),
        CustomDllState.ChangedOutsideRhi => T("Cdll.StateChanged"),
        _ => T("Cdll.StateMissing"),
    };
}
