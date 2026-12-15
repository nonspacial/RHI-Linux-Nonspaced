using System.Globalization;
using System.Text.Json;
using RHI.Core.Services;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Persistence;

namespace RHI.Platform.Linux.Displays;

/// <summary>One output in a display layout: on or off, where it sits, and the output it mirrors (null = none).</summary>
public sealed record DisplayLayoutOutput(string Name, bool Enabled, int X = 0, int Y = 0, string? MirrorOf = null);

/// <summary>Which outputs are on and how, as KDE Plasma had them (or as a choice builds them).</summary>
public sealed record DisplayLayoutSnapshot
{
    public List<DisplayLayoutOutput> Outputs { get; init; } = [];

    /// <summary>"Extend: A, B", "Duplicate: A + B", "A only" (upstream's <c>Describe</c>).</summary>
    public string Summary => DisplayLayouts.Describe(this);
}

/// <summary>The kinds of display layout value (<see cref="DisplayLayouts.Parse"/>).</summary>
public enum DisplayLayoutKind { Off, Extend, Clone, Only, Saved }

/// <summary>A layout saved in Settings (upstream <c>SavedDisplayLayout</c>).</summary>
public sealed class SavedDisplayLayout
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public DateTime SavedUtc { get; set; } = DateTime.UtcNow;
    public DisplayLayoutSnapshot Layout { get; set; } = new();
}

/// <summary>
/// #372 (upstream 2.9.6.4 <c>DisplayLayoutService</c>): the display layout choices and the kscreen-doctor arguments that
/// make each. Values (per game, Settings' default and display modes, upstream's): <c>Off</c> (don't change), <c>Extend</c>,
/// <c>Clone</c> (duplicate), <c>Only|&lt;output&gt;</c> (KScreen's output name, the connector, which stays the same across
/// reboots; upstream: the monitor device path) and <c>Saved|&lt;id&gt;</c>.
/// </summary>
public static class DisplayLayouts
{
    public const string Off = "Off";
    public const string Extend = "Extend";
    public const string Clone = "Clone";
    public const string OnlyPrefix = "Only|";
    public const string SavedPrefix = "Saved|";

    /// <summary>True when the value changes the layout (not empty / Off).</summary>
    public static bool IsActive(string? value) => !string.IsNullOrWhiteSpace(value) && !value.Equals(Off, StringComparison.OrdinalIgnoreCase);

    /// <summary>A value RHI writes (Off, Extend, Clone, Only|name, Saved|id), normalised; null otherwise.</summary>
    public static string? Normalize(string? value)
    {
        var v = value?.Trim() ?? "";
        if (v.Equals(Off, StringComparison.OrdinalIgnoreCase)) return Off;
        if (v.Equals(Extend, StringComparison.OrdinalIgnoreCase)) return Extend;
        if (v.Equals(Clone, StringComparison.OrdinalIgnoreCase)) return Clone;
        if (v.StartsWith(OnlyPrefix, StringComparison.OrdinalIgnoreCase) && KScreenOutputs.IsOutputName(v[OnlyPrefix.Length..]))
            return OnlyPrefix + v[OnlyPrefix.Length..];
        if (v.StartsWith(SavedPrefix, StringComparison.OrdinalIgnoreCase) && IsSavedId(v[SavedPrefix.Length..]))
            return SavedPrefix + v[SavedPrefix.Length..].ToLowerInvariant();
        return null;
    }

    /// <summary>
    /// The one reading of a value (Settings, the game's ⚙, display modes, rhi-cli): its kind and its argument (the output name
    /// for Only, the saved layout's id for Saved, else ""). Anything RHI doesn't write reads as Off.
    /// </summary>
    public static (DisplayLayoutKind Kind, string Arg) Parse(string? value)
    {
        var v = Normalize(value) ?? Off;
        if (v == Extend) return (DisplayLayoutKind.Extend, "");
        if (v == Clone) return (DisplayLayoutKind.Clone, "");
        if (v.StartsWith(OnlyPrefix, StringComparison.Ordinal)) return (DisplayLayoutKind.Only, v[OnlyPrefix.Length..]);
        if (v.StartsWith(SavedPrefix, StringComparison.Ordinal)) return (DisplayLayoutKind.Saved, v[SavedPrefix.Length..]);
        return (DisplayLayoutKind.Off, "");
    }

