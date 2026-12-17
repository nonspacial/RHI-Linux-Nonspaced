using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using System.Windows.Input;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

public sealed class LocalizationAndFeederDefaultsTests
{

    [Theory]
    [InlineData("pt-BR", "This legacy platform message is still available but has not been mapped for localization yet.")]
    [InlineData("en-US", "Esta mensagem antiga do componente ainda não possui tradução para a interface selecionada.")]
    public void Localization_PresentationBoundary_FailsClosedInsteadOfMixingLanguages(string language, string source)
        => Assert.Equal(UiLocalizationService.UnlocalizedFallbackFor(language), UiLocalizationService.PresentFor(language, source));

    [Fact]
    public void Streamline_ComponentRow_IsInformational_NotInstallable()
    {
        UiLocalizationService.Apply("en-US");
        var component = new ManagedComponent
        {
            Kind = ManagedComponentKind.Streamline,
            DisplayName = "Streamline",
            Availability = ComponentAvailability.Available,
            ActionAllowed = false
        };

        var row = new ComponentRowViewModel(component, new NoOpCommand());

        Assert.False(row.HasAction);
        Assert.Equal(string.Empty, row.Action);
        Assert.Equal("Streamline — Update", row.Name);
        Assert.Equal("Not detected", row.Status);
        Assert.Contains("Native Streamline was not detected", row.Note, StringComparison.Ordinal);
        Assert.Contains("does not create a native integration", row.Note, StringComparison.Ordinal);
        Assert.Contains("OptiScaler Nightly/DLSS NR", row.Note, StringComparison.Ordinal);
    }

    private sealed class NoOpCommand : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) { }
    }
}
