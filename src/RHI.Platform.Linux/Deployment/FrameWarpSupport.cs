namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// w15/experimental (#367): FrameWarp (xPoiler/Reshade-Asynchronous-Reprojection, XPAR; upstream 2.9.6 <c>FrameWarpService</c>)
/// is listed in Experimental but not installed: its add-on hands every frame to <c>FrameWarpPresenter.exe</c>, which
/// presents through a DirectComposition swap chain (renderer.cpp: <c>CreateSwapChainForComposition</c>, then
/// <c>DCompositionCreateDevice</c>; a failure ends the presenter with "DirectComposition setup", no fallback). Wine's and
/// Proton's dcomp.dll answer <c>DCompositionCreateDevice</c> with E_NOTIMPL (0x80004001), checked 2026-12-16 with
/// GE-Proton11-18; Proton Experimental 11.0 ships the same stub. A row stays so Windows users find it where they expect it.
/// </summary>
public static class FrameWarpSupport
{
    public const string Name = "FrameWarp";
    public const string RepositoryUrl = "https://github.com/xPoiler/Reshade-Asynchronous-Reprojection";
    public const string Addon64 = "FrameWarp.addon64";

    /// <summary>The row's note and every install refusal.</summary>
    public const string NotOnProtonMessage =
        "FrameWarp does not run under Proton yet: its presenter needs Windows' DirectComposition, which Wine doesn't have yet.";
}
