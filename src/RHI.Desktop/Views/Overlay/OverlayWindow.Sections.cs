using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Desktop.Theming;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Spotlight;
using RHI.Platform.Linux.Overlay;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.Views.Overlay;

/// <summary>
/// w15/overlay (#403, upstream <c>OverlayWindow.Panels</c>): Home's other tiles (Total playtime, HDR, Battery), This game (what
/// RHI installed, the DLSS and Streamline files and presets) and Info and links (your notes, the game's mod notes, the Links
/// card). Each reads what RHI already has: Spotlight's play time and notes, the install records, the DLSS / Streamline
/// section's file search and the game's NVIDIA settings, the card menu's web pages.
/// </summary>
internal sealed partial class OverlayWindow
{
    private MainWindowViewModel Vm => _host.Vm;

    // ── Home ──────────────────────────────────────────────────────────────────

    private void AddHomeTiles(AutoFitPanel tiles)
    {
        if (_game?.Game is { } game && TotalPlaytimeTile(game) is { } total) tiles.Children.Add(total);
        AddHdrTile(tiles);
        // Battery: UPower's display device; no tile on a PC without one (upstream)
        int openCount = _openCount;
        UiAfter(UPowerBattery.ReadAsync(), battery =>
        {
            if (openCount != _openCount || battery is not var (percent, charging)) return;
            tiles.Children.Add(MakeCard(Language.L("Battery"),
                BigText(charging ? Language.L("{0}%, charging", percent) : $"{percent}%"), name: "OverlayBatteryTile"));
        });
    }

    /// <summary>Steam's own total (as RHI last read it), else RHI's own count; null when neither has one.</summary>
    private Border? TotalPlaytimeTile(DetectedGame game)
    {
        var sessions = Vm.SpotlightCards.Sessions;
        var body = new StackPanel { Spacing = 4 };
        if (game.SteamStoreAppId is { } id
            && sessions.SteamTotalMinutes(id) is { } minutes)
        {
            body.Children.Add(BigText(FormatDuration(TimeSpan.FromMinutes(minutes))));
            body.Children.Add(SmallText(Language.L("On Steam, not counting this session")));
        }
        else if (sessions.CountedByRhi(SpotlightCardsPresenter.Key(game)) is var (time, since) && time >= TimeSpan.FromMinutes(1))
        {
            body.Children.Add(BigText(FormatDuration(time)));
            body.Children.Add(SmallText(UiLocalizationService.Format("Ov.CountedSince", since.ToLocalTime())));
        }
        else return null;
        return MakeCard(Language.L("Total playtime"), body, name: "OverlayPlaytimeTile");
    }

    // ── This game ─────────────────────────────────────────────────────────────

    private void BuildGamePanel(DetectedGame game)
    {
        var rows = Vm.OverlayInstalled(game).Select(c => (c.Name, c.Version ?? "", false)).ToList();
        var gameBody = new StackPanel { Spacing = 10 };
        gameBody.Children.Add(rows.Count > 0 ? MakeTable(rows) : SmallText(Language.L("RHI hasn't installed anything in this game yet.")));
        gameBody.Children.Add(MakeDlssSection(game));
        if (MakeUltraPlusButton(game) is { } upButton) gameBody.Children.Add(upButton); // unlock_extra.txt only (#404)
        _gameBox.Children.Add(MakeCard(Language.L("This game"), gameBody, name: "OverlayThisGameCard"));
    }

    // ── Info and links ────────────────────────────────────────────────────────

    private TextBox? _notesBox;
    private OverlayNotesEditor? _notes;
    private bool _notesSetting; // the box's text set from code: not typing
    private DispatcherTimer? _notesTimer;

    private void BuildInfoPanel(DetectedGame game)
    {
        // Your own notes (the same notes as Spotlight's Notes card): saved as you type, and when the overlay closes. Only text
        // typed here is saved (fix round 1, S8); a save in Spotlight shows here while nothing is typed.
        DetachNotes();
        var notes = _notes = new OverlayNotesEditor(Vm.SpotlightCards.Notes, Vm.SpotlightCards.Autosave, SpotlightCardsPresenter.Key(game));
        var box = _notesBox = new TextBox
        {
            Name = "OverlayNotes",
            Text = notes.Text,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 76,
            MaxHeight = 140,
            FontSize = 15,
            PlaceholderText = Language.L("Codes, routes, settings to remember… Only you see these."),
            IsReadOnly = Vm.SpotlightCards.Notes.IsUnreadable,
        };
        Avalonia.Automation.AutomationProperties.SetName(box, Language.L("Your notes for this game"));
        box.TextChanged += (_, _) =>
        {
            if (_notesSetting || _notes != notes) return;
            notes.Typed(box.Text ?? "");
            QueueNotesSave();
        };
        box.LostFocus += (_, _) => SaveNotes();
        notes.Refresh += text => Dispatcher.UIThread.Post(() =>
        {
            if (_notes != notes || notes.Dirty) return;
            _notesSetting = true;
            box.Text = text;
            _notesSetting = false;
        });
        _infoBox.Children.Add(MakeCard(Language.L("Your notes"), _notesBox, name: "OverlayNotesCard"));

        // RenoDX / Luma notes (fix round 1, C2: as their ⓘ dialogs find them, each under its own heading when both are there)
        // and the Links card (C3: upstream's order and labels). The note links come with the notes; until then the game's pages.
        var modNotes = new StackPanel { Spacing = 10 };
        var modCard = MakeCard(Language.L("Mod notes"), modNotes, name: "OverlayModNotesCard");
        modCard.IsVisible = false;
        _infoBox.Children.Add(modCard);
        var wrap = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        var linksCard = MakeCard(Language.L("Links"), wrap, name: "OverlayLinksCard");
        _infoBox.Children.Add(linksCard);
        FillLinks(wrap, linksCard, Vm.OverlayLinks(game));
        int openCount = _openCount;
        UiAfter(Vm.OverlayModInfoAsync(game), mods =>
        {
            if (openCount != _openCount || !IsOpen || modCard.Parent is null) return;
            var both = mods.RenoDxNotes is not null && mods.LumaMode && mods.LumaNotes is not null;
            if (mods.RenoDxNotes is { } renoDx)
            {
                if (both) modNotes.Children.Add(SubHeading("RenoDX"));
                modNotes.Children.Add(NotesText(renoDx));
            }
            if (mods.LumaMode && mods.LumaNotes is { } luma)
            {
                if (both) modNotes.Children.Add(SubHeading("Luma"));
                modNotes.Children.Add(NotesText(luma));
            }
            modCard.IsVisible = modNotes.Children.Count > 0;
            FillLinks(wrap, linksCard, Vm.OverlayLinks(game, mods));
        });
    }

