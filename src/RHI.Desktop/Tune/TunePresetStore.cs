// TunePresetStore.cs -- #347 (upstream 2.9.6.10 Services/TunePresetStore.cs): the preset list (built-in "RHI Tuned" first in a
// fresh list and always present), the Show on game pages switch, and each tuned game's record of what Tune did. Pure and
// thread-safe; TunePresetFile saves the snapshot in RHI's config folder (tune-presets.json, through the atomic JSON store).

using System.Collections.Concurrent;
using System.Text.Json;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Persistence;

namespace RHI.Desktop.Tune;

public sealed class TunePresetStore
{
    public const int MaxPresets = 10;
    public const int MaxNameLength = 24;
    public const string BuiltInId = "rhi-tuned";
    public const string BuiltInName = "RHI Tuned";

    private readonly object _lock = new();
    private List<TunePreset> _presets = [];
    private Dictionary<string, TunedGameState> _games = new(StringComparer.OrdinalIgnoreCase);
    private bool _showOnGamePages = true;

    public TunePresetStore() => Load(null);

    /// <summary>The built-in preset as shipped: ReShade, RenoDX, ReLimiter, DOF Fix (eligible UE games), newest DLSS / Streamline, SR M, RR F, FG B.</summary>
    public static TunePreset CreateBuiltIn() => new()
    {
        Id = BuiltInId,
        Name = BuiltInName,
        ReShade = true,
        HdrMod = TuneHdrMod.RenoDx,
        FrameLimiter = TuneLimiter.ReLimiter,
        DofFix = true,
        DlssSr = TuneDll.Newest,
        DlssRr = TuneDll.Newest,
        DlssFg = TuneDll.Newest,
        Streamline = TuneDll.Newest,
        Nvidia = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [TuneItemKeys.SrPreset] = "13", // M
            [TuneItemKeys.RrPreset] = "6",  // F
            [TuneItemKeys.FgPreset] = "2",  // B
        },
    };

    public static bool IsBuiltIn(string? id) => BuiltInId.Equals(id, StringComparison.OrdinalIgnoreCase);

    /// <summary>Replaces everything with saved data (null = just the built-in preset, shown on game pages).</summary>
    public void Load(TuneData? data)
    {
        lock (_lock)
        {
            _presets = [];
            foreach (var p in data?.Presets ?? [])
            {
                if (p is null || string.IsNullOrWhiteSpace(p.Id) || string.IsNullOrWhiteSpace(p.Name)) continue;
                if (_presets.Any(x => x.Id.Equals(p.Id, StringComparison.OrdinalIgnoreCase))) continue;
                if (_presets.Count >= MaxPresets) break;
                var c = p.Clone();
                c.Name = c.Name.Trim();
                if (c.Name.Length > MaxNameLength) c.Name = c.Name[..MaxNameLength].TrimEnd();
                _presets.Add(c);
            }
            // The built-in preset can't be deleted: put it back first if a save lost it
            if (!_presets.Any(p => IsBuiltIn(p.Id)))
            {
                if (_presets.Count >= MaxPresets) _presets.RemoveAt(_presets.Count - 1);
                _presets.Insert(0, CreateBuiltIn());
            }

            _games = new(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, st) in data?.Games ?? [])
                if (!string.IsNullOrWhiteSpace(key) && st is not null) _games[key] = st.Copy();
            _showOnGamePages = data?.ShowOnGamePages ?? true;
        }
    }

    /// <summary>A deep copy of everything, for saving.</summary>
    public TuneData Snapshot()
    {
        lock (_lock)
        {
            var d = new TuneData { ShowOnGamePages = _showOnGamePages };
            foreach (var p in _presets) d.Presets.Add(p.Clone());
            foreach (var (k, st) in _games) d.Games[k] = st.Copy();
            return d;
        }
    }

    public bool ShowOnGamePages
    {
        get { lock (_lock) return _showOnGamePages; }
    }

    /// <summary>True when it changed.</summary>
    public bool SetShowOnGamePages(bool on)
    {
        lock (_lock)
        {
            if (_showOnGamePages == on) return false;
            _showOnGamePages = on;
            return true;
        }
    }

    // ── Presets ───────────────────────────────────────────────────────────────

    public IReadOnlyList<TunePreset> Presets
    {
        get { lock (_lock) return _presets.Select(p => p.Clone()).ToList(); }
    }

    /// <summary>Presets shown on game pages (not hidden), in order.</summary>
    public IReadOnlyList<TunePreset> Visible
    {
        get { lock (_lock) return _presets.Where(p => !p.Hidden).Select(p => p.Clone()).ToList(); }
    }

    public TunePreset? Get(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        lock (_lock) return Find(id)?.Clone();
    }

    /// <summary>Null when the name can be used (trimmed), else the reason.</summary>
    public string? ValidateName(string? name, string? exceptId)
    {
        var n = (name ?? "").Trim();
        if (n.Length == 0) return UiLocalizationService.Text("Tune.NameEmpty");
        if (n.Length > MaxNameLength) return UiLocalizationService.Format("Tune.NameTooLong", MaxNameLength);
        lock (_lock)
            if (_presets.Any(p => p.Name.Equals(n, StringComparison.OrdinalIgnoreCase)
                                  && !p.Id.Equals(exceptId ?? "", StringComparison.OrdinalIgnoreCase)))
                return UiLocalizationService.Text("Tune.NameTaken");
        return null;
    }

    /// <summary>Adds a preset (a copy of <paramref name="copyFrom"/>'s settings, or RHI Tuned's as shipped); its id or null.</summary>
    public string? Add(string name, string? copyFrom = null)
    {
        if (ValidateName(name, null) is not null) return null;
        lock (_lock)
        {
            if (_presets.Count >= MaxPresets) return null;
            var src = Find(copyFrom)?.Clone() ?? CreateBuiltIn();
            string id;
            do id = "t" + Guid.NewGuid().ToString("N")[..8];
            while (_presets.Any(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)));
            src.Id = id;
            src.Name = name.Trim();
            src.Hidden = false;
            _presets.Add(src);
            return id;
        }
    }

    public bool Rename(string id, string name)
    {
        if (ValidateName(name, id) is not null) return false;
        lock (_lock)
        {
            var p = Find(id);
            if (p is null) return false;
            p.Name = name.Trim();
            return true;
        }
    }

    /// <summary>Moves a preset up (-1) or down (+1).</summary>
    public bool Move(string id, int delta)
    {
        lock (_lock)
        {
            int i = _presets.FindIndex(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            int j = i + delta;
            if (i < 0 || j < 0 || j >= _presets.Count) return false;
            (_presets[i], _presets[j]) = (_presets[j], _presets[i]);
            return true;
        }
    }

    public bool SetHidden(string id, bool hidden)
    {
        lock (_lock)
        {
            var p = Find(id);
            if (p is null || p.Hidden == hidden) return false;
            p.Hidden = hidden;
            return true;
        }
    }

    /// <summary>Deletes a preset (never the built-in one). Tuned games keep their record, so they can still be untuned.</summary>
    public bool Delete(string id)
    {
        if (IsBuiltIn(id)) return false;
        lock (_lock) return _presets.RemoveAll(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) > 0;
    }

    /// <summary>Saves a preset's settings (id, name and hidden state are kept).</summary>
    public bool Update(TunePreset changed)
    {
        lock (_lock)
        {
            int i = _presets.FindIndex(p => p.Id.Equals(changed.Id, StringComparison.OrdinalIgnoreCase));
            if (i < 0) return false;
            var c = changed.Clone();
            c.Name = _presets[i].Name;
            c.Hidden = _presets[i].Hidden;
            _presets[i] = c;
            return true;
        }
    }

    /// <summary>Puts RHI Tuned's settings back to the shipped ones (keeps its name, place and hidden state).</summary>
    public bool ResetBuiltIn()
    {
        var fresh = CreateBuiltIn();
        lock (_lock)
        {
            int i = _presets.FindIndex(p => IsBuiltIn(p.Id));
            if (i < 0) return false;
            fresh.Name = _presets[i].Name;
            fresh.Hidden = _presets[i].Hidden;
            _presets[i] = fresh;
            return true;
        }
    }

    // ── Tuned games ───────────────────────────────────────────────────────────

    public TunedGameState? GameState(string gameKey)
    {
        lock (_lock) return _games.TryGetValue(gameKey, out var st) ? st.Copy() : null;
    }

    public IReadOnlyDictionary<string, TunedGameState> Games
    {
        get { lock (_lock) return _games.ToDictionary(kv => kv.Key, kv => kv.Value.Copy(), StringComparer.OrdinalIgnoreCase); }
    }

    public bool IsTuned(string gameKey)
    {
        lock (_lock) return _games.ContainsKey(gameKey);
    }

    public void SetGameState(string gameKey, TunedGameState state)
    {
        lock (_lock) _games[gameKey] = state.Copy();
    }

    public bool ClearGame(string gameKey)
    {
        lock (_lock) return _games.Remove(gameKey);
    }

    /// <summary>The tuned games as saved now (another RHI window's included); the presets stay as they are.</summary>
    public void ReplaceGames(IReadOnlyDictionary<string, TunedGameState> games)
    {
        lock (_lock)
        {
            _games = new(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, st) in games)
                if (!string.IsNullOrWhiteSpace(key) && st is not null) _games[key] = st.Copy();
        }
    }

    /// <summary>A game's library key changed (a folder move, an older key adopted): its record follows. True when it moved.</summary>
    public bool MoveGame(string oldKey, string newKey)
    {
        lock (_lock)
        {
            if (string.Equals(oldKey, newKey, StringComparison.OrdinalIgnoreCase) || !_games.Remove(oldKey, out var st)) return false;
            _games.TryAdd(newKey, st); // a record already under the new key is the newer one and stays
            return true;
        }
    }

    /// <summary>How many games are tuned with a preset.</summary>
    public int CountTunedWith(string presetId)
    {
        lock (_lock) return _games.Values.Count(g => g.PresetId.Equals(presetId, StringComparison.OrdinalIgnoreCase));
    }

    private TunePreset? Find(string? id)
        => id is null ? null : _presets.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// tune-presets.json in RHI's config folder: an unreadable file is copied aside and never written over. Two RHI windows on
