using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Views;

namespace RHI.Core.Tests;

/// <summary>
/// #333 (upstream 2.9.6.6, issue #208): Back / Forward through games, Tabs tabs, Spotlight panels and Settings sections; Esc steps
/// out of the page's layers one at a time; the mouse's Back closes a dialog. #389: a component ⚙ goes by the button that was
/// clicked, whatever clicked it (a screen reader or AT-SPI included), and with none to go by opens on the Overview tab.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class NavigationTests
{
    private static readonly DateTime T0 = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
    private static NavEntry Game(string key, string? tab = null, string? panel = null) => new(key, tab, panel);
    private static bool Any(NavEntry _) => true;
    private static bool Differs(NavEntry e, NavEntry? c) => NavRules.ChangesSomething(e, c, MainLayout.Tabs);

    // ---- the history (pure) -----------------------------------------------------------------------------------------

    [Fact]
    public void BackAndForward_RetraceTheSteps_AndANewStepDropsForward()
    {
        var nav = new NavigationHistory<NavEntry>();
        // In Tabs every step has its tab.
        nav.Record(Game("a", "Overview"), T0);
        nav.Record(Game("b", "Overview"), T0.AddSeconds(1));
        nav.Record(Game("b", "Extras"), T0.AddSeconds(2)); // a Tabs tab is a step too
        nav.Record(Game("c", "Extras"), T0.AddSeconds(3));

        Assert.Equal(Game("b", "Extras"), nav.Step(back: true, Any, Differs));
        Assert.Equal(Game("b", "Overview"), nav.Step(back: true, Any, Differs));
        Assert.Equal(Game("b", "Extras"), nav.Step(back: false, Any, Differs));
        Assert.Equal(2, nav.BackCount);

        nav.Record(Game("d"), T0.AddSeconds(4)); // a new place after Back: Forward goes
        Assert.Equal(0, nav.ForwardCount);
        Assert.Null(nav.Step(back: false, Any, Differs));
        Assert.Equal(Game("d"), nav.Current);
    }

    [Fact]
    public void Back_SkipsGamesThatAreGone_AndStepsThatChangeNothing()
    {
        var nav = new NavigationHistory<NavEntry>();
        nav.Record(Game("a"), T0);
        nav.Record(Game("gone"), T0.AddSeconds(1));
        nav.Record(Game("b", "Overview"), T0.AddSeconds(2));
        nav.Record(Game("b"), T0.AddSeconds(3)); // the same game with no tab: nothing to change in Tabs
        nav.Record(Game("b", "Overview"), T0.AddSeconds(4));
        Assert.Equal(Game("a"), nav.Step(back: true, e => e.Game != "gone", Differs));
        Assert.Equal(0, nav.BackCount);
    }

    [Fact]
    public void QuickKeyboardSteps_ReplaceTheCurrentStep_MouseClicksNeverDo()
    {
        var nav = new NavigationHistory<NavEntry>();
        nav.Record(Game("a"), T0);
        var key = T0.AddMilliseconds(100);
        nav.NoteKeyNavigation(key);
        Assert.True(nav.IsQuickKeyStep(key.AddMilliseconds(100), fromNoGame: false));
        nav.Record(Game("b"), key.AddMilliseconds(100), replaces: true);
        Assert.Equal(0, nav.BackCount); // "a" was replaced, not kept
        Assert.False(nav.IsQuickKeyStep(T0.AddSeconds(5), fromNoGame: false)); // too long since the last key
        Assert.True(nav.IsQuickKeyStep(T0.AddSeconds(5), fromNoGame: true)); // from no game at all
    }

    [Fact]
    public void AClickRightAfterAnArrowKey_IsAStepOfItsOwn()
    {
        // Round 1 S5: an arrow key, then a click within 600 ms: both places stay in Back.
        var nav = new NavigationHistory<NavEntry>();
        nav.Record(Game("a"), T0);
        nav.NoteKeyNavigation(T0.AddMilliseconds(100));
        nav.Record(Game("b"), T0.AddMilliseconds(150), replaces: nav.IsQuickKeyStep(T0.AddMilliseconds(150), fromNoGame: false));
        nav.NotePointer();
        var click = T0.AddMilliseconds(300);
        Assert.False(nav.IsQuickKeyStep(click, fromNoGame: false));
        nav.Record(Game("c"), click, replaces: nav.IsQuickKeyStep(click, fromNoGame: false));
        Assert.Equal(Game("c"), nav.Current);
        Assert.Equal(1, nav.BackCount); // "b" (the arrow's place, which replaced "a"), kept for the click
        Assert.Equal(Game("b"), nav.Step(back: true, Any, (e, c) => NavRules.ChangesSomething(e, c, MainLayout.Classic)));
    }

    [Fact]
    public void TheHistory_KeepsFiftySteps_AndAPassingLayerDropsForward()
    {
        var nav = new NavigationHistory<NavEntry>();
        for (var i = 0; i < 60; i++) nav.Record(Game("g" + i), T0.AddSeconds(i));
        Assert.Equal(NavigationHistory<NavEntry>.MaxSteps, nav.BackCount);
        nav.Step(back: true, Any, Differs);
        Assert.Equal(1, nav.ForwardCount);
        nav.DropForward(); // a ⚙ opened on the page
        Assert.Null(nav.Step(back: false, Any, Differs));
    }

    [Fact]
    public void WhatAStepChanges_DependsOnTheLayout()
    {
        Assert.False(NavRules.ChangesSomething(Game("a", "Extras"), Game("a", "Overview"), MainLayout.Classic)); // Classic+ has no tabs
        Assert.True(NavRules.ChangesSomething(Game("a", "Extras"), Game("a", "Overview"), MainLayout.Tabs));
        Assert.True(NavRules.ChangesSomething(Game("a", null, "Screenshots"), Game("a"), MainLayout.Spotlight));
        Assert.True(NavRules.ChangesSomething(Game("A"), Game("b"), MainLayout.Classic));
        Assert.False(NavRules.ChangesSomething(Game("A"), Game("a"), MainLayout.Classic)); // game keys ignore case
        Assert.False(NavRules.IsRecordablePanel(SpotlightPresenter.ArtworkPickerKey));
        Assert.True(NavRules.IsRecordablePanel(SpotlightPresenter.ScreenshotsKey));
    }

    [Theory]
    [InlineData(true, true, true, true, InPageLayer.Editing)]
    [InlineData(false, true, true, true, InPageLayer.InlineCog)]
    [InlineData(false, false, true, true, InPageLayer.PanelCog)]
    [InlineData(false, false, false, true, InPageLayer.Panel)]
    [InlineData(false, false, false, false, InPageLayer.None)]
    public void Esc_ClosesOneLayerAtATime_InUpstreamsOrder(bool editing, bool inlineCog, bool panelCog, bool panel, InPageLayer closed)
        => Assert.Equal(closed, EscapeOrder.Next(editing, inlineCog, panelCog, panel));

    // A game page whose layers are open as given; it records what was closed.
    private sealed class Page(bool editing, bool inlineCog, bool panelCog, bool panel) : IInPageLayers
    {
        public readonly List<InPageLayer> Closed = [];
        public bool Editing { get; private set; } = editing;
        public bool InlineCogOpen { get; private set; } = inlineCog;
        public bool PanelCogOpen { get; private set; } = panelCog;
        public bool PanelOpen { get; private set; } = panel;
        public void EditBack() { Editing = false; Closed.Add(InPageLayer.Editing); }
        public void CloseInlineCog() { InlineCogOpen = false; Closed.Add(InPageLayer.InlineCog); }
        public void ClosePanelCog() { PanelCogOpen = false; Closed.Add(InPageLayer.PanelCog); }
        public void ClosePanel() { PanelOpen = false; Closed.Add(InPageLayer.Panel); }
    }

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(false, true, true, true)]
    [InlineData(false, false, true, true)]
    [InlineData(false, false, false, true)]
    [InlineData(false, false, false, false)]
    public void ThePadsB_ClosesTheSameLayersAsEsc_OneAtATime_ThenGoesBackToTheCovers(bool editing, bool inlineCog, bool panelCog, bool panel)
    {
        // Round 1 C7, council r1: Esc, mouse Back and the controller's B go through one closer (MainWindow's layers)
        var (esc, pad) = (new Page(editing, inlineCog, panelCog, panel), new Page(editing, inlineCog, panelCog, panel));
        var covers = 0;
        while (InPageCloser.Close(esc)) { }
        for (var presses = 0; presses < 5; presses++) InPageCloser.PadBack(pad, () => covers++);

        Assert.Equal(esc.Closed, pad.Closed); // the same layers in the same order
        Assert.Equal(5 - esc.Closed.Count, covers); // once nothing is open, B goes to the covers
        Assert.Equal(EscapeOrder.Next(editing, inlineCog, panelCog, panel), esc.Closed.FirstOrDefault());
    }

    // ---- Settings' sections (headless) -----------------------------------------------------------------------------------

    [Fact]
    public async Task Settings_BackAndForward_StepThroughTheSectionsJumpedTo()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var dialog = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null)) { LastSection = "General" };
        var view = new RHI.Desktop.Views.Dialogs.SettingsDialogView { DataContext = dialog };
        void Jump(string key) => view.GetLogicalDescendants().OfType<Button>().First(b => b.Name == "SettingsNav" + key).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Jump("General");
        Jump("ReShade");
        Jump("Tools");
        Assert.Equal("Tools", view.CurrentSection);
        Assert.True(view.StepSection(back: true));
        Assert.Equal("ReShade", view.CurrentSection);
        Assert.True(view.StepSection(back: true));
        Assert.Equal("General", view.CurrentSection);
        Assert.False(view.StepSection(back: true)); // nothing further back: Back closes Settings
        Assert.True(view.StepSection(back: false));
        Assert.Equal("ReShade", view.CurrentSection);
        Jump("Launch");
        Assert.False(view.StepSection(back: false)); // a jump after Back drops Forward
    }

    [Fact]
    public void MouseBack_DismissesADialog_UnlessTheDialogUsedIt()
    {
        var back = new PointerPointProperties(RawInputModifiers.XButton1MouseButton, PointerUpdateKind.XButton1Pressed);
        var left = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
        Assert.True(DialogDismiss.IsDismissPress(back, handled: false));
        Assert.False(DialogDismiss.IsDismissPress(back, handled: true)); // Settings stepped a section back instead
        Assert.False(DialogDismiss.IsDismissPress(left, handled: false));
    }

    // ---- #389 --------------------------------------------------------------------------------------------------------

    [Fact]
    public void AButtonInvokedByAScreenReader_IsReported_BeforeItsOwnClickHandlersRun()
    {
        InvokedButtons.Watch();
        var gear = new Button { Content = "⚙", Name = "ExtrasGear" };
        var order = new List<string>();
        void Seen(Control b) { if (ReferenceEquals(b, gear)) order.Add("reported"); }
        gear.Click += (_, _) => order.Add("own handler"); // where the ⚙ is shown
        InvokedButtons.Clicked += Seen;
        try
        {
            // AT-SPI and screen readers press a button through its automation peer: no pointer, no key.
            var peer = ControlAutomationPeer.CreatePeerForElement(gear);
            Assert.NotNull(peer.GetProvider<IInvokeProvider>());
            peer.GetProvider<IInvokeProvider>()!.Invoke();
        }
        finally { InvokedButtons.Clicked -= Seen; }
        Assert.Equal(["reported", "own handler"], order);
    }

    [Fact]
    public void AGearOpenedFromAMenu_AfterAnotherButtonWasClicked_GoesToOverview_NotUnderThatButton()
    {
        // Round 1 C4: a button in Extras (Install), then the ⚙ opened from a menu item within 5 s: no ⚙ button opened it.
        InvokedButtons.Watch();
        var tracker = new CogOpenerTracker();
        void Note(Control c) => tracker.Note(c, DateTime.UtcNow);
        InvokedButtons.Clicked += Note;
        try
        {
            var install = new Button { Content = "Install", Name = "ExtrasInstall" };
            install.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            new MenuItem { Header = "Settings…" }.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Null(tracker.Take(DateTime.UtcNow));
            Assert.Equal(GamePageSections.Overview, MainWindow.FallbackTab(GamePageSections.Extras));

            var gear = new Button { Content = "⚙", Name = "ExtrasGear" };
            gear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Same(gear, tracker.Take(DateTime.UtcNow)); // its own ⚙ button
            Assert.Null(tracker.Take(DateTime.UtcNow)); // taken once
            gear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            new MenuItem { Header = "Copy" }.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); // a menu after the ⚙ click
            Assert.Null(tracker.Take(DateTime.UtcNow));
            gear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(tracker.Take(DateTime.UtcNow + CogOpenerTracker.Fresh)); // too long ago
        }
        finally { InvokedButtons.Clicked -= Note; }
    }

    [Fact]
    public void AGearWithNoButtonToGoBy_OpensOnTheOverviewTab()
    {
        Assert.Equal(GamePageSections.Overview, MainWindow.FallbackTab(GamePageSections.Extras));
        Assert.Null(MainWindow.FallbackTab(GamePageSections.Overview)); // already showing
    }
}
