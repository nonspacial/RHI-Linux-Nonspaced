using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Desktop.Theming;
using RHI.Platform.Linux.Paths;

namespace RHI.Desktop.Views.Overlay;

/// <summary>
/// w15/overlay (#403, upstream <c>OverlayWindow.Screenshots</c>): the game's screenshots as Spotlight's Screenshots panel finds
/// them (<c>FindScreenshots</c>: the per-game ReShade folder, Steam's, or the folder chosen with Choose folder), newest first,
/// as thumbnails decoded at their shown size (upstream 6ba5d913: never every full file in memory), and a large view with
/// previous / next, copy, delete (to the Trash, as Spotlight's), open and show in folder. New screenshots appear while the
/// overlay is open.
/// </summary>
internal sealed partial class OverlayWindow
{
    private const int ShotPageSize = 24;
    private const double ThumbMinWidth = 300;   // thumbnails grow to fill the column from this width
    private double _thumbAspect = 9.0 / 16;     // height / width: the game monitor's shape (screenshots match it)
    private string? _shotFolder;
    private List<FileInfo> _shots = [];
    private int _shotsShown;
    private int _viewerIndex = -1;              // >= 0 while the large view is open
    private bool _shotsChanged;                 // screenshots changed while the viewer was open: redraw the grid on the way out
    private FileSystemWatcher? _shotWatcher;
    private DispatcherTimer? _shotRefreshTimer;
    private int _shotLoadSeq;                   // newer reads win over older ones still running

    private bool ViewerOpen => _viewerIndex >= 0;

    /// <summary>Fills the Screenshots box: the folder is found and listed in the background, then the box is drawn.</summary>
    private void BuildScreenshotsPanel(DetectedGame game)
    {
        _viewerIndex = -1;
        int seq = ++_shotLoadSeq, openCount = _openCount;
        var vm = Vm;
        UiAfter(Task.Run(() => vm.FindScreenshots(game)), listing =>
        {
            if (seq != _shotLoadSeq || openCount != _openCount || !IsOpen || ViewerOpen) return;
            ShowScreenshots(listing.Folder, listing.Shots.ToList());
            _layoutMode = -1; // the box may have been empty before (not in a column)
            ArrangeDashboard(_body.Bounds.Width);
        });
    }

    private void ShowScreenshots(string? folder, List<FileInfo> shots)
    {
        _shotBox.Children.Clear();
        _shotFolder = folder;
        if (_shotFolder is null)
        {
            _shotBox.Children.Add(MakeCard(Language.L("Screenshots"), SmallText(UiLocalizationService.Text("Ov.NoShotFolder")), name: "OverlayShotsCard"));
            StopShotWatcher();
            return;
        }
        _shots = shots;
        _shotsShown = 0;
        StartShotWatcher(_shotFolder);
        RenderShotGrid();
    }

    private void RenderShotGrid()
    {
        _shotBox.Children.Clear();
        var header = new StackPanel { Spacing = 10 };
        header.Children.Add(BigText(_shots.Count == 0 ? Language.L("No screenshots yet")
            : _shots.Count == 1 ? Language.L("1 screenshot") : Language.L("{0} screenshots", _shots.Count)));
        header.Children.Add(SmallText(_shotFolder ?? ""));
        var openFolder = new Button { Content = Language.L("Open folder"), Classes = { "rhi" }, Height = 40, FontSize = 14, Name = "OverlayShotsOpenFolder",
            VerticalContentAlignment = VerticalAlignment.Center };
        openFolder.Click += (_, _) => OpenInFileManager(_shotFolder!, select: null);
        header.Children.Add(openFolder);
        if (_shots.Count == 0)
            header.Children.Add(SmallText(Language.L("Take one with ReShade's screenshot key (Print Screen by default). It shows up here straight away.")));
        _shotBox.Children.Add(MakeCard(Language.L("Screenshots"), header, name: "OverlayShotsCard"));
        var grid = new AutoFitPanel { MinColumnWidth = ThumbMinWidth, Spacing = 14, Name = "OverlayShotsGrid" };
        _shotBox.Children.Add(grid);
        _shotsShown = 0;
        AddThumbs(grid);
    }

