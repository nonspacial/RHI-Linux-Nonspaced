using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Hdr;
using RHI.Platform.Linux.Paths;

namespace RHI.Platform.Linux.Displays;

/// <summary>One monitor as a desktop RHI can't change monitors on reports it (read only).</summary>
/// <param name="Model">The monitor's own name when the desktop gives one (Mutter's display-name), else null.</param>
public sealed record ReadOnlyMonitor(string Name, bool Main, int Width, int Height, double RefreshHz, string? Model = null);

/// <summary>Which tool a read-only list came from.</summary>
public enum ReadOnlyMonitorTool { None, Mutter, WlrRandr, Xrandr }

/// <summary>
/// G1 (#371, upstream's Monitors list off KDE Plasma): the connected monitors, their current mode and the main display, read
/// only, on the desktops RHI does not change monitors on. GNOME Wayland: Mutter's <c>org.gnome.Mutter.DisplayConfig
/// GetCurrentState</c> on the session bus (through <c>busctl --user … --json=short</c>); wlroots: <c>wlr-randr --json</c>; an X11
/// session: <c>xrandr --query</c>. Each answer is parsed, never run; a name RHI wouldn't show is dropped.
/// </summary>
public static partial class ReadOnlyMonitors
{
    [GeneratedRegex(@"^(?<name>\S+) connected(?<primary> primary)?(?: (?<w>\d+)x(?<h>\d+)\+-?\d+\+-?\d+)?", RegexOptions.CultureInvariant)]
    private static partial Regex XrandrOutput();