    /// <summary>The saved layout a Saved value names, or null.</summary>
    public static SavedDisplayLayout? SavedFor(string? value, IReadOnlyList<SavedDisplayLayout> saved)
        => Parse(value) is (DisplayLayoutKind.Saved, var id) ? saved.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) : null;

    public static bool IsSavedId(string? id) => id is { Length: >= 1 and <= 32 } && id.All(char.IsAsciiLetterOrDigit);

    /// <summary>The layout as KDE has it now (connected outputs only).</summary>
    public static DisplayLayoutSnapshot Capture(IReadOnlyList<KScreenOutput> outputs)
    {
        var byId = outputs.ToDictionary(o => o.Id);
        return new DisplayLayoutSnapshot
        {
            Outputs = outputs.Select(o => new DisplayLayoutOutput(o.Name, o.Enabled, o.X, o.Y,
                o.Enabled && o.ReplicationSource != 0 && byId.TryGetValue(o.ReplicationSource, out var source) ? source.Name : null)).ToList()
        };
    }

    /// <summary>
    /// The layout <paramref name="value"/> stands for on these outputs, or null when it can't be made (Off, an output that
    /// isn't connected, a saved layout that's gone or names no connected output).
    /// </summary>
    public static DisplayLayoutSnapshot? Target(string? value, IReadOnlyList<KScreenOutput> outputs, IReadOnlyList<SavedDisplayLayout> saved)
    {
        var v = Normalize(value);
        if (v is null || v == Off || outputs.Count == 0) return null;
        var main = outputs.FirstOrDefault(o => o.Enabled && o.IsMain) ?? outputs.FirstOrDefault(o => o.Enabled) ?? outputs[0];
        if (v == Extend) return new DisplayLayoutSnapshot { Outputs = SideBySide(outputs) };
        if (v == Clone)
            return new DisplayLayoutSnapshot
            {
                Outputs = outputs.Select(o => o.Name == main.Name
                    ? new DisplayLayoutOutput(o.Name, true, o.X, o.Y)
                    : new DisplayLayoutOutput(o.Name, true, main.X, main.Y, main.Name)).ToList()
            };
        if (v.StartsWith(OnlyPrefix, StringComparison.Ordinal))
        {
            var only = v[OnlyPrefix.Length..];
            if (outputs.All(o => o.Name != only)) return null;
            return new DisplayLayoutSnapshot
            {
                Outputs = outputs.Select(o => o.Name == only ? new DisplayLayoutOutput(o.Name, true, o.X, o.Y) : new DisplayLayoutOutput(o.Name, false, o.X, o.Y)).ToList()
            };
        }
        var id = v[SavedPrefix.Length..];
        var layout = saved.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Layout;
        if (layout is null) return null;
        var connected = outputs.Select(o => o.Name).ToHashSet(StringComparer.Ordinal);
        var kept = layout.Outputs.Where(o => connected.Contains(o.Name)).ToList();
        return kept.Any(o => o.Enabled) ? new DisplayLayoutSnapshot { Outputs = kept } : null;
    }

    /// <summary>Every output on, none mirrored, left to right in their current order (each at the right edge of the one before).</summary>
    private static List<DisplayLayoutOutput> SideBySide(IReadOnlyList<KScreenOutput> outputs)
    {
        var x = 0;
        var list = new List<DisplayLayoutOutput>();
        foreach (var o in outputs.OrderBy(o => o.Enabled ? o.X : int.MaxValue).ThenBy(o => o.IsMain ? 0 : 1))
        {
            list.Add(new DisplayLayoutOutput(o.Name, true, x, 0));
            var mode = o.Current ?? o.Modes.OrderByDescending(m => (long)m.Width * m.Height).FirstOrDefault();
            x += mode is null ? 1920 : (int)Math.Round(mode.Width / (o.Scale > 0 ? o.Scale : 1));
        }
        return list;
    }

    /// <summary>
    /// The kscreen-doctor arguments that put <paramref name="layout"/> in place (one run, applied together): each output it
    /// names is enabled with its position and mirror, or disabled. Outputs it doesn't name are left alone. Empty when the
    /// layout has no output on (KDE needs one), so nothing is run.
    /// </summary>
    public static IReadOnlyList<string> Arguments(DisplayLayoutSnapshot layout)
    {
        if (!layout.Outputs.Any(o => o.Enabled)) return [];
        var args = new List<string>();
        foreach (var o in layout.Outputs.Where(o => o.Enabled))
        {
            args.Add(KScreenCommands.Enable(o.Name));
            args.Add(KScreenCommands.Position(o.Name, o.X, o.Y));
            args.Add(KScreenCommands.Mirror(o.Name, o.MirrorOf));
        }
        foreach (var o in layout.Outputs.Where(o => !o.Enabled)) args.Add(KScreenCommands.Disable(o.Name));
        return args;
    }

    /// <summary>Which outputs show the same picture and which are off (positions left out), e.g. "a+b|c|-d".</summary>
    public static string Signature(DisplayLayoutSnapshot layout)
    {
        var on = layout.Outputs.Where(o => o.Enabled).ToList();
        var groups = on.GroupBy(o => o.MirrorOf ?? o.Name, StringComparer.Ordinal)
            .Select(g => string.Join("+", g.Select(o => o.Name).Append(g.Key).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)))
            .Order(StringComparer.Ordinal);
        var off = layout.Outputs.Where(o => !o.Enabled).Select(o => "-" + o.Name).Order(StringComparer.Ordinal);
        return string.Join("|", groups.Concat(off));
    }

    /// <summary>Same outputs on, same mirrors, same positions (for the outputs both name).</summary>
    public static bool Same(DisplayLayoutSnapshot a, DisplayLayoutSnapshot b)
    {
        if (Signature(a) != Signature(b)) return false;
        var positions = b.Outputs.Where(o => o.Enabled && o.MirrorOf is null).ToDictionary(o => o.Name, o => (o.X, o.Y), StringComparer.Ordinal);
        return a.Outputs.Where(o => o.Enabled && o.MirrorOf is null).All(o => !positions.TryGetValue(o.Name, out var p) || p == (o.X, o.Y));
    }

    /// <summary>"A only", "Duplicate: A + B", "Extend: A, B", "Extend: A + B, C" (upstream's wording; names are KScreen's).</summary>
    public static string Describe(DisplayLayoutSnapshot layout)
    {
        var on = layout.Outputs.Where(o => o.Enabled).ToList();
        var groups = on.GroupBy(o => o.MirrorOf ?? o.Name, StringComparer.Ordinal)
            .Select(g => g.Select(o => o.Name).Prepend(g.Key).Distinct(StringComparer.Ordinal).ToList()).ToList();
        if (groups.Count == 0) return "No displays";
        if (groups.Count == 1 && groups[0].Count == 1) return $"{groups[0][0]} only";
        if (groups.Count == 1) return "Duplicate: " + string.Join(" + ", groups[0]);
        return "Extend: " + string.Join(", ", groups.Select(g => string.Join(" + ", g)));
    }

    /// <summary>True for a snapshot in a shape RHI writes (output names it would pass on, at most 16 outputs, one on).</summary>
    public static bool IsValid(DisplayLayoutSnapshot? layout)
        => layout is { Outputs: { Count: > 0 and <= 16 } outputs }
           && outputs.All(o => o is not null && KScreenOutputs.IsOutputName(o.Name) && (o.MirrorOf is null || KScreenOutputs.IsOutputName(o.MirrorOf))
                               && o.X is > -100000 and < 100000 && o.Y is > -100000 and < 100000)
           && outputs.Any(o => o.Enabled)
           && outputs.Select(o => o.Name).Distinct(StringComparer.Ordinal).Count() == outputs.Count;
}

