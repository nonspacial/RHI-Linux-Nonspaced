using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;

namespace RHI.Desktop.ViewModels;

// w15/settings-ui-rest (#334, upstream 2.9.6.10 DetailLayoutHost.Header): the Tabs / Spotlight header's own texts.
public partial class MainWindowViewModel
{
    private FolderSizeLine? _folderSize;

    /// <summary>The game folder's size after its path (Tabs and Spotlight only; Classic+ has no such line, so nothing is read).</summary>
    public FolderSizeLine FolderSize => _folderSize ??= new FolderSizeLine();

    private void RefreshFolderSize()
    {
        var folder = Layout.UsesTabsChrome && SelectedGame is { FolderMissing: false, GameRootNotAllowed: false } game ? game.InstallPath : null;
        UiExceptionGuard.Forget(FolderSize.ShowAsync(folder), "FolderSize");
    }

    /// <summary>The header's Tune button: "Tune game" until the game is tuned (upstream 2.9.6.10), else Tuned / Working.</summary>
    public string TuneHeaderText => _tuneWorking || SelectedGameTuned ? TuneButtonText : Language.L("Tune game");
}
