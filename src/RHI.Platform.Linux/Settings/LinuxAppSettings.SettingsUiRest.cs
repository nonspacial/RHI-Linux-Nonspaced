using RHI.Core.Services;

namespace RHI.Platform.Linux.Settings;

// w15/settings-ui-rest (#332, #336, upstream 2.9.6.3–2.9.6.10): saved colour themes, the size of each part of the window and
// Minimise while a game runs. Upstream's setting names.
public sealed partial class LinuxAppSettings
{
    /// <summary>#332 (upstream SavedThemes): named copies of Custom's colours, in the order they were saved.</summary>
    public List<SavedTheme> SavedThemes { get; set; } = [];

    /// <summary>
    /// #332 (upstream 2.9.6.10 SectionScales): the size of each part Ctrl + mouse wheel sizes on its own, "key=110;key=80"
    /// (<see cref="SectionScales"/>); a part at 100% is not listed. The top bar and the game list keep their own settings.
    /// </summary>
    public string SectionScales { get; set; } = "";

    /// <summary>#336 (upstream 2.9.6.3 MinimiseWhileGameRuns): RHI minimises while a game it launched runs.</summary>
    public bool MinimiseWhileGameRuns { get; set; }

    private void NormalizeSettingsUiRest()
    {
        SavedThemes = RHI.Core.Services.SavedThemes.Normalize(SavedThemes);
        SectionScales = RHI.Core.Services.SectionScales.Parse(SectionScales).ToString();
    }
}