    private void AddThumbs(Panel grid)
    {
        int end = Math.Min(_shots.Count, _shotsShown + ShotPageSize);
        int decode = (int)Math.Ceiling(560 * Math.Max(1, RenderScaling));
        for (int i = _shotsShown; i < end; i++)
        {
            int index = i;
            var file = _shots[i];
            var image = new Image { Stretch = Stretch.UniformToFill };
            var fallback = ThemeResources.Bind(new TextBlock
            {
                Text = Language.L("{0} screenshot", Path.GetExtension(file.Name).ToUpperInvariant().TrimStart('.')), FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsVisible = false,
            }, TextBlock.ForegroundProperty, "RhiNavyMutedTextBrush");
            // Decoded at the thumbnail's size (upstream 6ba5d913: a full decode kept every screenshot file in memory)
            UiAfter(Task.Run(() => DecodeAtWidth(file.FullName, decode)), bitmap =>
            {
                if (bitmap is null) fallback.IsVisible = true;
                else image.Source = bitmap;
            });
            var cell = ThemeResources.Bind(new Grid { Height = ThumbMinWidth * _thumbAspect, ClipToBounds = true }, Panel.BackgroundProperty, "RhiNavyIconButtonBrush");
            // Height follows the width the grid gives it, in the screen's shape
            cell.SizeChanged += (_, e) =>
            {
                double h = Math.Round(e.NewSize.Width * _thumbAspect);
                if (e.NewSize.Width > 0 && Math.Abs(cell.Height - h) > 0.5) cell.Height = h;
            };
            cell.Children.Add(image);
            cell.Children.Add(fallback);
            var btn = new Button
            {
                Content = cell, Padding = default, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch, Name = "OverlayShot" + index,
            };
            ThemeResources.Bind(btn, Button.BorderBrushProperty, "RhiNavyCardBorderBrush");
            Avalonia.Automation.AutomationProperties.SetName(btn, file.Name);
            ToolTip.SetTip(btn, $"{file.Name}\n{file.LastWriteTime:g}");
            btn.Click += (_, _) => OpenViewer(index);
            grid.Children.Add(btn);
        }
        _shotsShown = end;
        // "Show more" sits after the grid, replaced each time
        if (_shotBox.Children.LastOrDefault() is Button oldMore && oldMore.Tag as string == "ShotMore") _shotBox.Children.Remove(oldMore);
        if (_shotsShown < _shots.Count)
        {
            var more = new Button { Content = Language.L("Show more ({0} left)", _shots.Count - _shotsShown), Tag = "ShotMore", Classes = { "rhi" }, Height = 42, FontSize = 15 };
            more.Click += (_, _) => AddThumbs(grid);
            _shotBox.Children.Add(more);
        }
    }

    internal static Bitmap? DecodeAtWidth(string path, int width) => ShotFiles.Decode(path, width, "overlay");

    // ── Large view ────────────────────────────────────────────────────────────

    /// <summary>Shows screenshot <paramref name="index"/> large; <paramref name="focus"/>: the button to keep focus on.</summary>
    private void OpenViewer(int index, string? focus = null)
    {
        if (index < 0 || index >= _shots.Count) return;
        _viewerIndex = index;
        var file = _shots[index];
        _viewerBox.Children.Clear();
        _dash.IsVisible = false;
        _viewerLayer.IsVisible = true;
        double maxHeight = Math.Max(300, (_body.Bounds.Height > 0 ? _body.Bounds.Height : 700) - 110);
        int decode = (int)Math.Ceiling(Math.Max(1280, _body.Bounds.Width) * Math.Max(1, RenderScaling));
        var image = new Image { Stretch = Stretch.Uniform, MaxHeight = maxHeight, HorizontalAlignment = HorizontalAlignment.Left, Name = "OverlayViewerImage" };
        var failed = SmallText(UiLocalizationService.Text("Ov.ShotNotShown"));
        failed.IsVisible = false;
        int seq = _viewerIndex;
        UiAfter(Task.Run(() => DecodeAtWidth(file.FullName, decode)), bitmap =>
        {
            if (_viewerIndex != seq) return;
            if (bitmap is null) failed.IsVisible = true;
            else image.Source = bitmap;
        });
        var bar = new WrapPanel { ItemSpacing = 10, LineSpacing = 10 };
        Button Make(string text, Action click, string name, bool accent = false)
        {
            var b = new Button { Content = text, Classes = { "rhi" }, Height = 42, FontSize = 15, Name = name, VerticalContentAlignment = VerticalAlignment.Center };
            b.Classes.Set("accent", accent);
            b.Click += (_, _) => click();
            bar.Children.Add(b);
            return b;
        }
        Make(Language.L("Back to screenshots"), CloseViewer, "OverlayViewerBack", accent: true);
        var prev = Make(Language.L("Previous"), () => OpenViewer(_viewerIndex - 1, "Previous"), "OverlayViewerPrevious");
        var next = Make(Language.L("Next"), () => OpenViewer(_viewerIndex + 1, "Next"), "OverlayViewerNext");
        prev.IsEnabled = index > 0;
        next.IsEnabled = index < _shots.Count - 1;
        Make(Language.L("Copy"), () => _ = CopyShotAsync(file.FullName), "OverlayViewerCopy");
        Button? delete = null;
        delete = Make(Language.L("Delete"), () =>
        {
            // Second click deletes (to the Trash)
            if (delete!.Tag as string != "Confirm")
            {
                delete.Tag = "Confirm";
                delete.Content = Language.L("Click again to delete");
                return;
            }
            DeleteShot(_viewerIndex);
        }, "OverlayViewerDelete");
        Make(Language.L("Open"), () => OpenShot(file.FullName), "OverlayViewerOpen");
        Make(Language.L("Show in folder"), () => OpenInFileManager(file.DirectoryName ?? "", select: file.FullName), "OverlayViewerShow");
        var info = SmallText(Language.L("{0}  ·  {1:g}  ·  {2} of {3}", file.Name, file.LastWriteTime, index + 1, _shots.Count));
        _viewerBox.Children.Add(bar);
        _viewerBox.Children.Add(info);
        _viewerBox.Children.Add(image);
        _viewerBox.Children.Add(failed);
        _viewerScroller.Offset = default;
        // Keep the controller where it was; at the first / last screenshot the other way is the one left
        Button? target = focus switch
        {
            "Previous" => prev.IsEnabled ? prev : next.IsEnabled ? next : null,
            "Next" => next.IsEnabled ? next : prev.IsEnabled ? prev : null,
            _ => null,
        };
        target ??= bar.Children[0] as Button;
        target?.Focus(_padUsed ? NavigationMethod.Directional : NavigationMethod.Unspecified);
    }

