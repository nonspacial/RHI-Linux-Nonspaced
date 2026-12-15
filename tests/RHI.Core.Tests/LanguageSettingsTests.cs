using Avalonia.Controls;
using Avalonia.LogicalTree;
using RHI.Desktop;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Views;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// #328 (upstream 2.9.6.4 SettingsHandler.Language, MainWindow.RestartRhi, LocalizationXaml's About card): Settings ›
/// General › Language and appearance lists every language by its own name, saves a pick at once and offers Restart now;
/// a first run follows the system language; the UI is built in the language in use; About credits the translators.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class LanguageSettingsTests : IDisposable
{
    public void Dispose()
    {
        UiLocalizationService.StartupLanguage = null;
        UiLocalizationService.Apply("en-US");
    }

    private static SettingsDialogViewModel Dialog(ViewModelFixture fx)
    {
        var dialog = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null));
        dialog.UseSaveScheduler(run => run());
        dialog.Composed();
        return dialog;
    }

    private static LinuxAppSettings Saved(ViewModelFixture fx) => fx.Settings.Load();

    [Fact]
    public async Task SwitchingTheLanguage_ChangesTheVisibleText_OfTheSettingsPage()
    {
        // Headless: the page built in English, then in German, then in Portuguese.
        using var fx = await ViewModelFixture.StartAsync([]);
        string[] Titles(string language)
        {
            UiLocalizationService.Apply(language);
            var view = new RHI.Desktop.Views.Dialogs.SettingsDialogView { DataContext = Dialog(fx) };
            var all = view.GetLogicalDescendants().ToList();
            var nav = all.OfType<Button>().Where(b => b.Name?.StartsWith("SettingsNav", StringComparison.Ordinal) == true).Select(b => (string)b.Content!);
            var general = all.OfType<StackPanel>().Single(p => p.Tag as string == "Section:General");
            var cards = general.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("settingsCardTitle")).Select(t => t.Text!);
            return [.. nav.Take(2), .. cards];
        }

        var english = Titles("en-US");
        Assert.Equal(["General", "Accounts & Data"], english[..2]);
        Assert.Contains("Language and appearance", english);

        var german = Titles("de");
        Assert.Equal(["Allgemein", "Konten & Daten"], german[..2]); // upstream's German for upstream's keys
        Assert.Contains("Sprache und Darstellung", german);

        var portuguese = Titles("pt-BR");
        Assert.Equal("Geral", portuguese[0]);
        Assert.Contains("Idioma e aparência", portuguese);
    }

    [Fact]
    public async Task TheLanguageRow_HeadsLanguageAndAppearance_AndListsEveryLanguageByItsOwnName()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var view = new RHI.Desktop.Views.Dialogs.SettingsDialogView { DataContext = Dialog(fx) };
        var general = view.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Tag as string == "Section:General");
        var card = general.GetLogicalDescendants().OfType<Border>()
            .First(b => b.Classes.Contains("settingsCard") && b.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "Language and appearance"));
        var combo = card.GetLogicalDescendants().OfType<ComboBox>().First(); // the card's first control: Language, above the theme
        Assert.Equal("UiLanguage", combo.Name);
        var items = combo.Items.Cast<object>().Select(i => i.ToString()!).ToList();
        Assert.Equal("English", items[0]);
        Assert.Contains("Português (Brasil)", items); // complete: no %
        Assert.Contains(items, i => i.StartsWith("Deutsch (", StringComparison.Ordinal) && i.EndsWith("%)", StringComparison.Ordinal));
        Assert.Contains(items, i => i.StartsWith("简体中文", StringComparison.Ordinal));
        Assert.Equal(7, items.Count);
        // The Windows card no longer has it.
        Assert.Single(general.GetLogicalDescendants().OfType<ComboBox>(), c => c.Name == "UiLanguage");
        // The restart line shows only after a change.
        Assert.False(card.GetLogicalDescendants().OfType<WrapPanel>().Single(p => p.Name == "LanguageRestartPanel").IsVisible);
    }

    [Fact]
    public async Task PickingALanguage_SavesIt_AndOffersRestartNow_UntilTheStartLanguageIsPickedAgain()
    {
        UiLocalizationService.ApplyAtStartup("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var dialog = Dialog(fx);
        Assert.False(dialog.LanguageNeedsRestart);
        var deutsch = dialog.Languages.Single(l => l.Code == "de");

        dialog.SelectedLanguage = deutsch;

        Assert.Equal("de", Saved(fx).UiLanguage);
        Assert.True(dialog.LanguageNeedsRestart);
        var restarted = 0;
        dialog.Restart = () => { restarted++; return true; };
        dialog.RestartNowCommand.Execute(null);
        Assert.Equal(1, restarted);

        UiLocalizationService.Apply("en-US"); // the save switched the main window's language; read Settings' line in English
        dialog.Restart = () => false; // RHI could not start itself again: Settings says so
        dialog.RestartNowCommand.Execute(null);
        Assert.Equal("RHI couldn't restart by itself. Close and open it to use the new language.", dialog.Status);

        dialog.SelectedLanguage = dialog.Languages[0]; // English
        Assert.Equal("en-US", Saved(fx).UiLanguage);
        Assert.False(dialog.LanguageNeedsRestart);
    }

    [Fact]
    public async Task FollowingTheSystem_StaysSo_WhenAnotherSettingChanges()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var first = fx.Vm.Settings.GetLinuxSettingsSnapshot().Settings;
        first.UiLanguage = "";
        fx.Vm.Settings.SaveLinuxSettings(first);
        Assert.Equal("", Saved(fx).UiLanguage);
        var dialog = Dialog(fx);

        dialog.VerboseLogging = !dialog.VerboseLogging;

        Assert.Equal(dialog.VerboseLogging, Saved(fx).VerboseLogging);
        Assert.Equal("", Saved(fx).UiLanguage); // still "follow the system", not the language it shows today
    }

    [Theory]
    [InlineData("de_DE.UTF-8", "de", "Allgemein")]
    [InlineData("pt_BR.UTF-8", "pt-BR", "Geral")]
    [InlineData("fr_CA.UTF-8", "fr", "Général")]
    [InlineData("ja_JP.UTF-8", "en-US", "General")]
    public void AFirstRun_FollowsTheSystemLanguage(string lang, string expected, string general)
    {
        Assert.Equal("", new LinuxAppSettings().UiLanguage); // nothing picked yet
        using (LinuxPaths.UseEnvironmentInThisFlow(new Dictionary<string, string> { ["HOME"] = Path.GetTempPath(), ["LANG"] = lang }))
            UiLocalizationService.ApplyAtStartup(new LinuxAppSettings().UiLanguage);
        Assert.Equal(expected, UiLocalizationService.CurrentLanguage);
        Assert.Equal(general, UiLocalizationService.Text("Set.SectionGeneral"));
    }

    private static ComboBox LanguageCombo(SettingsDialogViewModel dialog)
        => new RHI.Desktop.Views.Dialogs.SettingsDialogView { DataContext = dialog }.GetLogicalDescendants().OfType<ComboBox>().Single(c => c.Name == "UiLanguage");

    private static void Pick(ComboBox combo, Func<string, bool> label)
        => combo.SelectedIndex = combo.Items.Cast<object>().Select(i => i.ToString()!).ToList().FindIndex(l => label(l));

    [Fact]
    public async Task RestartNow_WaitsForTheLanguageToBeSaved_AndASaveThatFailedIsTriedAgain()
    {
        UiLocalizationService.ApplyAtStartup("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var dialog = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null));
        dialog.UseSaveScheduler(_ => { }); // the save is still pending when Restart now is clicked
        var combo = LanguageCombo(dialog);
        dialog.Composed();
        var restarted = 0;
        dialog.Restart = () => { restarted++; return true; };
        File.SetUnixFileMode(fx.ConfigDir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            Pick(combo, l => l.StartsWith("Deutsch", StringComparison.Ordinal));
            dialog.RestartNowCommand.Execute(null);
            Assert.Equal(0, restarted); // not saved: restarting would come back in the old language
            Assert.StartsWith("Could not save the settings:", dialog.Status);
        }
        finally { File.SetUnixFileMode(fx.ConfigDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }

        dialog.SaveSoon();
        dialog.FlushSave(); // the failed save is not taken as saved
        Assert.Equal("de", Saved(fx).UiLanguage);
        dialog.RestartNowCommand.Execute(null);
        Assert.Equal(1, restarted);
    }

    [Fact]
    public async Task AResetThatCannotBeWritten_PutsThePickerBackOnTheSavedLanguage()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var first = fx.Vm.Settings.GetLinuxSettingsSnapshot().Settings;
        first.UiLanguage = "de";
        fx.Vm.Settings.SaveLinuxSettings(first);
        UiLocalizationService.Apply("en-US");
        var dialog = Dialog(fx);
        File.SetUnixFileMode(fx.ConfigDir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try { dialog.ResetCommand.Execute(null); }
        finally { File.SetUnixFileMode(fx.ConfigDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }

        Assert.Equal("de", Saved(fx).UiLanguage);
        Assert.Equal("de", dialog.SelectedLanguage.Code); // review S15: Restart now restarts into what is saved
    }

    [Fact]
    public async Task AfterReset_TheLanguageFollowsTheSystemAgain_AndNothingStaleIsSaved()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var first = fx.Vm.Settings.GetLinuxSettingsSnapshot().Settings;
        first.UiLanguage = "de";
        fx.Vm.Settings.SaveLinuxSettings(first);
        UiLocalizationService.Apply("en-US");
        var dialog = Dialog(fx);

        dialog.ResetCommand.Execute(null);
        Assert.Equal("", Saved(fx).UiLanguage);
        dialog.SaveSoon();
        dialog.FlushSave(); // the form after Reset is what is saved: nothing to write
        Assert.Equal("", Saved(fx).UiLanguage);
        dialog.VerboseLogging = !dialog.VerboseLogging;
        Assert.Equal("", Saved(fx).UiLanguage);
    }

    [Fact]
    public async Task TwoLanguagesWithTheSameName_SaveTheOnePicked()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"rhi-langpick-{Guid.NewGuid():N}")).FullName;
        try
        {
            var drop = Directory.CreateDirectory(Path.Combine(root, "drop")).FullName;
            foreach (var code in new[] { "es", "es-MX" })
                File.WriteAllText(Path.Combine(drop, code + ".json"), """{ "_language": "Español", "Language": "Idioma" }""");
            using var folders = Language.UseFoldersForTests(drop, Path.Combine(root, "dl"));
            UiLocalizationService.Apply("en-US");
            using var fx = await ViewModelFixture.StartAsync([]);
            var dialog = Dialog(fx);
            var combo = LanguageCombo(dialog);
            var labels = combo.Items.Cast<object>().Select(i => i.ToString()!).ToList();
            Assert.Equal(2, labels.Count(l => l.StartsWith("Español", StringComparison.Ordinal)));

            combo.SelectedIndex = labels.FindLastIndex(l => l.StartsWith("Español", StringComparison.Ordinal)); // es-MX sorts after es
            dialog.FlushSave(); // the view saves through the UI dispatcher; tests save at once

            Assert.Equal("es-MX", Saved(fx).UiLanguage);
        }
        finally
        {
            UiLocalizationService.Apply("en-US");
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void About_CreditsEachLanguagesTranslators()
    {
        var lines = MainWindow.TranslatorLines();
        Assert.Contains(lines, l => l.StartsWith("Português (Brasil): ", StringComparison.Ordinal) && l.Contains("Lagarto", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("Deutsch: ", StringComparison.Ordinal));
        Assert.Equal(6, lines.Count);
    }

    // ── Restart now ────────────────────────────────────────────────────────────────

    [Fact]
    public void Restart_StartsRhiTheWayItWasStarted_WithoutThisRunsArguments()
    {
        var appImage = Path.Combine(Path.GetTempPath(), $"rhi-{Guid.NewGuid():N}.AppImage");
        File.WriteAllText(appImage, "");
        try
        {
            Assert.Equal((appImage, Array.Empty<string>()), Normal(AppRestart.Command(appImage, "/tmp/.mount_x/usr/bin/RHI", ["/tmp/.mount_x/usr/bin/RHI.dll", "--launch", "steam:1"])));
        }
        finally { File.Delete(appImage); }
        Assert.Equal(("/usr/share/dotnet/dotnet", new[] { "/opt/rhi/RHI.dll" }), Normal(AppRestart.Command(null, "/usr/share/dotnet/dotnet", ["/opt/rhi/RHI.dll", "--launch", "x"])));
        Assert.Equal(("/opt/rhi/RHI", Array.Empty<string>()), Normal(AppRestart.Command("", "/opt/rhi/RHI", ["/opt/rhi/RHI.dll", "--launch", "x"])));
        Assert.Null(AppRestart.Command("/no/such.AppImage", null, []));
    }

    private static (string, string[])? Normal((string File, IReadOnlyList<string> Arguments)? command)
        => command is { } c ? (c.File, c.Arguments.ToArray()) : null;

    [Fact]
    public async Task Restart_WaitsForThisRhiToEnd_ThenStartsIt_OnSettingsGeneral()
    {
        // The real shell: it must not start the new RHI while the old one runs, and must hand it the section.
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"rhi-restart-{Guid.NewGuid():N}")).FullName;
        try
        {
            var marker = Path.Combine(root, "started");
            var fake = Path.Combine(root, "fake-rhi");
            File.WriteAllText(fake, $"#!/bin/sh\necho \"$RHI_RESTART_OPEN_SETTINGS\" > '{marker}'\n");
            File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using var old = System.Diagnostics.Process.Start("/bin/sleep", "1.5")!; // stands in for the RHI that is closing

            using var shell = System.Diagnostics.Process.Start(AppRestart.StartInfo(old.Id, (fake, []), "General"))!;
            await Task.Delay(500);
            Assert.False(File.Exists(marker)); // the old one still runs
            await old.WaitForExitAsync();
            await shell.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("General", File.ReadAllText(marker).Trim());
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void TheRestartedRhi_TakesTheSettingsRequestOnce_SoGamesDontInheritIt()
    {
        Environment.SetEnvironmentVariable(AppRestart.OpenSettingsVariable, "General");
        Assert.Equal("General", AppRestart.TakeOpenSettingsRequest());
        Assert.Null(Environment.GetEnvironmentVariable(AppRestart.OpenSettingsVariable));
        Assert.Null(AppRestart.TakeOpenSettingsRequest());
    }
}