/// <summary>#372: the layouts saved in Settings (<c>display-layouts.json</c> in RHI's config folder).</summary>
public sealed class DisplayLayoutStore
{
    public const int MaxNameLength = 40;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly JsonFileStore<List<SavedDisplayLayout>> _file;

    public DisplayLayoutStore(string? path = null)
    {
        Path = path ?? System.IO.Path.Combine(LinuxPaths.RhiConfig, "display-layouts.json");
        _file = new JsonFileStore<List<SavedDisplayLayout>>(Path, Options);
    }

    public string Path { get; }

    /// <summary>The saved layouts in a shape RHI writes; an unreadable file reads as none (and is kept for the user).</summary>
    public IReadOnlyList<SavedDisplayLayout> GetAll()
        => (_file.Load().Value ?? [])
            .Where(s => s is not null && DisplayLayouts.IsSavedId(s.Id) && !string.IsNullOrWhiteSpace(s.Name) && DisplayLayouts.IsValid(s.Layout))
            .DistinctBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public enum NameProblem { None, Empty, TooLong, Taken }

    /// <summary>What is wrong with a name (empty, too long, taken by another layout).</summary>
    public NameProblem Problem(string? name, string? exceptId)
    {
        var n = name?.Trim();
        if (string.IsNullOrEmpty(n)) return NameProblem.Empty;
        if (n.Length > MaxNameLength) return NameProblem.TooLong;
        return GetAll().Any(s => s.Id != exceptId && s.Name.Equals(n, StringComparison.OrdinalIgnoreCase)) ? NameProblem.Taken : NameProblem.None;
    }

