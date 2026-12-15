using RHI.Core.Services;
using RHI.Platform.Linux.Displays;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

/// <summary>w15/driver-displays (#371–#374): the shell's settings for the display layout, the background FPS limit and the driver notice.</summary>
public partial class MainWindowViewModel
{
    private DriverDisplaysPresenter? _driverDisplays;
    private GameDriverSettingsPresenter? _gameDriverSettings;

    public DriverDisplaysPresenter DriverDisplays => _driverDisplays ??= new DriverDisplaysPresenter(this);

    /// <summary>#372 #373: the selected game's Texture Filtering, background FPS and display layout rows.</summary>
    public GameDriverSettingsPresenter GameDriverSettings => _gameDriverSettings ??= new GameDriverSettingsPresenter(this);

    /// <summary>#372: Settings' display layout on launch ("Off" = don't change).</summary>
    internal string DisplayLayoutDefault => _settings.DisplayLayoutDefault;

    /// <summary>#373: Settings' background FPS limit (0 = Off).</summary>
    internal uint GlobalBackgroundFpsLimit => _settings.GlobalBackgroundFpsLimit;

    /// <summary>#374: the driver version whose notice was dismissed.</summary>
    internal string? NvidiaDriverNoticeDismissed => _settings.NvidiaDriverNoticeDismissed;

    /// <summary>
    /// Saves Settings' display-and-driver fields at once (Save current layout, rhi-cli): the file's settings are read, changed
    /// and written; the ones in use take the change once it is on disk. The localised refusal (nothing changed), or null.
    /// </summary>
    internal string? SaveDriverDisplaySettings(Action<LinuxAppSettings> change)
    {
        var settings = _settingsStore.Load();
        change(settings);
        settings.Normalize();
        var refused = TryPersist(() => _settingsStore.Save(settings), "Ui.WhatSettings", sessionOnly: false, reportStatus: false);
        if (refused is not null) return refused;
        _settings.DisplayLayoutDefault = settings.DisplayLayoutDefault;
        _settings.GlobalBackgroundFpsLimit = settings.GlobalBackgroundFpsLimit;
        _settings.NvidiaDriverNoticeDismissed = settings.NvidiaDriverNoticeDismissed;
        AppLog.Current?.Write("settings", $"display layout default {settings.DisplayLayoutDefault}, background FPS {settings.GlobalBackgroundFpsLimit}");
        Runtime.RaiseHdrPlanChanged();
        DriverDisplays.RaiseChanged();
        return null;
    }

    /// <summary>#372: a saved layout went: games and Settings set to it follow Settings / don't change again.</summary>
    internal string? ForgetSavedDisplayLayout(string id)
    {
        var value = DisplayLayouts.SavedPrefix + id.ToLowerInvariant();
        string? refused = null;
        if (string.Equals(_settings.DisplayLayoutDefault, value, StringComparison.OrdinalIgnoreCase))
            refused = SaveDriverDisplaySettings(s => s.DisplayLayoutDefault = DisplayLayouts.Off);
        var library = (ILibraryEditHost)this;
        var state = library.WorkingLibraryCopy();
        if (state.DriverDisplay is not { } map) return refused;
        var changed = false;
        foreach (var entry in map.Values)
            if (string.Equals(entry.DisplayLayout, value, StringComparison.OrdinalIgnoreCase)) { entry.DisplayLayout = null; changed = true; }
        if (!changed) return refused;
        state.Normalize();
        if (library.SaveLibraryCopy(state) is { } notSaved) return notSaved;
        library.AdoptLibraryCopy(state);
        DriverDisplays.RaiseChanged();
        return refused;
    }
}
