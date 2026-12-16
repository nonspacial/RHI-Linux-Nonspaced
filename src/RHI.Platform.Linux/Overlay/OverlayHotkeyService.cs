using RHI.Core.Services;

namespace RHI.Platform.Linux.Overlay;

/// <summary>
/// w15/overlay (#315, upstream <c>OverlayHotkeyService</c>: RegisterHotKey on RHI's window): the overlay's desktop-wide key.
/// The GlobalShortcuts portal first; KGlobalAccel when the portal is missing or could not open a session (no app id for RHI:
/// its desktop file not installed). When the portal said no (the user declined its dialog, or the desktop bound no key)
/// KGlobalAccel is not tried: that would go round the desktop's answer. Neither there (gamescope, other desktops): the key
/// is refused with that reason and the controller chord still opens the overlay. Calls are one at a time.
/// </summary>
public sealed class OverlayHotkeyService : IAsyncDisposable
{
    private readonly IReadOnlyList<IShortcutBackend> _backends;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IShortcutBackend? _active;

    public OverlayHotkeyService(params IShortcutBackend[] backends)
    {
        _backends = backends;
        foreach (var backend in backends) backend.Pressed += () => { if (ReferenceEquals(backend, _active)) Pressed?.Invoke(); };
    }

    /// <summary>The portal and KGlobalAccel, with the names the desktop's shortcut settings show.</summary>
    public static OverlayHotkeyService ForDesktop(string appId, string appName, string keyDescription)
        => new(new PortalShortcuts(appId, keyDescription), new KGlobalAccelShortcuts(appName, keyDescription)) { KeyOwner = OverlayKeyOwner.ForSession() };

    /// <summary>
    /// The session's one-key name (Sol round 2, S12; round 3, S16): owned while this RHI holds the key, through either backend
    /// (the portal's key on Plasma is the same KGlobalAccel action). Null: not coordinated (tests).
    /// </summary>
    public OverlayKeyOwner? KeyOwner
    {
        get => _keyOwner;
        init
        {
            _keyOwner = value;
            if (value is not null) value.Lost += () => _ = LoseKeyAsync();
        }
    }

    private readonly OverlayKeyOwner? _keyOwner;

    /// <summary>The key was let go because its session name was lost (thread-pool thread).</summary>
    public event Action? KeyLost;

    // Sol round 4 (S19): the name went (its connection dropped, NameLost): the key is no longer this RHI's to hold. One at a
    // time with binding and the clean-up.
    private async Task LoseKeyAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_active is null) return;
            await ReleaseCoreAsync().ConfigureAwait(false);
        }
        finally { _gate.Release(); }
        KeyLost?.Invoke();
    }

    /// <summary>The key was pressed (thread-pool thread).</summary>
    public event Action? Pressed;

    /// <summary>The last answer (null before the first).</summary>
    public ShortcutResult? Last { get; private set; }

    /// <summary>Whether the key is held now.</summary>
    public bool Held => Last?.Held == true && _active is not null;

    /// <summary>The GlobalShortcuts portal backend, when there is one (Settings opens the desktop's shortcut settings through it).</summary>
    public PortalShortcuts? Portal => _backends.OfType<PortalShortcuts>().FirstOrDefault();

    /// <summary>The backend holding the key, or null.</summary>
    public IShortcutBackend? Active => _active;

    /// <summary>
    /// Takes <paramref name="key"/>, letting go of any key held before. Throws OperationCanceledException when
    /// <paramref name="cancel"/> fires first; then no backend holds the key.
    /// </summary>
    public async Task<ShortcutResult> RegisterAsync(OverlayKey? key, CancellationToken cancel = default)
    {
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            await ReleaseCoreAsync().ConfigureAwait(false);
            if (key is not { } k || !k.HasModifier) return Last = ShortcutResult.Refused(ShortcutRefusal.NotAKey, ShortcutVia.None);
            if (KeyOwner is { } owner && !await owner.TryOwnAsync().ConfigureAwait(false))
            {
                AppLog.Warn("overlay", "Another RHI in this desktop session holds the overlay key; not taken");
                return Last = ShortcutResult.Refused(ShortcutRefusal.Taken, ShortcutVia.None);
            }
            try { return Last = await BindAnyAsync(k, cancel).ConfigureAwait(false); }
            finally { if (_active is null && KeyOwner is { } keyOwner) await keyOwner.ReleaseAsync().ConfigureAwait(false); } // not held: another RHI may
        }
        finally { _gate.Release(); }
    }

    private async Task<ShortcutResult> BindAnyAsync(OverlayKey k, CancellationToken cancel)
    {
        ShortcutResult? last = null;
        foreach (var backend in _backends)
        {
            bool available;
            try { available = await backend.AvailableAsync(cancel).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                AppLog.Warn("overlay", $"Could not ask {backend.Via} for the overlay key", ex);
                continue;
            }
            if (!available) continue;
            var result = await backend.BindAsync(k, cancel).ConfigureAwait(false);
            if (cancel.IsCancellationRequested)
            {
                // Cancelled (the overlay turned off, another key chosen) while a backend was asked: nothing stays bound,
                // and the next backend is not tried.
                if (result.Held) await backend.ReleaseAsync().ConfigureAwait(false);
                Last = ShortcutResult.Refused(ShortcutRefusal.Failed, backend.Via);
                cancel.ThrowIfCancellationRequested();
            }
            if (result.Held)
            {
                _active = backend;
                return result;
            }
            last = result;
            if (result.Refusal is ShortcutRefusal.Taken or ShortcutRefusal.Declined) return result;
        }
        return last ?? ShortcutResult.Refused(ShortcutRefusal.NoDesktopSupport, ShortcutVia.None);
    }

    /// <summary>Lets go of the key (the overlay off, or a game with the overlay off in front: the key goes to it).</summary>
    public async Task ReleaseAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { await ReleaseCoreAsync().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private async Task ReleaseCoreAsync()
    {
        var active = _active;
        _active = null;
        if (Last is { Held: true } held) Last = held with { Held = false };
        if (active is not null) await active.ReleaseAsync().ConfigureAwait(false);
        if (KeyOwner is { } owner) await owner.ReleaseAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// At start (Sol round 2, S12; round 3, S16): runs <paramref name="release"/> (letting go of a key a crashed RHI left held)
    /// only while owning the session's key name, which no live RHI holding the key would let it have.
    /// </summary>
    public async Task CleanUpLeftoverAsync(Func<Task> release)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (KeyOwner is not { } owner || !await owner.TryOwnAsync().ConfigureAwait(false)) return;
            // Asked of the bus right before acting (S19): the shared KGlobalAccel action is let go only while it is ours
            if (!await owner.ConfirmAsync().ConfigureAwait(false)) return;
            try { await release().ConfigureAwait(false); }
            finally { if (_active is null) await owner.ReleaseAsync().ConfigureAwait(false); }
        }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await ReleaseAsync().ConfigureAwait(false);
        foreach (var backend in _backends) await backend.DisposeAsync().ConfigureAwait(false);
        if (KeyOwner is { } owner) await owner.DisposeAsync().ConfigureAwait(false);
    }
}
