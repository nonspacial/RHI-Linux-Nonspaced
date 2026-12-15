using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using RHI.Core;
using RHI.Core.Models;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

/// <summary>Settings → Support (Refs #192): Copy logs, Open logs folder, Export game data.</summary>
internal static class SupportSettingsTab
{
    private static string T(string key) => UiLocalizationService.Text(key);

    public static TabItem Create(SupportPresenter support, Action<string> show, Func<string, string?> openFolder, Func<string, Task<bool>> copyText)
    {
        var panel = new StackPanel { Spacing = 14, Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = T("Shell.SupportTab"), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock { Text = T("Shell.SupportIntro"), TextWrapping = TextWrapping.Wrap, Opacity = 0.72 });

        var copyLogs = Button("Shell.CopyLogs", "Shell.CopyLogsTip", "CopyLogsButton");
        var openLogs = Button("Shell.OpenLogsFolder", "Shell.OpenLogsFolderTip", "OpenLogsFolderButton");
        var export = Button("Shell.ExportGameData", "Shell.ExportGameDataTip", "ExportGameDataButton");
        copyLogs.Click += (_, _) => UiExceptionGuard.Forget(Run(copyLogs, show, () => support.CopyLogsAsync(copyText)), "CopyLogs");
        export.Click += (_, _) => UiExceptionGuard.Forget(Run(export, show, () => support.ExportGameDataAsync(copyText)), "ExportGameData");
        openLogs.Click += (_, _) => show(openFolder(support.LogDirectory) ?? "");

        var buttons = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        buttons.Children.Add(copyLogs);
        buttons.Children.Add(openLogs);
        buttons.Children.Add(export);
        panel.Children.Add(buttons);
        return new TabItem { Header = T("Shell.SupportTab"), Content = new ScrollViewer { Content = panel } };
    }

    private static async Task Run(Button button, Action<string> show, Func<Task<string>> action)
    {
        button.IsEnabled = false;
        try { show(await action()); }
        finally { button.IsEnabled = true; }
    }

    private static Button Button(string labelKey, string tipKey, string name)
    {
        var button = new Button { Content = T(labelKey), Padding = new Thickness(12, 6), Name = name };
        ToolTip.SetTip(button, T(tipKey));
        ToolTip.SetShowDelay(button, MiddleEllipsisText.TooltipDelay);
        return button;
    }
}

/// <summary>The fork's own CHANGELOG.md, embedded at build time (Refs #192: the What's new viewer).</summary>
internal static class ChangelogText
{
    public const string ResourceName = "RHI.Desktop.CHANGELOG.md";

    public static string Load()
    {
        using var stream = typeof(ChangelogText).Assembly.GetManifestResourceStream(ResourceName);
        if (stream is null) return "";
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// The changelog as display blocks: headings (<c>#</c>, <c>##</c>) and paragraphs/list items, with markdown markers
    /// (emphasis, inline code, link targets, admonition tags) taken out so it reads as plain text. Blockquote markers (any
    /// depth) are taken off; a fenced code block is one block with its lines as they are.
    /// </summary>
    public static IReadOnlyList<(int Level, string Text)> Blocks(string markdown)
    {
        var blocks = new List<(int, string)>();
        var paragraph = new List<string>();
        void Flush()
        {
            if (paragraph.Count > 0) blocks.Add((0, Plain(string.Join(" ", paragraph))));
            paragraph.Clear();
        }
        // #219 review 5: a fenced code block (also inside a blockquote) is one block of its own, its lines kept as they are.
        List<string>? code = null;
        string fence = "";
        var fenceDepth = 0;
        void FlushCode()
        {
            if (code is { Count: > 0 }) blocks.Add((0, string.Join("\n", code)));
            code = null;
        }
        var lastDepth = 0;
        foreach (var raw in markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw.TrimEnd();
            if (code is not null)
            {
                // Inside a fence only the fence's own quote markers come off (w8 follow-up C2): deeper ">" are code text, so a
                // "> > ```" line does not close a depth-1 fence. The fence ends at its closing marker, or where its blockquote
                // ends (a line of a lower quote depth).
                var (inner, codeText) = Unquote(line, fenceDepth);
                if (inner == fenceDepth && !IsClosingFence(codeText.TrimStart(), fence)) { code.Add(codeText); continue; }
                var closed = inner == fenceDepth;
                FlushCode();
                if (closed) { lastDepth = inner; continue; }
            }
            var (depth, content) = Unquote(line);
            var trimmed = content.TrimStart();
            // #219: a bare ">" (any depth) is Markdown's paragraph break inside a blockquote: it ends the paragraph or list item.
            if (trimmed.Length == 0) { Flush(); lastDepth = depth; continue; }
            // A quote opening (or a nested one) starts its own block; a line without ">" after a quote still joins (lazy continuation).
            if (depth > 0 && depth != lastDepth) Flush();
            lastDepth = depth;
            if (OpeningFence(trimmed) is { } opening)
            {
                Flush();
                (code, fence, fenceDepth) = (new List<string>(), opening, depth);
                continue;
            }
            if (depth == 0 && trimmed.StartsWith('#'))
            {
                Flush();
                var level = trimmed.TakeWhile(c => c == '#').Count();
                blocks.Add((level, Plain(trimmed[level..].Trim())));
                continue;
            }
            if (depth > 0 && trimmed.StartsWith("[!", StringComparison.Ordinal)) continue;
            if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                Flush();
                paragraph.Add("• " + trimmed[2..]);
                continue;
            }
            paragraph.Add(trimmed);
        }
        FlushCode();
        Flush();
        return blocks;
    }