    private void CloseViewer()
    {
        _viewerIndex = -1;
        _viewerBox.Children.Clear();
        _viewerLayer.IsVisible = false;
        _dash.IsVisible = true;
        if (_shotsChanged) { _shotsChanged = false; RenderShotGrid(); }
    }

    /// <summary>Opening the overlay again starts on the dashboard.</summary>
    private void ResetViewer()
    {
        _viewerIndex = -1;
        _shotsChanged = false;
        _viewerBox.Children.Clear();
        _viewerLayer.IsVisible = false;
        _dash.IsVisible = true;
    }

    private void DeleteShot(int index)
    {
        if (index < 0 || index >= _shots.Count) return;
        var path = _shots[index].FullName;
        if (!Vm.TrashScreenshot(path)) return; // the status line says why
        AppLog.Warn("overlay", "Screenshot moved to the Trash: " + Path.GetFileName(path));
        _shots.RemoveAt(index);
        _shotsChanged = true;
        if (_shots.Count == 0) { CloseViewer(); return; }
        OpenViewer(Math.Min(index, _shots.Count - 1));
    }

    /// <summary>The picture and the file (image editors and file managers can paste it), Spotlight's Copy.</summary>
    private Task CopyShotAsync(string path) => ShotFiles.CopyAsync(this, Vm, path);

    private void OpenShot(string path)
    {
        Close(returnToGame: false); // the viewer comes to the front
        if (!LinuxDesktopOpener.TryOpenFile(path, out var error)) Vm.StatusText = UiLocalizationService.Present(error ?? "");
    }

    private void OpenInFileManager(string folder, string? select)
    {
        if (string.IsNullOrEmpty(folder)) return;
        Close(returnToGame: false);
        var opened = select is not null ? LinuxDesktopOpener.TryShowItem(select, out var error) : LinuxDesktopOpener.TryOpenDirectory(folder, out error);
        if (!opened) Vm.StatusText = UiLocalizationService.Present(error ?? "");
    }

    // ── New screenshots while the overlay is open ─────────────────────────────

    private void StartShotWatcher(string folder)
    {
        if (_shotWatcher?.Path is { } p && string.Equals(Path.GetFullPath(p), Path.GetFullPath(folder), StringComparison.Ordinal)) return;
        StopShotWatcher();
        try
        {
            _shotWatcher = new FileSystemWatcher(folder) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName };
            _shotWatcher.Created += (_, _) => Dispatcher.UIThread.Post(QueueShotRefresh);
            _shotWatcher.Deleted += (_, _) => Dispatcher.UIThread.Post(QueueShotRefresh);
            _shotWatcher.Renamed += (_, _) => Dispatcher.UIThread.Post(QueueShotRefresh);
            _shotWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("overlay", "Screenshot folder not watched", ex);
            _shotWatcher = null;
        }
    }

    private void StopShotWatcher()
    {
        if (_shotWatcher is null) return;
        try { _shotWatcher.EnableRaisingEvents = false; _shotWatcher.Dispose(); }
        catch (Exception ex) when (ex is ObjectDisposedException or IOException) { }
        _shotWatcher = null;
    }

    private void QueueShotRefresh()
    {
        if (_shotRefreshTimer is null)
        {
            _shotRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) }; // ReShade is still writing the file
            _shotRefreshTimer.Tick += (_, _) =>
            {
                _shotRefreshTimer.Stop();
                // Only the grid refreshes; the large view keeps what you're looking at
                if (IsOpen && !ViewerOpen && _game?.Game is { } g) BuildScreenshotsPanel(g);
                else if (ViewerOpen) _shotsChanged = true;
            };
        }
        _shotRefreshTimer.Stop();
        _shotRefreshTimer.Start();
    }
}