    [GeneratedRegex(@"^\s+(?<w>\d+)x(?<h>\d+)\S*\s+(?<rates>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex XrandrMode();

    [GeneratedRegex(@"^[A-Za-z0-9_.:-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex NameShape();

    /// <summary><c>xrandr --query</c>: each connected output, its current mode (the rate marked <c>*</c>) and the primary one.</summary>
    public static IReadOnlyList<ReadOnlyMonitor> ParseXrandr(string text)
    {
        var list = new List<ReadOnlyMonitor>();
        string? name = null;
        var primary = false;
        int width = 0, height = 0;
        double? rate = null;
        void Flush()
        {
            if (name is not null && NameShape().IsMatch(name)) list.Add(new(name, primary, width, height, rate ?? 0));
            name = null;
        }
        foreach (var line in text.Split('\n'))
        {
            if (XrandrOutput().Match(line) is { Success: true } o)
            {
                Flush();
                name = o.Groups["name"].Value;
                primary = o.Groups["primary"].Success;
                width = o.Groups["w"].Success ? int.Parse(o.Groups["w"].Value, CultureInfo.InvariantCulture) : 0;
                height = o.Groups["h"].Success ? int.Parse(o.Groups["h"].Value, CultureInfo.InvariantCulture) : 0;
                rate = null;
                continue;
            }
            if (!line.StartsWith(' ') && line.Length > 0 && !line.StartsWith('\t')) { Flush(); continue; } // a disconnected output, the Screen line
            if (name is null || rate is not null || XrandrMode().Match(line) is not { Success: true } m) continue;
            foreach (var token in m.Groups["rates"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!token.Contains('*')) continue;
                if (double.TryParse(token.TrimEnd('*', '+'), NumberStyles.Float, CultureInfo.InvariantCulture, out var hz)) rate = hz;
                width = int.Parse(m.Groups["w"].Value, CultureInfo.InvariantCulture);
                height = int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture);
            }
        }
        Flush();
        return list.OrderBy(m => m.Main ? 0 : 1).ToArray();
    }

    /// <summary>
    /// Mutter's <c>GetCurrentState</c> as <c>busctl --json=short</c> writes it (signature
    /// <c>(ua((ssss)a(siiddada{sv})a{sv})a(iiduba(ssss)a{sv})a{sv})</c>): each monitor's connector, its mode marked
    /// <c>is-current</c>, its display-name, and the primary logical monitor. A monitor with no current mode is off.
    /// </summary>
    public static IReadOnlyList<ReadOnlyMonitor> ParseMutter(string json)
    {
        var data = JsonNode.Parse(json)?["data"] as JsonArray ?? throw new FormatException("not GetCurrentState");
        var primary = (data[2] as JsonArray ?? []).OfType<JsonArray>()
            .Where(l => l[4]?.GetValue<bool>() == true)
            .SelectMany(l => (l[5] as JsonArray ?? []).OfType<JsonArray>().Select(spec => spec[0]?.GetValue<string>()))
            .ToHashSet(StringComparer.Ordinal);
        var list = new List<ReadOnlyMonitor>();
        foreach (var monitor in (data[1] as JsonArray ?? []).OfType<JsonArray>())
        {
            var connector = (monitor[0] as JsonArray)?[0]?.GetValue<string>() ?? "";
            if (!NameShape().IsMatch(connector)) continue;
            var current = (monitor[1] as JsonArray ?? []).OfType<JsonArray>()
                .FirstOrDefault(mode => mode[6]?["is-current"]?["data"]?.GetValue<bool>() == true);
            if (current is null) continue;
            var model = monitor[2]?["display-name"]?["data"]?.GetValue<string>();
            list.Add(new(connector, primary.Contains(connector), current[1]?.GetValue<int>() ?? 0, current[2]?.GetValue<int>() ?? 0, current[3]?.GetValue<double>() ?? 0,
                string.IsNullOrWhiteSpace(model) || model.Any(char.IsControl) ? null : model));
        }
        return list.OrderBy(m => m.Main ? 0 : 1).ToArray();
    }

    /// <summary><c>wlr-randr --json</c>: each enabled output and its current mode (wlroots has no primary output).</summary>
    public static IReadOnlyList<ReadOnlyMonitor> ParseWlr(string json)
        => (JsonNode.Parse(json) as JsonArray ?? []).OfType<JsonObject>()
            .Where(o => o["enabled"]?.GetValue<bool>() != false && NameShape().IsMatch(o["name"]?.GetValue<string>() ?? ""))
            .Select(o => (Name: o["name"]?.GetValue<string>() ?? "", Mode: (o["modes"] as JsonArray ?? []).OfType<JsonObject>()
                .FirstOrDefault(m => m["current"]?.GetValue<bool>() == true)))
            .Where(x => x.Mode is not null)
            .Select(x => new ReadOnlyMonitor(x.Name, false, x.Mode!["width"]?.GetValue<int>() ?? 0, x.Mode["height"]?.GetValue<int>() ?? 0,
                x.Mode["refresh"]?.GetValue<double>() ?? 0))
            .ToArray();

    /// <summary>The tool for the desktop: GNOME on Wayland → Mutter, a wlroots compositor → wlr-randr, an X11 session → xrandr.</summary>
    public static ReadOnlyMonitorTool ToolFor(LinuxHdrHostSnapshot host, Func<string, string?> environment)
    {
        var desktop = host.Desktop ?? "";
        if (desktop.Contains("KDE", StringComparison.OrdinalIgnoreCase)) return ReadOnlyMonitorTool.None; // kscreen-doctor does it
        if (host.WaylandSession && desktop.Contains("GNOME", StringComparison.OrdinalIgnoreCase)) return ReadOnlyMonitorTool.Mutter;
        if (DisplayModeSwitcher.ToolFor(host) == DisplayTool.WlrRandr) return ReadOnlyMonitorTool.WlrRandr;
        if (!host.WaylandSession && !string.IsNullOrEmpty(environment("DISPLAY"))) return ReadOnlyMonitorTool.Xrandr;
        return ReadOnlyMonitorTool.None;
    }

    internal static (string Program, string[] Arguments) Command(ReadOnlyMonitorTool tool) => tool switch
    {
        ReadOnlyMonitorTool.Mutter => ("busctl", ["--user", "--json=short", "call", "org.gnome.Mutter.DisplayConfig", "/org/gnome/Mutter/DisplayConfig",
            "org.gnome.Mutter.DisplayConfig", "GetCurrentState"]),
        ReadOnlyMonitorTool.WlrRandr => ("wlr-randr", ["--json"]),
        ReadOnlyMonitorTool.Xrandr => ("xrandr", ["--query"]),
        _ => ("", [])
    };

    /// <summary>
    /// Reads the list with the desktop's tool (found on PATH, absolute folders only, a 10 s limit), or null when there is
    /// none or it fails. <paramref name="run"/> is a seam: tests answer with recorded output.
    /// </summary>
    public static async Task<(ReadOnlyMonitorTool Tool, IReadOnlyList<ReadOnlyMonitor> Monitors)?> ReadAsync(LinuxHdrHostSnapshot host,
        Func<string, string?>? environment = null, Func<string, IReadOnlyList<string>, CancellationToken, Task<ExternalProcessResult>>? run = null,
        CancellationToken cancellationToken = default)
    {
        environment ??= LinuxPaths.Environment;
        var tool = ToolFor(host, environment);
        if (tool == ReadOnlyMonitorTool.None) return null;
        var (program, arguments) = Command(tool);
        var path = (environment("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(Path.IsPathRooted).Select(dir => Path.Combine(dir, program)).FirstOrDefault(File.Exists);
        if (path is null) return null;
        run ??= (p, a, ct) =>
        {
            var psi = new ProcessStartInfo(p);
            foreach (var argument in a) psi.ArgumentList.Add(argument);
            return ExternalProcess.RunAsync(psi, TimeSpan.FromSeconds(10), ct);
        };
        try
        {
            var result = await run(path, arguments, cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0) return null;
            return (tool, tool switch
            {
                ReadOnlyMonitorTool.Mutter => ParseMutter(result.StandardOutput),
                ReadOnlyMonitorTool.WlrRandr => ParseWlr(result.StandardOutput),
                _ => ParseXrandr(result.StandardOutput)
            });
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or FormatException
                                       or System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
        {
            AppLog.Warn("displays", $"could not read the monitors with {program}", ex);
            return null;
        }
    }
}
