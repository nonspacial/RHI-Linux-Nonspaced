using Avalonia.Controls;
using Avalonia.Input;
using RHI.Core.Models;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

/// <summary>
/// #331 (upstream 2.9.6 / 2.9.6.3): the cards a component ⚙ gained when Game Overrides went — RenoDX's Mod matching, and the
/// Update All row every component ⚙ has — for the ⚙s laid out by a data template (RenoDX, OptiScaler), placed under them.
/// </summary>
internal static class ComponentCogExtras
{
    private static string T(string key) => UiLocalizationService.Text(key);

    /// <summary>The ⚙'s body with the extra cards under <paramref name="content"/>.</summary>
    public static Control Wrap(Control content, MainWindowViewModel vm, ManagedComponentKind kind)
    {
        var cog = new CogDialog(kind.ToString(), vm.SelectedGame?.Name);
        if (kind == ManagedComponentKind.RenoDX) ModMatching(cog, vm);
        UpdateAllCogRow.AddSection(cog, vm, kind);
        var body = new StackPanel { Spacing = 14 };
        body.Children.Add(content);
        if (cog.HasContent) body.Children.Add(cog.Prepare());
        return body;
    }

    /// <summary>
    /// Upstream's Mod matching: Wiki mod name, saved on Enter or when the box loses focus (Edit game's wiki mod name, #190).
    /// Upstream's Wiki lookup (Use wiki / Ignore wiki) has no Linux equivalent yet (UPSTREAM.md, lane settings-ui).
    /// </summary>
    internal static void ModMatching(CogDialog cog, MainWindowViewModel vm)
    {
        if (vm.SelectedGame is not { } game) return;
        cog.AddSection(T("Mod matching"));
        var box = new TextBox { Text = game.UserWikiName ?? "", PlaceholderText = T("Exact wiki name (blank = the game name)"), Name = "RdxWikiName" };
        box.IsEnabled = !game.IsManuallyAdded && vm.CanEditSelectedGame;
        if (game.IsManuallyAdded) CogLayout.Tip(box, T("Rdx.WikiNameManual"));
        var saving = false;
        // w15 review S1: what this box last saved (the game instance is replaced by the refresh a save starts).
        var lastSaved = game.UserWikiName ?? "";
        async Task SaveAsync()
        {
            var text = box.Text?.Trim() ?? "";
            if (saving || text == lastSaved) return;
            saving = true;
            try
            {
                var (saved, line) = await vm.ManualGames.SaveWikiNameAsync(text.Length == 0 ? null : text);
                if (saved) lastSaved = text;
                cog.SetResult(saved, saved
                    ? text.Length > 0 ? UiLocalizationService.Format("Saved: RHI looks this game up as \"{0}\". Refresh to find its mod.", text)
                        : T("Saved: RHI looks this game up by its own name. Refresh to find its mod.")
                    : line);
            }
            finally { saving = false; }
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            UiExceptionGuard.Forget(SaveAsync(), "renodx-wiki-name");
        };
        box.LostFocus += (_, _) => UiExceptionGuard.Forget(SaveAsync(), "renodx-wiki-name");
        cog.AddRow(T("Wiki mod name"), box, T("The name this game is listed under on the RenoDX / Luma wiki, when it differs from the game's name. Leave blank to use the game's name. Saved when you press Enter or leave the box."));
    }
}