    // The blockquote depth of a line (at most maxDepth markers taken) and its text after the markers: each ">" takes at most
    // one following space, so a fenced code line inside a quote keeps its own indentation. One index scan and one Substring
    // (w8 follow-up C1: re-slicing per marker was quadratic in the depth).
    private static (int Depth, string Content) Unquote(string line, int maxDepth = int.MaxValue)
    {
        var depth = 0;
        var start = 0;
        while (depth < maxDepth)
        {
            var i = start;
            while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
            if (i >= line.Length || line[i] != '>') break;
            depth++;
            start = i + 1;
            if (start < line.Length && line[start] == ' ') start++;
        }
        return (depth, start == 0 ? line : line[start..]);
    }

    // "```" or "~~~" (three or more) opens a fence; the marker run is returned so only the same kind of run closes it.
    private static string? OpeningFence(string trimmed)
    {
        if (trimmed.Length < 3 || (trimmed[0] != '`' && trimmed[0] != '~')) return null;
        var run = trimmed.TakeWhile(c => c == trimmed[0]).Count();
        return run >= 3 ? new string(trimmed[0], run) : null;
    }

    private static bool IsClosingFence(string trimmed, string fence)
        => trimmed.StartsWith(fence, StringComparison.Ordinal) && trimmed.Trim().All(c => c == fence[0]);

    /// <summary>
    /// One block as the What's new dialog shows it. Only <c>#</c>/<c>##</c> headings get a brush of their own; every other
    /// block keeps the theme's inherited foreground (w7 final re-review 1: a local <c>null</c> Foreground overrides the
    /// inherited brush and Avalonia paints the text with nothing, so body text was invisible).
    /// </summary>
    /// <param name="textSize">#309: the body text size (What's New's + and −, 10–20); headings scale with it, as upstream's.</param>
    public static SelectableTextBlock View(int level, string text, double textSize = 12)
    {
        var scale = textSize / 12;
        var block = new SelectableTextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontWeight = level > 0 ? FontWeight.SemiBold : FontWeight.Normal,
            FontSize = scale * level switch { 1 => 20, 2 => 16, 3 => 14, _ => 12 },
            Margin = new Thickness(0, level is 1 or 2 ? 10 : 0, 0, 0),
            Opacity = level > 0 ? 1 : 0.86
        };
        if (level is 1 or 2) block.Classes.Add("headingText");
        return block;
    }

    private static string Plain(string text)
    {
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\[([^\]]+)\]\([^)]+\)", "$1");
        return text.Replace("**", "", StringComparison.Ordinal).Replace("`", "", StringComparison.Ordinal);
    }
}

public sealed partial class MainWindow
{
    /// <summary>Puts <paramref name="text"/> on the clipboard; false when the session has none.</summary>
    internal async Task<bool> CopyTextToClipboardAsync(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return false;
        await clipboard.SetTextAsync(text);
        return true;
    }

