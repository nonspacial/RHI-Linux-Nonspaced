using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

/// <summary>
/// Pictures RHI shows from files — covers, banners, achievement icons, screenshots — for Spotlight and the RHI overlay alike
/// (w15/overlay fix round 1, C14: one decode and one screenshot copy for both).
/// </summary>
internal static class ShotFiles
{
    /// <summary>A picture decoded to <paramref name="width"/> pixels wide (never the whole file kept), or null (e.g. an HDR .jxr).</summary>
    public static Bitmap? Decode(string path, int width, string logArea)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Bitmap.DecodeToWidth(stream, width, BitmapInterpolationMode.HighQuality);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            AppLog.Warn(logArea, Path.GetFileName(path) + " not shown", ex);
            return null;
        }
    }

    /// <summary>
    /// Copy to clipboard: the picture and the file (so both image editors and file managers can paste it); the outcome goes to
    /// the status line.
    /// </summary>
    public static async Task CopyAsync(TopLevel top, MainWindowViewModel vm, string path)
    {
        if (top.Clipboard is not { } clipboard) { vm.StatusText = UiLocalizationService.Text("Win.ClipboardUnavailableSession"); return; }
        var item = new DataTransferItem();
        if (await Task.Run(() => Decode(path, 3840, "screenshots")) is { } bitmap) item.SetBitmap(bitmap);
        if (await top.StorageProvider.TryGetFileFromPathAsync(path) is { } storageFile) item.SetFile(storageFile);
        var transfer = new DataTransfer();
        transfer.Add(item);
        await clipboard.SetDataAsync(transfer);
        vm.StatusText = UiLocalizationService.Format("Shots.Copied", Path.GetFileName(path));
    }
}
