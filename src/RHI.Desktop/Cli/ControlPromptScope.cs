using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Cli;

/// <summary>
/// #329: an rhi-cli request's answer to the questions an install asks first (manifest warnings, notices, the Control UE
/// dialog, DX9 HDR and F5 confirmations). While a request runs, the view model's confirmation hooks hand the question
/// here instead of opening a dialog: without <c>--force</c> it is declined and recorded, so the request replies
/// <c>needs_confirmation</c> with RHI's question; with <c>--force</c> it is accepted. The scope is async-local: a click in
/// RHI's window at the same moment still gets the real dialog.
/// </summary>
internal sealed class ControlPromptScope : IDisposable
{
    private static readonly AsyncLocal<ControlPromptScope?> s_current = new();

    private readonly ControlPromptScope? _previous;
    private readonly List<string> _asked = [];

    private ControlPromptScope(bool force, bool includeDismissed)
    {
        Force = force;
        IncludeDismissed = includeDismissed;
        _previous = s_current.Value;
        s_current.Value = this;
    }

    /// <summary>The scope of the request running in this async flow, or null (RHI's own windows ask).</summary>
    public static ControlPromptScope? Current => s_current.Value;

    public static ControlPromptScope Begin(bool force, bool includeDismissed = false) => new(force, includeDismissed);

    public bool Force { get; }

    /// <summary>
    /// A notice dismissed with "Don't show this again" is recorded too (w15/tune S22: what Tune's questions cover doesn't
    /// change when the user ticks the box on one of them).
    /// </summary>
    public bool IncludeDismissed { get; }

    /// <summary>The questions RHI would have asked (title: text), in order.</summary>
    public IReadOnlyList<string> Asked => _asked;

    public Func<string, string, string, Task<bool>> Confirm => (title, message, _) => Answer(title, message);

    public Func<DismissibleNotice, Task<DismissibleNoticeAnswer>> ConfirmDismissible => async notice =>
        new DismissibleNoticeAnswer(await Answer(notice.Title, string.Join(" ", notice.Paragraphs)), DontShowAgain: false);

    /// <summary>The Control UE dialog: accepted as a plain confirmation (no OptiScaler FG), as without a window.</summary>
    public Func<ControlUeInstallDialogModel, Task<bool>> ConfirmControlUe => model => Answer(model.Title, model.Warning);

    public Func<string, IReadOnlyList<InstallWarningSection>, string, Task<bool>> ConfirmInstallWarning => (title, sections, _) =>
        Answer(title, string.Join(" ", sections.Select(s => (s.Heading is null ? "" : s.Heading + ": ") + s.Warning.Text)));

    /// <summary>Edit game's "move the installed mods too?" question: the request's --move-mods / --force answers it.</summary>
    public Func<MainWindowViewModel.FolderMovePrompt, Task<bool>> ConfirmFolderMove => prompt => Answer(prompt.Title, prompt.Message);

    private Task<bool> Answer(string title, string message)
    {
        // A text that already opens with its title (RTX Encore's closed-source notice) is asked once, not "title: title: …".
        _asked.Add(string.IsNullOrWhiteSpace(message) ? title
                   : message.StartsWith(title, StringComparison.Ordinal) ? message
                   : $"{title}: {message}");
        return Task.FromResult(Force);
    }

    public void Dispose() => s_current.Value = _previous;
}
