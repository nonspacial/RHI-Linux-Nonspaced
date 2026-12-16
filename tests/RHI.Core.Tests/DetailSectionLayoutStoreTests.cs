using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

public sealed class DetailSectionLayoutStoreTests
{
    [Fact]
    public void Load_MissingFileUsesCompleteDefaultOrder()
    {
        using var temp = new TempDir();
        var store = new DetailSectionLayoutStore(Path.Combine(temp.Path, "ui-settings.json"));

        var settings = store.Load();

        Assert.Empty(settings.CollapsedSections);
        Assert.Equal(DetailSectionLayoutStore.DefaultSectionOrder, settings.SectionOrder);
    }

    [Fact]
    public void SaveAndLoad_PersistsCollapsedAndCustomOrder()
    {
        using var temp = new TempDir();
        var path = Path.Combine(temp.Path, "ui-settings.json");
        var store = new DetailSectionLayoutStore(path);
        // w14/layouts-a (#304): upstream's seven sections.
        var expectedOrder = new[]
        {
            "Extras",
            "Experimental", // #367
            "Management",
            "ManagedComponents",
            "DlssStreamline",
            "DriverSettings",
            "NeuralRendering"
        };

        store.Save(new DetailSectionLayoutSettings
        {
            CollapsedSections = ["NeuralRendering", "Extras"],
            SectionOrder = [.. expectedOrder]
        });

        var loaded = store.Load();
        Assert.Equal(new[] { "NeuralRendering", "Extras" }, loaded.CollapsedSections);
        Assert.Equal(expectedOrder, loaded.SectionOrder);
    }

    [Fact]
    public void Normalize_DropsUnknownsAndDuplicatesAndAppendsMissingSections()
    {
        var normalized = DetailSectionLayoutStore.Normalize(new DetailSectionLayoutSettings
        {
            CollapsedSections = ["extras", "Unknown", "EXTRAS", "Runtime"],
            SectionOrder = ["extras", "Unknown", "runtime", "EXTRAS"]
        });

        Assert.Equal(new[] { "Extras" }, normalized.CollapsedSections); // #331: Game Overrides ("Runtime") is gone
        // w14/layouts-a (#304): a missing section goes after the nearest section upstream's order puts before it.
        Assert.Equal(
            new[] { "ManagedComponents", "NeuralRendering", "DlssStreamline", "DriverSettings", "Experimental", "Management", "Extras" },
            normalized.SectionOrder);
    }

    /// <summary>#367 (upstream DetailSectionOrderTests): Experimental is just before Management, wherever Management was dragged.</summary>
    [Fact]
    public void Experimental_IsJustBeforeManagement_InTheDefaultAndInASavedOrderWithoutIt_AndASavedPlaceIsKept()
    {
        var order = DetailSectionLayoutStore.DefaultSectionOrder.ToList();
        Assert.Equal(order.IndexOf("Management") - 1, order.IndexOf("Experimental"));

        var saved = DetailSectionLayoutStore.Normalize(new DetailSectionLayoutSettings
        {
            SectionOrder = ["Extras", "Management", "ManagedComponents", "NeuralRendering", "DlssStreamline", "DriverSettings"]
        });
        Assert.Equal(["Extras", "Experimental", "Management", "ManagedComponents", "NeuralRendering", "DlssStreamline", "DriverSettings"], saved.SectionOrder);

        var kept = DetailSectionLayoutStore.Normalize(new DetailSectionLayoutSettings
        {
            SectionOrder = ["Experimental", "ManagedComponents", "NeuralRendering", "DlssStreamline", "DriverSettings", "Management", "Extras"],
            CollapsedSections = ["Experimental"]
        });
        Assert.Equal("Experimental", kept.SectionOrder[0]);
        Assert.Equal(7, kept.SectionOrder.Count);
        Assert.Equal(["Experimental"], kept.CollapsedSections);
    }

    [Fact]
    public void Load_CorruptJsonFallsBackToDefaults()
    {
        using var temp = new TempDir();
        var path = Path.Combine(temp.Path, "ui-settings.json");
        File.WriteAllText(path, "{ definitely-not-json");
        var store = new DetailSectionLayoutStore(path);

        var loaded = store.Load();

        Assert.Empty(loaded.CollapsedSections);
        Assert.Equal(DetailSectionLayoutStore.DefaultSectionOrder, loaded.SectionOrder);
    }

    private sealed class TempDir : IDisposable
    {
        public TempDir()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rhi-layout-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { }
        }
    }
}
