namespace RHI.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    private ReLimiterVersionPresenter? _relimiterVersion;
    private BfiPresenterPresenter? _bfi;

    /// <summary>#360: BFI Presenter's row in Extras › Motion Clarity.</summary>
    public BfiPresenterPresenter Bfi => _bfi ??= new BfiPresenterPresenter(_managedComponents);

    /// <summary>#359: the ReLimiter ⚙'s Version section.</summary>
    public ReLimiterVersionPresenter ReLimiterVersion => _relimiterVersion ??= new ReLimiterVersionPresenter(this, _managedComponents);
}