    /// <summary>The refusal for a name in English (rhi-cli's reply, upstream's words), or null.</summary>
    public string? BadName(string? name, string? exceptId) => Problem(name, exceptId) switch
    {
        NameProblem.Empty => "The layout needs a name.",
        NameProblem.TooLong => "Use 40 characters or fewer for the name.",
        NameProblem.Taken => $"There's already a layout called '{name!.Trim()}'.",
        _ => null
    };

    public SavedDisplayLayout Add(string name, DisplayLayoutSnapshot layout)
    {
        var entry = new SavedDisplayLayout { Name = name.Trim(), Layout = layout };
        var all = GetAll().ToList();
        all.Add(entry);
        _file.Save(all);
        return entry;
    }

    public bool Rename(string id, string name)
    {
        var all = GetAll().ToList();
        if (all.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is not { } entry) return false;
        entry.Name = name.Trim();
        _file.Save(all);
        return true;
    }

    public bool Delete(string id)
    {
        var all = GetAll().ToList();
        if (all.RemoveAll(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) == 0) return false;
        _file.Save(all);
        return true;
    }
}

/// <summary>The layout RHI changed away from for a launch (<c>display-layout.json</c> in RHI's state folder).</summary>
public sealed record DisplayLayoutState
{
    public DisplayLayoutSnapshot Before { get; init; } = new();
    public string Target { get; init; } = "";
    public DateTime SwitchedAtUtc { get; init; }
    public int? GamePid { get; init; }
    public long? GameStartTicks { get; init; }
}

public enum DisplayLayoutSwitchOutcome
{
    Switched,
    /// <summary>The displays are already laid out that way: nothing was changed or recorded.</summary>
    AlreadyInPlace,
    /// <summary>An earlier change has not been put back yet; RHI never stacks a second one on it.</summary>
    EarlierSwitchPending,
    /// <summary>The choice can't be made on the outputs connected now (an output or saved layout that's gone).</summary>
    NotAvailable,
    Failed
}

