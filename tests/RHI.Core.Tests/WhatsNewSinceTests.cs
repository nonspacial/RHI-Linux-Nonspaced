using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;

namespace RHI.Core.Tests;

/// <summary>
/// #326 (upstream 2.9.6): after an update (a beta, or a beta moving to its release) What's New first shows what changed since
/// the version you had, then the full notes; the first start of a newer version says "Updated to RHI …".
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class WhatsNewSinceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "rhi-whats-new-" + Guid.NewGuid().ToString("N"));

    public WhatsNewSinceTests() => UiLocalizationService.Apply("en-US");

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); }
        catch (IOException) { }
    }

    private const string Beta1 = """
        # Changelog

        ## In progress

        ### Updates

        - **Beta updates.** Turn on Get beta updates to try test builds of the next version early.
        - Only one update check runs at a time.

        ## 2.9.4 — 2026-11-17: level with upstream RHI 2.9.4

        - The third upstream level.
        """;

    private const string Beta2 = """
        # Changelog

        ## In progress

        ### Updates

        - **Beta updates.** Turn on Get beta updates in Settings to try test builds of the next version early.
        - Only one update check runs at a time.
        - Every RHI update is checked against its SHA-256 before it is installed.

        ### Data

        - Keep RHI's data in a Data folder beside the AppImage.

        ## 2.9.4 — 2026-11-17: level with upstream RHI 2.9.4

        - The third upstream level.
        """;

    private const string Release = """
        # Changelog

        ## 2.9.6.10 — 2026-12-20: level with upstream RHI 2.9.6.10

        - The fourth upstream level.

        ## Wave 15 — 2026-12-20: upstream RHI 2.9.5 to 2.9.6.10

        ### Updates

        - **Beta updates.** Turn on Get beta updates in Settings to try test builds of the next version early.
        - Only one update check runs at a time.
        - Every RHI update is checked against its SHA-256 before it is installed.

        ### Data

        - Keep RHI's data in a Data folder beside the AppImage.

        ## 2.9.4 — 2026-11-17: level with upstream RHI 2.9.4

        - The third upstream level.
        """;

    [Fact]
    public void ABetaUpdate_ListsOnlyTheNewLines_UnderTheirHeadings_NotTheRewordedOnes()
    {
        var since = new WhatsNewSince(_folder);
        Assert.Null(since.Rotate("2.9.6.10-beta.1", Beta1)); // the first start: nothing to compare with
        Assert.Null(since.Rotate("2.9.6.10-beta.1", Beta1)); // the same version again
        Assert.Equal("2.9.6.10-beta.1", since.Rotate("2.9.6.10-beta.2", Beta2)); // after the update

        var block = since.ChangedSinceBlock("2.9.6.10-beta.2", Beta2);

        Assert.Equal("""
            ### Changed since 2.9.6.10-beta.1

            **Updates**

            - Every RHI update is checked against its SHA-256 before it is installed.

            **Data**

            - Keep RHI's data in a Data folder beside the AppImage.
            """.ReplaceLineEndings("\n"), block);
    }

    [Fact]
    public void AFullRelease_ShowsJustItsNotes_EvenComingFromOneOfItsBetas()
    {
        var since = new WhatsNewSince(_folder);
        since.Rotate("2.9.6.10-beta.2", Beta2);
        Assert.Equal("2.9.6.10-beta.2", since.Rotate("2.9.6.10", Release)); // still an update: "Updated to RHI …"
        Assert.Null(since.ChangedSinceBlock("2.9.6.10", Release)); // upstream: betas only

        since.Rotate("2.9.6.11", Release + "\n- A fix.");
        Assert.Null(since.ChangedSinceBlock("2.9.6.11", Release + "\n- A fix.")); // the full notes are all new anyway
    }

    [Fact]
    public void ADowngrade_IsNotAnUpdate_AndShowsNoBlock()
    {
        var since = new WhatsNewSince(_folder);
        since.Rotate("2.9.6.10-beta.2", Beta2);
        Assert.Null(since.Rotate("2.9.6.10-beta.1", Beta1));
        Assert.Null(since.ChangedSinceBlock("2.9.6.10-beta.1", Beta1));
    }

    [Fact]
    public void WhatsNew_ShowsTheBlockAboveTheNewestNotes_AndNowhereElse()
    {
        var since = new WhatsNewSince(_folder);
        since.Rotate("2.9.6.10-beta.1", Beta1);
        since.Rotate("2.9.6.10-beta.2", Beta2);
        var presenter = new WhatsNewPresenter(Beta2, navHidden: false, fontSize: 14, save: (_, _) => { },
            changedSince: since.ChangedSinceBlock("2.9.6.10-beta.2", Beta2));

        Assert.StartsWith("# Changelog\n\n## In progress\n\n### Changed since 2.9.6.10-beta.1", presenter.Text, StringComparison.Ordinal);
        var rule = presenter.Text.IndexOf("\n---\n", StringComparison.Ordinal);
        Assert.True(rule > 0 && presenter.Text.IndexOf("- Only one update check", StringComparison.Ordinal) > rule); // the full notes follow
        presenter.ShowVersion(1);
        Assert.DoesNotContain("Changed since", presenter.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheFirstStartAfterAnUpdate_SaysUpdatedToRhi()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        fx.Vm.WhatsNew = new WhatsNewSince(_folder);
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "seen.md"), Beta1);
        File.WriteAllText(Path.Combine(_folder, "seen.version"), "0.0.1");

        fx.Vm.NoteRunningVersion(Beta2);

        Assert.Equal("0.0.1", fx.Vm.UpdatedFrom);
        Assert.StartsWith($"Updated to RHI {RHI.Core.RhiProductInfo.Version}.", fx.Vm.StatusText, StringComparison.Ordinal);
    }
}
