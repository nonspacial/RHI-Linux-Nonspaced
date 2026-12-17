using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Views;

namespace RHI.Core.Tests;

/// <summary>
/// w14/ui-settings (#297; upstream 2.8.9/2.9.0 <c>CogDialog</c>, end state 2.9.4): the one layout every component ⚙ uses —
/// cards, the setting name left with the option beside it and the explanation under it, the compact two-per-row grid, the
/// status line inside the ⚙, save-on-change dropdowns that go back when refused, "no settings" for an empty ⚙, Open-file
/// buttons, and Close (Apply / Cancel only for slider dialogs).
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class CogDialogLayoutTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rhi-cog-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly Func<string, (bool, string?)> _opener = ComponentFileButton.Open;

    public CogDialogLayoutTests() => UiLocalizationService.Apply("en-US");

    public void Dispose()
    {
        ComponentFileButton.Open = _opener;
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    internal static IEnumerable<T> All<T>(Control root) => root.GetLogicalDescendants().OfType<T>();

    internal static IEnumerable<string> Texts(Control root) => All<TextBlock>(root).Where(t => t.IsVisible).Select(t => t.Text ?? "");

    internal static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [Fact]
    public void ADropdown_SavesTheMomentItChanges_AndARefusedOrFailedSave_GoesBack_WithTheMessageInsideTheCog()
    {
        var cog = new CogDialog("Display Commander");
        var calls = new List<int>();
        var answer = true;
        var combo = cog.AddCombo("Window Mode", "How the window is shown.", ["No changes", "Borderless", "Windowed"], 0, i =>
        {
            calls.Add(i);
            if (i == 2) throw new IOException("disk full");
            cog.SetResult(answer, answer ? $"Window Mode: {i}." : "Refused.");
            return answer;
        });
        cog.Prepare();
        Assert.Empty(calls); // nothing is written while the ⚙ is built

        combo.SelectedIndex = 1;
        Assert.Equal([1], calls);
        Assert.Equal(1, combo.SelectedIndex);
        Assert.Equal("Window Mode: 1.", cog.StatusText);
        Assert.Equal(CogStatusKind.Success, cog.StatusKind);

        answer = false;
        combo.SelectedIndex = 0;
        Assert.Equal(1, combo.SelectedIndex); // refused: back to what is saved
        Assert.Equal(CogStatusKind.Error, cog.StatusKind);

        combo.SelectedIndex = 2;
        Assert.Equal(1, combo.SelectedIndex);
        Assert.Equal("Couldn't change Window Mode: disk full", cog.StatusText);
        Assert.Equal([1, 0, 2], calls);

        // The status line is the ⚙'s own last line, inside the scrolling body.
        var status = Assert.IsType<TextBlock>(cog.Body.Children[^1]);
        Assert.True(status.IsVisible);
        Assert.Equal("Couldn't change Window Mode: disk full", status.Text);
        Assert.Contains("error", status.Classes);
    }

    [Fact]
    public void AnOpenFileButton_IsDisabledWhileTheFileIsMissing_OpensIt_AndAFailureShowsInsideTheCog()
    {
        var ini = Path.Combine(_root, "relimiter.ini");
        var cog = new CogDialog("ReLimiter");
        var missing = cog.MakeOpenFileButton("Open relimiter.ini", ini);
        Assert.False(missing.IsEnabled);
        Assert.Contains("secondary", missing.Classes);

        File.WriteAllText(ini, "[FrameLimiter]\n");
        var opened = new List<string>();
        ComponentFileButton.Open = path => { opened.Add(path); return (opened.Count == 1, "No supported desktop opener could be started."); };
        var open = cog.MakeOpenFileButton("Open relimiter.ini", ini);
        Assert.True(open.IsEnabled);
        Assert.Equal(ini, ToolTip.GetTip(open));
        Click(open);
        Assert.Equal([ini], opened);
        Assert.Equal("", cog.StatusText);

        Click(open);
        Assert.Equal(CogStatusKind.Error, cog.StatusKind);
        Assert.Equal(UiLocalizationService.Present("No supported desktop opener could be started."), cog.StatusText);

        File.Delete(ini);
        Click(open);
        Assert.Equal("relimiter.ini wasn't found.", cog.StatusText);
    }
}