/// one profile are two processes (Sol r2 S14): <see cref="HoldAsync"/> / <see cref="TryHold"/> take an flock on the sidecar <see cref="LockFilePath"/>,
/// held for a whole Tune or Untune and for every save, so no window writes over a ledger another one changed.
/// </summary>
public sealed class TunePresetFile(string path)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly JsonFileStore<TuneData> _file = new(path, JsonOptions);

    public string FilePath => _file.FilePath;

    /// <summary>The sidecar the flock is held on.</summary>
    public string LockFilePath => Path.GetFullPath(_file.FilePath) + ".lock";

    /// <summary>How long <see cref="HoldAsync"/> waits for another RHI window before it gives up (<see cref="IOException"/>).</summary>
    public TimeSpan LockTimeout { get; set; } = TimeSpan.FromSeconds(30);

    // One gate per file in this process: the flock is per open file, so this process opens it once and counts its holds
    // (a save inside a Tune's hold only counts). Other processes wait on the flock itself.
    private static readonly ConcurrentDictionary<string, HoldGate> Gates = new(StringComparer.Ordinal);

    private sealed class HoldGate
    {
        public FileStream? Held;
        public int Depth;
    }

    /// <summary>
    /// Holds the ledger against other RHI windows until disposed, or null at once when another window has it (Sol r3 S18:
    /// a save on the UI thread never waits; it says "busy, try again"). Inside this process's own hold it only counts.
    /// </summary>
    public IDisposable? TryHold()
    {
        var gate = Gates.GetOrAdd(LockFilePath, _ => new HoldGate());
        lock (gate) return TakeLocked(gate) ? new Release(gate) : null;
    }

    /// <summary>
    /// Waits for the hold without blocking a thread (a Tune or Untune), until <see cref="LockTimeout"/> passes
    /// (<see cref="IOException"/>) or <paramref name="token"/> is cancelled.
    /// </summary>
    public async Task<IDisposable> HoldAsync(CancellationToken token)
    {
        var gate = Gates.GetOrAdd(LockFilePath, _ => new HoldGate());
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            lock (gate)
                if (TakeLocked(gate)) return new Release(gate);
            if (waited.Elapsed >= LockTimeout) throw new IOException("tune-presets.json is held by another RHI window.");
            await Task.Delay(50, token).ConfigureAwait(false);
        }
    }

    // Under the gate's monitor: count a hold of this process, or open the flock once (FileShare.None is an exclusive flock
    // on Linux .NET, held until the stream closes or the process dies). False when another process has it.
    private bool TakeLocked(HoldGate gate)
    {
        if (gate.Depth == 0)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LockFilePath)!);
            try { gate.Held = new FileStream(LockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { return false; }
        }
        gate.Depth++;
        return true;
    }

    private sealed class Release(HoldGate gate) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            lock (gate)
            {
                if (--gate.Depth > 0) return;
                gate.Held?.Dispose();
                gate.Held = null;
            }
        }
    }

    // #322 S16: the same parse as this file's own load (JsonFileStore, these options), never on a real path.
    private static readonly JsonFileStore<TuneData> Probe = new(Path.Combine(Path.GetTempPath(), "rhi-tune-probe.json"), JsonOptions);

    /// <summary>
    /// #322 S16: whether Tune's own load takes <paramref name="bytes"/> as tune-presets.json: the file's parse, then the store's
    /// load. A restore merges a backed-up Tune file only when this takes the backup's, this PC's and the merged one.
    /// </summary>
    public static bool CanLoad(byte[] bytes)
    {
        if (Probe.Parse(bytes) is not { } data) return false;
        new TunePresetStore().Load(data);
        return true;
    }

    /// <summary>Registers <see cref="CanLoad"/> as tune-presets.json's loader for a restore (before any restore step).</summary>
    public static void RegisterRestoreCheck()
        => RHI.Platform.Linux.Backup.RestoreLoadChecks.Register(RHI.Platform.Linux.Backup.BackupRoot.Config, "tune-presets.json", CanLoad);

    public TuneData? Load(out bool unreadable)
    {
        var load = _file.Load();
        unreadable = load.IsUnreadable;
        return load.Value;
    }

    /// <summary>Throws <see cref="JsonStoreUnavailableException"/> while an unreadable file is on disk.</summary>
    public void Save(TuneData data) => _file.Save(data);
}
