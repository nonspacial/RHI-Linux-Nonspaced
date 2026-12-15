using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace RHI.Desktop.Views;

/// <summary>#331: the game ⚙'s groups (Game, Launching, Overlay and display, Reset); see <see cref="GameSettingsView"/>.</summary>
public sealed partial class GameSettingsGroups : UserControl
{
    public GameSettingsGroups() => AvaloniaXamlLoader.Load(this);

    /// <summary>The group's row list (its heading first): Game, Launching, Overlay and display or Reset.</summary>
    internal StackPanel Group(string name) => this.FindControl<StackPanel>(name) ?? throw new InvalidOperationException(name);

    internal T Named<T>(string name) where T : Control => this.FindControl<T>(name) ?? throw new InvalidOperationException(name);
}