public sealed record DisplayLayoutSwitchResult(DisplayLayoutSwitchOutcome Outcome, DisplayLayoutState? State = null);

public enum DisplayLayoutRestoreOutcome { NothingToRestore, Restored, WaitingForGame, Failed }

/// <summary>
/// #372 (upstream 2.9.6.4 "Display layout on launch"): switches which displays are on before a launch and puts the exact
/// layout from before back when the game closes. The layout from before is recorded before anything changes; a record left
/// behind (RHI closed or crashed while the game ran) is put back at the next start once the recorded game has ended, as the
/// resolution switch does (#191). One change at a time.
/// </summary>
public sealed class DisplayLayoutSwitcher
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly KScreenDoctorRunner _runner;
    private readonly JsonFileStore<DisplayLayoutState> _state;
    private readonly Func<int, long?, bool> _isRunning;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DisplayLayoutSwitcher(KScreenDoctorRunner? runner = null, string? statePath = null, Func<int, long?, bool>? isRunning = null)
    {
        _runner = runner ?? new KScreenDoctorRunner();
        StatePath = statePath ?? Path.Combine(LinuxPaths.RhiState, "display-layout.json");
        _state = new JsonFileStore<DisplayLayoutState>(StatePath, Options,
            parse: text => JsonSerializer.Deserialize<DisplayLayoutState>(text, Options) is { } s && DisplayLayouts.IsValid(s.Before) ? s : null);
        _isRunning = isRunning ?? ((pid, ticks) => RHI.Platform.Linux.Hdr.DisplayModeSwitcher.IsProcessRunning(pid, ticks));
    }

    public string StatePath { get; }

    public KScreenDoctorRunner Runner => _runner;

    public DisplayLayoutState? Pending => _state.Load().Value;

    /// <summary>Switches to <paramref name="value"/>: reads the outputs, records the layout now, then applies the target.</summary>
    public async Task<DisplayLayoutSwitchResult> SwitchAsync(string value, IReadOnlyList<SavedDisplayLayout> saved, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            var load = _state.Load();
            if (load.Value is { } earlier) return new(DisplayLayoutSwitchOutcome.EarlierSwitchPending, earlier);
            if (load.IsUnreadable) SetAside();
            IReadOnlyList<KScreenOutput> outputs;
            try { outputs = await _runner.ReadAsync(cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is UnsafeKScreenAnswerException or IOException or InvalidOperationException or TimeoutException
                                           or JsonException or System.ComponentModel.Win32Exception)
            {
                AppLog.Warn("display-layout", "could not read the displays", ex);
                return new(DisplayLayoutSwitchOutcome.Failed);
            }
            if (DisplayLayouts.Target(value, outputs, saved) is not { } target) return new(DisplayLayoutSwitchOutcome.NotAvailable);
            var before = DisplayLayouts.Capture(outputs);
            if (DisplayLayouts.Same(before, target)) return new(DisplayLayoutSwitchOutcome.AlreadyInPlace);
            if (!DisplayLayouts.IsValid(before)) return new(DisplayLayoutSwitchOutcome.Failed);
            var state = new DisplayLayoutState { Before = before, Target = value, SwitchedAtUtc = DateTime.UtcNow };
            try { _state.Save(state); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("display-layout", "could not record the display layout, so it was not changed", ex);
                return new(DisplayLayoutSwitchOutcome.Failed);
            }
            var result = await _runner.ApplyAsync(DisplayLayouts.Arguments(target), cancellationToken).ConfigureAwait(false);
            if (!result.Ok)
            {
                // It may have half applied: put the layout from before back, keep the record unless that worked.
                var back = await _runner.ApplyAsync(DisplayLayouts.Arguments(before), CancellationToken.None).ConfigureAwait(false);
                if (back.Ok) ForgetRecord();
                return new(DisplayLayoutSwitchOutcome.Failed);
            }
            AppLog.Current?.Write("display-layout", $"switched from {before.Summary} to {target.Summary}");
            return new(DisplayLayoutSwitchOutcome.Switched, state);
        }
        finally { _gate.Release(); }
    }

    /// <summary>The arguments that put <paramref name="state"/>'s layout back (for the launch shell to run after the game).</summary>
    public static IReadOnlyList<string> RestoreArguments(DisplayLayoutState state) => DisplayLayouts.Arguments(state.Before);

    /// <summary>Records the started game's process with the change (crash recovery waits for it to end).</summary>
    public void AttachGame(int pid)
    {
        if (_state.Load().Value is not { } state) return;
        try { _state.Save(state with { GamePid = pid, GameStartTicks = RHI.Platform.Linux.Hdr.DisplayModeSwitcher.ProcessStartTicks(pid) }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("display-layout", "could not record the game process with the display layout change", ex);
        }
    }

    /// <summary>Puts the recorded layout back (the game ended, or its launch failed). Keeps the record when that fails.</summary>
    public async Task<DisplayLayoutRestoreOutcome> RestoreAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            var load = _state.Load();
            if (load.IsUnreadable)
            {
                AppLog.Warn("display-layout", $"{StatePath} cannot be read; not used");
                SetAside();
                return DisplayLayoutRestoreOutcome.Failed;
            }
            if (load.Value is not { } state) return DisplayLayoutRestoreOutcome.NothingToRestore;
            try
            {
                // The launch shell runs the same restore when the game's command ends: when it is back already, only the record goes.
                var now = DisplayLayouts.Capture(await _runner.ReadAsync(cancellationToken).ConfigureAwait(false));
                if (DisplayLayouts.Same(now, state.Before))
                {
                    ForgetRecord();
                    return DisplayLayoutRestoreOutcome.Restored;
                }
            }
            catch (Exception ex) when (ex is UnsafeKScreenAnswerException or IOException or InvalidOperationException or TimeoutException
                                           or JsonException or System.ComponentModel.Win32Exception)
            {
                AppLog.Warn("display-layout", "could not read the displays before putting the layout back", ex);
            }
            var result = await _runner.ApplyAsync(RestoreArguments(state), cancellationToken).ConfigureAwait(false);
            if (!result.Ok) return DisplayLayoutRestoreOutcome.Failed;
            ForgetRecord();
            AppLog.Current?.Write("display-layout", $"put back {state.Before.Summary}");
            return DisplayLayoutRestoreOutcome.Restored;
        }
        finally { _gate.Release(); }
    }

    /// <summary>At start-up: a record left behind is put back once its game is no longer running (polled every 5 s).</summary>
    public async Task<DisplayLayoutRestoreOutcome> RecoverAsync(TimeSpan? pollInterval = null, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            var state = _state.Load().Value;
            if (state is null) return _state.Load().IsUnreadable ? await RestoreAsync(cancellationToken).ConfigureAwait(false) : DisplayLayoutRestoreOutcome.NothingToRestore;
            if (state.GamePid is not int pid || !_isRunning(pid, state.GameStartTicks)) return await RestoreAsync(cancellationToken).ConfigureAwait(false);
            await Task.Delay(pollInterval ?? TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>An unreadable record is moved aside (its bytes kept), so the feature keeps working.</summary>
    private void SetAside()
    {
        try { AppLog.Warn("display-layout", $"unreadable display layout record set aside to {JsonStoreQuarantine.MoveAside(StatePath)}"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("display-layout", "could not set the unreadable display layout record aside", ex);
        }
    }

    private void ForgetRecord()
    {
        try { File.Delete(StatePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("display-layout", "could not remove the display layout record", ex);
        }
    }

    internal static string Describe(DisplayLayoutState state) => string.Create(CultureInfo.InvariantCulture, $"{state.Target}: {state.Before.Summary}");
}
