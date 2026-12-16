using CommunityToolkit.Mvvm.ComponentModel;
using RHI.Core.Services;
using RHI.Desktop.Localization;

namespace RHI.Desktop.ViewModels;

/// <summary>
/// #334 (upstream 2.9.6.10 DetailLayoutHost.FolderSize): the size of the whole game folder after the install path in the Tabs /
/// Spotlight header, "  ·  12.3 GB". A size measured in the last 10 minutes shows at once; otherwise it is measured in the
/// background a moment after the game is shown (not for every game on the way while scrolling the list), and the measuring
/// stops when another game is shown. UI thread only.
/// </summary>
public sealed partial class FolderSizeLine(Func<TimeSpan, CancellationToken, Task>? delay = null, Func<string, CancellationToken, long?>? measure = null) : ObservableObject
{
    public static readonly TimeSpan Wait = TimeSpan.FromMilliseconds(400);

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    private readonly Func<string, CancellationToken, long?> _measure = measure ?? GameFolderSize.Measure;
    private CancellationTokenSource? _measuring;
    private string? _folder;

    /// <summary>"  ·  12.3 GB", or "" while unknown.</summary>
    [ObservableProperty] private string _text = "";
    [ObservableProperty] private string? _tip;

    /// <summary>Shows <paramref name="folder"/>'s size (null: no game, or a layout without the header). Completes when measured.</summary>
    public async Task ShowAsync(string? folder)
    {
        if (string.Equals(folder, _folder, StringComparison.Ordinal)) return; // already shown or being measured
        _measuring?.Cancel();
        _measuring = null;
        _folder = folder;
        if (string.IsNullOrWhiteSpace(folder)) { Set(null, null); return; }
        var known = GameFolderSize.Known(folder, out var fresh);
        Set(folder, known);
        if (fresh) return;
        var cancel = _measuring = new CancellationTokenSource();
        try
        {
            await _delay(Wait, cancel.Token);
            var size = await Task.Run(() => _measure(folder, cancel.Token), cancel.Token);
            if (!cancel.IsCancellationRequested && size is not null) Set(folder, size);
        }
        catch (OperationCanceledException) { } // another game is shown
        finally
        {
            if (ReferenceEquals(_measuring, cancel)) _measuring = null;
        }
    }

    private void Set(string? folder, long? bytes)
    {
        Text = bytes is { } b ? "  ·  " + GameFolderSize.Format(b) : "";
        Tip = bytes is null || folder is null ? null : Language.L("Size of the whole game folder: {0}", folder);
    }
}
