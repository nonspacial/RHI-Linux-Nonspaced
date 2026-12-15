using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using RHI.Desktop.Diagnostics;

namespace RHI.Desktop.Views;

/// <summary>#331: the ReShade ⚙'s Shaders and addons (upstream 2.9.6): the game's shader packs and the full manager.</summary>
public sealed partial class ReShadeShadersView : UserControl
{
    public ReShadeShadersView() => AvaloniaXamlLoader.Load(this);

    /// <summary>Opens the game's shader and add-on manager (the window's dialog).</summary>
    public Func<Task>? OpenManager { get; init; }

    private void ShaderManager_Click(object? sender, RoutedEventArgs e)
    {
        if (OpenManager is { } open) UiExceptionGuard.Forget(open(), "reshade-shaders");
    }
}
