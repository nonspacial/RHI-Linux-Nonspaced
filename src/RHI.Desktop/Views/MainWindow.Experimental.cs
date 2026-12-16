using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Desktop.Views;

/// <summary>w15/experimental (#367): URTI's and CRCGI's ⚙ (upstream DetailPanelBuilder.Experimental.Urti / CrcgiSettings).</summary>
public sealed partial class MainWindow
{
    /// <summary>URTI's or CRCGI's ⚙, by the row's component (one handler, round 1 review C7).</summary>
    private void ExperimentalSettings_Click(object? sender, RoutedEventArgs e) => RunUiSafe(async () =>
    {
        if (sender is not Button { DataContext: ComponentRowViewModel { HasExperimentalSettings: true } row } || DataContext is not MainWindowViewModel vm) return;
        var presenter = new ExperimentalPresenter(vm.ManagedForFgSettings);
        var cog = row.Kind == RHI.Core.Models.ManagedComponentKind.Urti ? ExperimentalSettingsDialogs.Urti(vm, presenter) : ExperimentalSettingsDialogs.Crcgi(vm, presenter);
        await ShowFittedDialogAsync(cog.Build(height: 640));
    });
}

internal static class ExperimentalSettingsDialogs
{
    private static string T(string key) => UiLocalizationService.Text(key);

