using Avalonia.Controls;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Displays;

namespace RHI.Desktop.Views.Overlay;

/// <summary>
/// w15/overlay (#403, upstream <c>OverlayWindow.Display</c>): two tiles that read live state.
/// HDR: whether HDR is on for the monitor the game is on. Upstream asks Windows for the window's advanced-colour info; on
/// Linux it is KDE Plasma's output, as Settings › Displays › Monitors reads it (kscreen-doctor, <see cref="MonitorService"/>),
/// the output under the overlay. No tile where RHI can't read the outputs (other desktops), as upstream without an answer.
/// DLSS: the game's DLSS / Streamline files as the DLSS / Streamline section finds them, their versions, and the presets and
/// render scale of the game's own NVIDIA settings (#211; upstream reads the game's NVIDIA driver profile), read off the UI
/// thread with a time limit.
/// </summary>
internal sealed partial class OverlayWindow
{
    private void AddHdrTile(AutoFitPanel tiles)
    {
        if (Vm.DriverDisplays.Monitors is not { } monitors) return;
        int openCount = _openCount;
        var bounds = (Position.X, Position.Y);
        UiAfter(Task.Run(async () =>
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            return await monitors.ReadAsync(cancel.Token).ConfigureAwait(false);
        }), outputs =>
        {
            if (openCount != _openCount || !IsOpen || outputs is null) return;
            var output = OutputAt(outputs, bounds.X, bounds.Y);
            if (output is null) return;
            var body = new StackPanel { Spacing = 4 };
            body.Children.Add(BigText(output.HdrOn ? Language.L("On") : Language.L("Off")));
            body.Children.Add(SmallText(output.HdrOn ? UiLocalizationService.Format("Ov.HdrOnOutput", output.Name)
                : output.HdrCapable ? UiLocalizationService.Format("Ov.HdrOffOutput", output.Name)
                : UiLocalizationService.Format("Ov.HdrNotCapable", output.Name)));
            tiles.Children.Add(MakeCard("HDR", body, name: "OverlayHdrTile"));
        });
    }

    /// <summary>The enabled output whose area holds the point (the overlay's top-left, the game's monitor), else the main one.</summary>
    internal static KScreenOutput? OutputAt(IReadOnlyList<KScreenOutput> outputs, int x, int y)
    {
        var enabled = outputs.Where(o => o.Enabled && o.Connected).ToList();
        foreach (var o in enabled)
            if (o.Current is { } mode && x >= o.X && y >= o.Y && x < o.X + mode.Width / Math.Max(o.Scale, 0.1) && y < o.Y + mode.Height / Math.Max(o.Scale, 0.1))
                return o;
        return enabled.OrderBy(o => o.Priority == 1 ? 0 : 1).FirstOrDefault();
    }

    /// <summary>
    /// The DLSS / Streamline table in the This game card: versions, then presets and render scale from the game's NVIDIA
    /// settings. Filled once the files have been looked for (nothing shows when the game has none).
    /// </summary>
    private Control MakeDlssSection(DetectedGame game)
    {
        var holder = new StackPanel { Spacing = 8, Name = "OverlayDlss" };
        int openCount = _openCount;
        var nvidia = Vm.OverlayNvidia(game);
        var vm = Vm;
        UiAfter(Task.Run(() =>
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if (vm.OverlayDlss(game, cancel.Token) is not { HasAny: true } found) return null;
            string? Version(IReadOnlyList<string> paths) => paths.Select(p => PeVersionReader.Read(p)).Select(v => v?.ProductVersion ?? v?.FileVersion)
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Replace(',', '.').Replace(" ", "");
            string? streamline = found.StreamlineFolders.Count == 0 ? null
                : Version(found.StreamlineFolders.SelectMany(f => RHI.Core.Services.DlssManagerService.KnownStreamlineDlls.Select(d => Path.Combine(f, d))).Where(File.Exists).ToList());
            return new DlssVersions(found.DlssPaths.Count > 0 ? Version(found.DlssPaths) ?? "?" : null,
                found.DlssdPaths.Count > 0 ? Version(found.DlssdPaths) ?? "?" : null,
                found.DlssgPaths.Count > 0 ? Version(found.DlssgPaths) ?? "?" : null,
                found.DlssnrPaths.Count > 0 ? Version(found.DlssnrPaths) ?? "?" : null,
                found.StreamlineFolders.Count > 0 ? streamline ?? "?" : null);
        }), versions =>
        {
            if (openCount != _openCount || !IsOpen || versions is null) return;
            var rows = new List<(string Name, string Value, bool Update)>();
            void Row(string name, string? version, uint preset, uint scale)
            {
                if (version is null) return;
                var parts = new List<string> { version };
                if (preset != 0) parts.Add(PresetText(preset));
                if (scale > 0) parts.Add(Language.L("{0}% scale", scale));
                rows.Add((name, string.Join(ValueSeparator, parts), false));
            }
            Row(Language.L("Super Resolution"), versions.Sr, nvidia?.SuperResolutionPreset ?? 0, nvidia?.SuperResolutionRenderScale ?? 0);
            Row(Language.L("Ray Reconstruction"), versions.Rr, nvidia?.RayReconstructionPreset ?? 0, nvidia?.RayReconstructionRenderScale ?? 0);
            Row(Language.L("Frame Generation"), versions.Fg, nvidia?.FrameGenerationPreset ?? 0, 0);
            Row(Language.L("Neural Rendering"), versions.Nr, 0, 0);
            Row("Streamline", versions.Sl, 0, 0);
            if (rows.Count == 0) return;
            holder.Children.Add(SubHeading(Language.L("DLSS and Streamline")));
            holder.Children.Add(MakeTable(rows));
            if (nvidia is not null) holder.Children.Add(SmallText(UiLocalizationService.Text("Ov.PresetsNote")));
        });
        return holder;
    }

    private sealed record DlssVersions(string? Sr, string? Rr, string? Fg, string? Nr, string? Sl);

    /// <summary>"Preset K", "Default preset", "NVIDIA recommended preset" (upstream).</summary>
    internal static string PresetText(uint value) => value switch
    {
        RHI.Platform.Linux.Hdr.DlssPresetCatalogue.Default => Language.L("Default preset"),
        RHI.Platform.Linux.Hdr.DlssPresetCatalogue.Recommended or RHI.Platform.Linux.Hdr.DlssPresetCatalogue.FrameGenerationRecommended
            => Language.L("NVIDIA recommended preset"),
        >= 1 and <= 26 => Language.L("Preset {0}", (char)('A' + value - 1)),
        _ => Language.L("Preset 0x{0:X}", value),
    };
}