    private void FillLinks(WrapPanel wrap, Control card, IReadOnlyList<(string Label, string Url)> links)
    {
        wrap.Children.Clear();
        foreach (var (label, url) in links)
        {
            var button = new Button { Content = label, Classes = { "rhi", "accent" }, Height = 36, FontSize = 14,
                VerticalContentAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(button, Language.L("Opens in your browser, outside the game") + "\n" + url);
            button.Click += (_, _) =>
            {
                Close(returnToGame: false); // the browser comes to the front
                Vm.OverlayOpenPage(url);
            };
            wrap.Children.Add(button);
        }
        card.IsVisible = links.Count > 0;
    }

    private void QueueNotesSave()
    {
        if (_notesTimer is null)
        {
            _notesTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
            _notesTimer.Tick += (_, _) => SaveNotes();
        }
        _notesTimer.Stop();
        _notesTimer.Start();
    }

    private void SaveNotes()
    {
        _notesTimer?.Stop();
        if (_notes is { } notes && !notes.Save()) AppLog.Warn("overlay", "The overlay's notes could not be saved");
    }

    /// <summary>The overlay closed or is rebuilt: typed text saved, the box let go (it never saves again).</summary>
    private void DetachNotes()
    {
        _notesTimer?.Stop();
        if (_notes is { } notes && !notes.Detach()) AppLog.Warn("overlay", "The overlay's notes could not be saved");
        _notes = null;
        _notesBox = null;
    }

    // ── Building blocks ───────────────────────────────────────────────────────

    /// <summary>Joins the parts of one table value ("310.9.16", "Preset K", "75% scale").</summary>
    internal const string ValueSeparator = "   ·   ";

    /// <summary>A table value: several parts (joined with <see cref="ValueSeparator"/>) wrap as whole parts (issue #195).</summary>
    private static Control MakeTableValue(string value)
    {
        TextBlock Text(string t) => ThemeResources.Bind(new TextBlock { Text = t, FontSize = 17, TextWrapping = TextWrapping.Wrap },
            TextBlock.ForegroundProperty, "RhiNavyTextBrush");
        var parts = value.Split(ValueSeparator);
        if (parts.Length == 1) return Text(value);
        var panel = new SeparatedWrapPanel();
        for (int i = 0; i < parts.Length; i++)
        {
            if (i > 0)
                panel.Children.Add(ThemeResources.Bind(new TextBlock { Text = "·", FontSize = 17, Margin = new Thickness(10, 0) },
                    TextBlock.ForegroundProperty, "RhiNavySecondaryTextBrush"));
            panel.Children.Add(Text(parts[i]));
        }
        return panel;
    }

    /// <summary>Name | value | "Update available" rows; values take the rest of the width and wrap.</summary>
    private static Grid MakeTable(List<(string Name, string Value, bool Update)> rows)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), RowSpacing = 10 };
        for (int i = 0; i < rows.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var (name, value, update) = rows[i];
            var n = ThemeResources.Bind(new TextBlock { Text = name, FontSize = 17, Margin = new Thickness(0, 0, 24, 0) },
                TextBlock.ForegroundProperty, "RhiNavySecondaryTextBrush");
            var v = MakeTableValue(value);
            Grid.SetRow(n, i);
            Grid.SetRow(v, i);
            Grid.SetColumn(v, 1);
            grid.Children.Add(n);
            grid.Children.Add(v);
            if (update)
            {
                var pill = new Border
                {
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 2, 10, 3),
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0),
                    Child = ThemeResources.Bind(new TextBlock { Text = Language.L("Update available"), FontSize = 13 }, TextBlock.ForegroundProperty, "RhiUpdateBrush"),
                };
                ThemeResources.Bind(pill, Border.BorderBrushProperty, "RhiUpdateBrush");
                Grid.SetRow(pill, i);
                Grid.SetColumn(pill, 2);
                grid.Children.Add(pill);
            }
        }
        return grid;
    }

    private static TextBlock NotesText(string text) => ThemeResources.Bind(new TextBlock
    {
        MaxLines = 4, TextTrimming = TextTrimming.CharacterEllipsis, Text = text.Trim(), FontSize = 16, LineHeight = 24,
        TextWrapping = TextWrapping.Wrap,
    }, TextBlock.ForegroundProperty, "RhiNavyControlTextBrush");

    /// <summary>Runs <paramref name="then"/> on the UI thread once <paramref name="task"/> is done (a failure is logged, not shown).</summary>
    private static void UiAfter<T>(Task<T> task, Action<T> then)
    {
        task.ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully) Dispatcher.UIThread.Post(() => then(t.Result));
            else if (t.Exception is { } ex) AppLog.Warn("overlay", "A panel's read failed", ex);
        }, TaskScheduler.Default);
    }
}