    public static CogDialog Urti(MainWindowViewModel vm, ExperimentalPresenter presenter)
    {
        var game = vm.SelectedGame;
        var cog = new CogDialog(UrtiDeploymentService.Name, game?.Name);
        cog.AddIntro(T("Urti.Intro"));
        cog.AddWarning(T("Urti.SinglePlayer"));
        if (game is not null && presenter.Urti?.GetRecord(game) is not null && vm.ManagedForFgSettings.IsManaged(game, RHI.Core.Models.ManagedComponentKind.Hsf))
            cog.AddWarning(T("Urti.HsfClash"));
        cog.AddNote(T("Urti.OnlyTested"));
        cog.AddSection(T("Urti.UsingIt"));
        cog.AddNote(T("Urti.UsingItNote"));
        cog.AddSection(T("Urti.Settings"));
        var iniPath = game is null ? null : presenter.Urti?.IniPath(game);
        if (game is null || iniPath is null || !File.Exists(iniPath))
        {
            cog.AddNote(T(iniPath is null ? "Urti.InstallFirst" : "Urti.NoIni"));
        }
        else
        {
            cog.AddNote(T("Urti.SettingsNote"));
            foreach (var setting in ExperimentalPresenter.UrtiSettings)
            {
                var current = presenter.Urti!.GetSetting(game, setting.Key) ?? setting.Default;
                var values = setting.Values.ToList();
                var displays = setting.NameKeys is { } names ? names.Select(T).ToList() : values.ToList();
                var index = ExperimentalPresenter.IndexOf(values, current);
                if (index < 0) { values.Add(current); displays.Add(current); index = values.Count - 1; } // a value set by hand
                var help = T(setting.HelpKey) + " " + T(setting.AtStart ? "Urti.AppliesAtStart" : "Urti.AppliesLive");
                cog.AddCombo(T(setting.LabelKey), help, displays, index,
                    async i => { var saved = await presenter.SetUrtiAsync(vm, setting.Key, values[i]); cog.SetResult(saved, vm.StatusText); return saved; },
                    name: "Urti_" + setting.Key);
            }
            var zone = new TextBox { Text = presenter.Urti!.GetSetting(game, ExperimentalPresenter.UrtiZoneKey) ?? "", PlaceholderText = T("Urti.ZoneNone"), Name = "Urti_ui_zone", MinWidth = 220 };
            var saved = zone.Text ?? "";
            async Task CommitZoneAsync()
            {
                var text = zone.Text ?? "";
                if (text.Trim() == saved.Trim()) return;
                if (UrtiDeploymentService.NormalizeZone(text) is not { } value) { cog.SetError(T("Urti.ZoneInvalid")); zone.Text = saved; return; }
                var ok = await presenter.SetUrtiAsync(vm, ExperimentalPresenter.UrtiZoneKey, value.Length == 0 ? null : value);
                cog.SetResult(ok, vm.StatusText);
                if (ok) zone.Text = saved = value; else zone.Text = saved;
            }
            zone.LostFocus += async (_, _) => await CommitZoneAsync();
            zone.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await CommitZoneAsync(); } };
            cog.AddRow(T("Urti.Zone"), zone, T("Urti.ZoneTip") + " " + T("Urti.AppliesLive"));
            cog.AddButtons(cog.MakeButton(T("Urti.UseProfile"), CogButtonKind.Secondary, async () =>
            {
                var ok = await presenter.UseUrtiProfileAsync(vm);
                cog.SetResult(ok, vm.StatusText);
            }, T("Urti.UseProfileTip"), "UrtiUseProfile"));
        }
        cog.AddSection(T("Cog.Files"));
        cog.AddNote(T("Urti.FilesNote"));
        cog.AddButtons(
            cog.MakeOpenFileButton(UiLocalizationService.Format("Fg.OpenFile", UrtiDeploymentService.IniName), iniPath, "UrtiOpenIni"),
            cog.MakeOpenFileButton(T("Urti.OpenLog"), iniPath is null ? null : Path.Combine(Path.GetDirectoryName(iniPath)!, UrtiDeploymentService.LogName), "UrtiOpenLog"));
        UpdateAllCogRow.AddSection(cog, vm, RHI.Core.Models.ManagedComponentKind.Urti);
        return cog;
    }

    public static CogDialog Crcgi(MainWindowViewModel vm, ExperimentalPresenter presenter)
    {
        var game = vm.SelectedGame;
        var cog = new CogDialog(CrcgiDeploymentService.Name, game?.Name);
        cog.AddIntro(T("Crcgi.Intro"));
        cog.AddWarning(T("Crcgi.SinglePlayer"));
        var service = presenter.Crcgi;
        var installed = game is not null && service?.GetRecord(game) is not null;
        cog.AddSection(T("Crcgi.ThisGame"));
        if (!installed)
        {
            cog.AddNote(T("Crcgi.InstallFirst"));
        }
        else
        {
            var build = service!.BuildOf(game!);
            cog.AddNote(UiLocalizationService.Format(build == CrcgiBuild.Compute ? "Crcgi.InstalledCompute" : "Crcgi.InstalledPixel",
                service.GetRecord(game!)!.Version ?? "?", service.EffectOf(game!) ?? ""));
            cog.AddSection(T("Crcgi.Build"));
            var autoName = T(service.ResolveBuild(game!, CrcgiChoice.Auto) == CrcgiBuild.Compute ? "Crcgi.Compute" : "Crcgi.Pixel");
            var choices = ExperimentalPresenter.CrcgiChoices;
            cog.AddCombo(T("Crcgi.Build"), T("Crcgi.BuildTip"),
                [UiLocalizationService.Format("Crcgi.Auto", autoName), T("Crcgi.Compute"), T("Crcgi.Pixel")],
                Math.Max(0, choices.ToList().IndexOf(service.ChoiceOf(game!))),
                async i => { var ok = await presenter.SetCrcgiBuildAsync(vm, choices[i]); cog.SetResult(ok, vm.StatusText); return ok; },
                name: "CrcgiBuild");
            if (service.ChoiceOf(game!) != CrcgiChoice.Pixel && build == CrcgiBuild.Pixel)
                cog.AddNote(T("Crcgi.PixelWhy"));

            void Settings(bool quality)
            {
                foreach (var setting in ExperimentalPresenter.CrcgiSettings.Where(s => s.Quality == quality))
                {
                    var values = setting.Values.ToList();
                    var displays = setting.Displays.Select(ExperimentalPresenter.Display).ToList();
                    var current = presenter.CrcgiValue(game!, setting);
                    var index = ExperimentalPresenter.IndexOf(values, current);
                    if (index < 0 && current is not null) { values.Add(current); displays.Add(current); index = values.Count - 1; } // set in the overlay
                    if (index < 0) index = Math.Max(0, values.IndexOf(setting.Default));
                    cog.AddCombo(T(setting.LabelKey), T(setting.HelpKey), displays, index,
                        async i => { var ok = await presenter.SetCrcgiAsync(vm, setting, values[i]); cog.SetResult(ok, vm.StatusText); return ok; },
                        name: "Crcgi_" + setting.Key);
                }
            }
            cog.AddSection(T("Crcgi.Light"));
            Settings(quality: false);
            cog.AddSection(T("Crcgi.Quality"));
            cog.AddNote(T("Crcgi.QualityNote"));
            Settings(quality: true);
            cog.AddSection(T("Crcgi.More"));
            cog.AddNote(T("Crcgi.MoreNote"));
            cog.AddButtons(
                cog.MakeButton(T("Crcgi.Reset"), CogButtonKind.Secondary, async () =>
                {
                    var ok = await presenter.ResetCrcgiAsync(vm);
                    cog.SetResult(ok, vm.StatusText);
                }, null, "CrcgiReset"),
                cog.MakeOpenFileButton(T("Crcgi.OpenPreset"), service.PresetPath(game!), "CrcgiOpenPreset"));
        }
        UpdateAllCogRow.AddSection(cog, vm, RHI.Core.Models.ManagedComponentKind.Crcgi);
        return cog;
    }
}