    /// <summary>
    /// Copy game report (Refs #192, upstream <c>GameReportEncoder.ShowAndCopyAsync</c>): asks the user to correct wrong
    /// values in Edit game first (upstream's gate, as one line), takes an optional note, then saves the report and puts
    /// it on the clipboard.
    /// </summary>
    internal async Task ShowGameReportDialogAsync(DetectedGame game)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var note = new TextBox
        {
            PlaceholderText = T("Shell.ReportNotePlaceholder"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MinHeight = 80, MaxHeight = 160, Name = "GameReportNote"
        };
        var copy = new Button { Content = T("Shell.ReportCopy"), Padding = new Thickness(14, 7) };
        var cancel = new Button { Content = T("Win.Cancel"), Padding = new Thickness(14, 7) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(copy);
        var panel = new StackPanel { Spacing = 12, Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = T("Shell.ReportGate"), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = T("Shell.ReportIntro"), TextWrapping = TextWrapping.Wrap, Opacity = 0.72 });
        panel.Children.Add(note);
        panel.Children.Add(buttons);
        var dialog = new Window
        {
            Title = TF("Shell.ReportTitle", game.DisplayName()),
            Width = 560,
            SizeToContent = SizeToContent.Height,
            MinWidth = 360,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }
        };
        cancel.Click += (_, _) => dialog.Close();
        copy.Click += (_, _) => RunUiSafe(async () =>
        {
            copy.IsEnabled = cancel.IsEnabled = false;
            try
            {
                vm.StatusText = await vm.Support.CopyReportAsync(game, note.Text, CopyTextToClipboardAsync);
                dialog.Close();
            }
            finally { copy.IsEnabled = cancel.IsEnabled = true; }
        });
        await ShowFittedDialogAsync(dialog);
    }

    /// <summary>"Deutsch: Name, Name" for every language file with translators (Help › Translations).</summary>
    internal static IReadOnlyList<string> TranslatorLines()
        => Language.Credits().Select(c => $"{c.Language}: {string.Join(", ", c.Translators)}").ToArray();

    /// <summary>
    /// Help (Refs #192, upstream's FAQ / Quick Start page and About page): getting started, questions, credits and
    /// licences, and What's new. Donate stays upstream's authors only (it is not here).
    /// </summary>
    internal async Task ShowHelpAsync()
    {
        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(18) };
        void Heading(string key) => panel.Children.Add(new TextBlock
        {
            Text = T(key), FontSize = 17, FontWeight = FontWeight.SemiBold, Classes = { "headingText" }, Margin = new Thickness(0, 8, 0, 0)
        });
        void Text(string text, double opacity = 0.86) => panel.Children.Add(new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = opacity });

        Heading("Win.RHILinuxQuickStart");
        foreach (var step in QuickStartGuide.Steps) panel.Children.Add(QuickStartView.Step(step)); // #309: rewritten for this app (upstream 2.8.9)

        Heading("Shell.HelpQuestions");
        foreach (var (question, answer) in Faq)
        {
            panel.Children.Add(new TextBlock { Text = T(question), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            Text(T(answer), 0.76);
        }

        Heading("Shell.HelpCredits");
        Text(T("Shell.CreditsIntro"), 0.72);
        foreach (var credit in Credits)
        {
            var line = new StackPanel { Spacing = 2, Margin = new Thickness(0, 4, 0, 0) };
            line.Children.Add(new TextBlock
            {
                Text = credit.Licence is null ? $"{credit.Name} — {credit.Author}" : $"{credit.Name} — {credit.Author} · {credit.Licence}",
                FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap
            });
            line.Children.Add(new TextBlock { Text = T(credit.DescriptionKey), TextWrapping = TextWrapping.Wrap, Opacity = 0.72 });
            var link = new Button
            {
                Content = new MiddleEllipsisText { FullText = credit.Url, WrapNonPath = false }, Padding = new Thickness(8, 3),
                HorizontalAlignment = HorizontalAlignment.Left, MaxWidth = 520
            };
            link.Click += (_, _) => OpenProjectLink(credit.Url);
            line.Children.Add(link);
            panel.Children.Add(line);
        }

        // #328 (upstream LocalizationXaml.AddTranslatorCredits, About): the translators each language file names.
        if (TranslatorLines() is { Count: > 0 } translators)
        {
            Heading("Lang.Translations");
            foreach (var line in translators) Text(line, 0.72);
        }

        var whatsNew = new Button { Content = T("Shell.WhatsNew"), Padding = new Thickness(14, 7), Name = "HelpWhatsNew" };
        var close = new Button { Content = T("Win.Close"), Padding = new Thickness(14, 7) };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12) };
        footer.Children.Add(whatsNew);
        footer.Children.Add(close);
        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        var scroll = new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        root.Children.Add(scroll);
        root.Children.Add(footer);
        Grid.SetRow(footer, 1);
        var dialog = new Window
        {
            Title = T("Shell.HelpTitle"), Width = 720, Height = 760, MinWidth = 420, MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = root
        };
        close.Click += (_, _) => dialog.Close();
        whatsNew.Click += (_, _) => RunUiSafe(ShowChangelogAsync);
        await ShowFittedDialogAsync(dialog);
    }

    /// <summary>
    /// What's New: the fork's own CHANGELOG.md (upstream shows its patch notes from the status-bar version). #309 (upstream
    /// 2.9.2): a version list down the left with a search box above it, an arrow that hides both to widen the notes, and +
    /// and − for the text size; RHI remembers the last two.
    /// </summary>
    internal async Task ShowChangelogAsync()
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var presenter = vm.CreateWhatsNew(ChangelogText.Load());
        var view = WhatsNewView.Build(presenter);
        var close = new Button { Content = T("Win.Close"), Padding = new Thickness(14, 7), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12) };
        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        root.Children.Add(view);
        root.Children.Add(close);
        Grid.SetRow(close, 1);
        var dialog = new Window
        {
            Title = TF("Shell.ChangelogTitle", RhiProductInfo.Version), Width = 960, Height = 760, MinWidth = 480, MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = root
        };
        close.Click += (_, _) => dialog.Close();
        await ShowFittedDialogAsync(dialog);
    }

    private void ProductVersion_Tapped(object? sender, TappedEventArgs e) => RunUiSafe(ShowChangelogAsync);

    private static readonly (string Question, string Answer)[] Faq =
    [
        ("Shell.FaqQ1", "Shell.FaqA1"), ("Shell.FaqQ2", "Shell.FaqA2"), ("Shell.FaqQ3", "Shell.FaqA3"),
        ("Shell.FaqQ4", "Shell.FaqA4"), ("Shell.FaqQ5", "Shell.FaqA5")
    ];

    private sealed record Credit(string Name, string Author, string? Licence, string DescriptionKey, string Url);

    // Upstream's credits that apply on Linux (names, authors and licences as upstream lists them), plus the Linux port this
    // build started from and the UI toolkit. Not a donation list: Donate stays upstream's authors only.
    private static readonly Credit[] Credits =
    [
        new("RHI", "RankFTW", "GPL-3.0", "Shell.CreditRhi", "https://github.com/RankFTW"),
        new("RHI Linux", "wizardkof", "GPL-3.0", "Shell.CreditRhiLinux", RhiProductInfo.RepositoryUrl),
        new("RenoDX", "clshortfuse & contributors", "MIT", "Shell.CreditRenoDx", "https://github.com/clshortfuse/renodx"),
        new("ReShade", "Crosire", "BSD 3-Clause", "Shell.CreditReShade", "https://reshade.me"),
        new("Luma Framework", "Pumbo (Filoppi)", "Source-available", "Shell.CreditLuma", "https://github.com/Filoppi/Luma-Framework"),
        new("Display Commander", "pmnox", "Source-available", "Shell.CreditDisplayCommander", "https://github.com/pmnoxx/display-commander"),
        new("RE Framework", "praydog", "MIT", "Shell.CreditReFramework", "https://github.com/praydog/REFramework-nightly"),
        new("OptiScaler", "OptiScaler contributors", "Source-available", "Shell.CreditOptiScaler", "https://github.com/optiscaler/OptiScaler"),
        new("Universal UE DOF Fix", "Lazorr", null, "Shell.CreditDofFix", "https://github.com/RankFTW/rhi-repo/releases"),
        new("Avalonia", "AvaloniaUI", "MIT", "Shell.CreditAvalonia", "https://github.com/AvaloniaUI/Avalonia"),
        new("CommunityToolkit.Mvvm", "Microsoft", "MIT", "Shell.CreditMvvm", "https://github.com/CommunityToolkit/dotnet")
    ];
}
