using Avalonia.Controls;
using Avalonia.Threading;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Desktop.Views;

/// <summary>
/// #359 (upstream 2.9.6.10 <c>MainWindow.Events.Components.FrameLimiters.Version</c>): the ReLimiter ⚙'s Version section,
/// first in the ⚙ as upstream. The list fills once the game's state is read (GitHub once a session); until then it shows
/// the game's saved choice, greyed. All logic is <see cref="ReLimiterVersionPresenter"/>'s.
/// </summary>
internal static class ReLimiterVersionSection
{
    private static string T(string key) => UiLocalizationService.Text(key);

    /// <summary>Adds the section; the returned task completes once the list is filled (tests await it).</summary>
    public static Task Add(CogDialog cog, ReLimiterVersionPresenter presenter, bool is32Bit)
    {
        cog.AddSection(T("Rl.Version"));
        var combo = CogDialog.MakeCombo([ReLimiterVersionPresenter.LatestItem], 0, isEnabled: false, name: "ReLimiterVersion");
        cog.AddRow(T("Rl.Version"), combo, T("Rl.VersionTip") + (is32Bit ? T("Rl.Version32Tip") : ""));
        var installed = cog.AddNote("");
        installed.Name = "ReLimiterVersionInstalled";
        var note = cog.AddNote("");
        note.Name = "ReLimiterVersionNote";
        note.IsVisible = false;
        var warning = cog.AddWarning("");
        warning.Name = "ReLimiterVersionWarning";
        warning.IsVisible = false;
        var dmfg = cog.AddWarning(T("Rl.VerDmfg"));
        dmfg.Name = "ReLimiterVersionDmfg";
        dmfg.IsVisible = false;
        var switchButton = CogDialog.StyledButton(T("Rl.SwitchToV3"), CogButtonKind.Primary, "ReLimiterSwitchToV3");
        var switchRow = cog.AddButtons(switchButton);
        switchRow.IsVisible = false;

        IReadOnlyList<ReLimiterVersionItem> items = [];
        ReLimiterVersionItem? current = null;
        var filling = false;
        var busy = false;

        void Show(ReLimiterVersionView view)
        {
            filling = true;
            try
            {
                items = view.Items;
                current = view.Current;
                combo.ItemsSource = items.Select(i => i.Label).ToList();
                combo.SelectedIndex = Math.Max(0, items.ToList().IndexOf(view.Current));
                combo.IsEnabled = true;
                installed.Text = view.Installed;
                note.Text = view.Note ?? "";
                note.IsVisible = view.Note is not null;
                warning.Text = view.Warning ?? "";
                warning.IsVisible = view.Warning is not null;
                switchRow.IsVisible = view.ShowSwitchToV3;
                dmfg.IsVisible = view.ShowDmfg;
            }
            finally { filling = false; }
        }

        async Task ReloadAsync()
        {
            var state = await presenter.LoadAsync();
            if (state is null) return;
            Show(presenter.View(state));
            if (state.Releases is null) cog.SetError(T("Rl.VerListFailed"));
        }

        async Task ApplyAsync(ReLimiterVersionItem item)
        {
            busy = true;
            combo.IsEnabled = false;
            switchButton.IsEnabled = false;
            try
            {
                cog.SetStatus(UiLocalizationService.Format("Rl.VerInstalling", item.Pin ?? item.Label));
                var (success, line) = await presenter.ApplyAsync(item);
                cog.SetResult(success, line);
                await ReloadAsync();
            }
            finally
            {
                busy = false;
                combo.IsEnabled = items.Count > 0;
                switchButton.IsEnabled = true;
            }
        }

        combo.SelectionChanged += async (_, _) => await UiExceptionGuard.RunAsync(async () =>
        {
            if (filling || busy || combo.SelectedIndex < 0 || combo.SelectedIndex >= items.Count) return;
            var picked = items[combo.SelectedIndex];
            if (current is not null && picked == current) return;
            await ApplyAsync(picked);
        }, nameof(ReLimiterVersionSection));
        switchButton.Click += async (_, _) => await UiExceptionGuard.RunAsync(
            () => ApplyAsync(new ReLimiterVersionItem(ReLimiterVersionPresenter.V3Item, ReLimiterV4Rules.ChoiceV3, null)), nameof(ReLimiterVersionSection));

        installed.Text = T("Rl.VerLoading");
        return UiExceptionGuard.RunAsync(ReloadAsync, nameof(ReLimiterVersionSection));
    }
}
