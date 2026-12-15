using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace RHI.Platform.Linux.Displays;

/// <summary>One mode a KScreen output offers (<c>kscreen-doctor -j</c>'s <c>modes[]</c>).</summary>
public sealed record KScreenMode(string Id, int Width, int Height, double RefreshHz)
{
    /// <summary>kscreen-doctor's own name for the mode, <c>W</c>x<c>H</c>@<c>refresh rounded</c> (its <c>qRound</c>).</summary>
    public string Name => string.Create(CultureInfo.InvariantCulture,
        $"{Width}x{Height}@{(int)Math.Round(RefreshHz, MidpointRounding.AwayFromZero)}");
}

/// <summary>KWin's adaptive sync policy for an output (libkscreen <c>Output::VrrPolicy</c>: Never 0, Always 1, Automatic 2).</summary>
public enum VrrPolicy { Never = 0, Always = 1, Automatic = 2 }

/// <summary>Where KWin takes an output's colours from (kscreen-doctor <c>colorProfileSource</c> / <c>hdrColorProfileSource</c>).</summary>
public enum ColourProfileSource { Unknown, SRgb, Icc, Edid }

/// <summary>
/// One connected output as KDE Plasma reports it. Read from <c>kscreen-doctor -j</c> (modes, HDR, adaptive sync, the SDR
/// ICC profile path, mirroring) and <c>kscreen-doctor -o</c> (the colour profile sources and the HDR ICC profile, which the
/// JSON leaves out). libkscreen writes <c>hdr</c>, <c>vrrPolicy</c> and <c>iccProfilePath</c> only for an output with that
/// capability, so a missing key means "not supported".
/// </summary>
public sealed record KScreenOutput
{
    public required int Id { get; init; }
    public required string Name { get; init; }
    public bool Enabled { get; init; }
    public bool Connected { get; init; }
    /// <summary>1 = the main display; 0 = none (a disabled output).</summary>
    public int Priority { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public double Scale { get; init; } = 1;
    public IReadOnlyList<KScreenMode> Modes { get; init; } = [];
    public string CurrentModeId { get; init; } = "";
    /// <summary>The output this one mirrors (its <see cref="Id"/>), 0 for none.</summary>
    public int ReplicationSource { get; init; }
    public bool HdrCapable { get; init; }
    public bool HdrOn { get; init; }
    public bool VrrCapable { get; init; }
    public VrrPolicy Vrr { get; init; } = VrrPolicy.Automatic;
    public bool IccCapable { get; init; }
    public string IccProfilePath { get; init; } = "";
    public ColourProfileSource ColourSource { get; init; }
    public ColourProfileSource HdrColourSource { get; init; }
    public string HdrIccProfilePath { get; init; } = "";

    public KScreenMode? Current => Modes.FirstOrDefault(m => m.Id == CurrentModeId);

    public bool IsMain => Priority == 1;
}

/// <summary>
/// #371 #372 #373: reads KDE Plasma's outputs from <c>kscreen-doctor</c>'s answers. Output names and mode ids are checked
/// against the shapes RHI passes back on a command line (kscreen-doctor splits its argument on '.', so a name never holds
/// one); an answer outside them is refused whole (<see cref="UnsafeKScreenAnswerException"/>), never half used.
/// </summary>
public static partial class KScreenOutputs
{
    [GeneratedRegex(@"^[A-Za-z0-9_:-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex OutputNameShape();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,32}$", RegexOptions.CultureInvariant)]
    private static partial Regex ModeIdShape();

    [GeneratedRegex(@"\x1B\[[0-9;]*m", RegexOptions.CultureInvariant)]
    private static partial Regex AnsiColour();

    public static bool IsOutputName(string? name) => name is not null && OutputNameShape().IsMatch(name);

    public static bool IsModeId(string? id) => id is not null && ModeIdShape().IsMatch(id);

    /// <summary>
    /// The connected outputs in <paramref name="json"/> (<c>kscreen-doctor -j</c>), the main display first, then by
    /// position left to right. <paramref name="outputsText"/> (<c>kscreen-doctor -o</c>, colours allowed) adds the colour
    /// profile sources; null leaves them <see cref="ColourProfileSource.Unknown"/>.
    /// </summary>
    public static IReadOnlyList<KScreenOutput> Parse(string json, string? outputsText = null)
    {
        var root = JsonNode.Parse(json) ?? throw new UnsafeKScreenAnswerException();
        var colours = outputsText is null ? new Dictionary<string, TextColours>() : ParseText(outputsText);
        var list = new List<KScreenOutput>();
        foreach (var o in (root["outputs"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (o["connected"]?.GetValue<bool>() == false) continue;
            var name = Text(o["name"]);
            if (!IsOutputName(name)) throw new UnsafeKScreenAnswerException();
            var modes = (o["modes"] as JsonArray ?? []).OfType<JsonObject>().Select(m =>
            {
                var id = Text(m["id"]);
                if (!IsModeId(id)) throw new UnsafeKScreenAnswerException();
                return new KScreenMode(id, Int(m["size"]?["width"]), Int(m["size"]?["height"]), Number(m["refreshRate"]));
            }).ToArray();
            colours.TryGetValue(name, out var c);
            list.Add(new KScreenOutput
            {
                Id = Int(o["id"]),
                Name = name,
                Enabled = o["enabled"]?.GetValue<bool>() ?? true,
                Connected = true,
                Priority = Int(o["priority"]),
                X = Int(o["pos"]?["x"]),
                Y = Int(o["pos"]?["y"]),
                Scale = o["scale"] is null ? 1 : Number(o["scale"]),
                Modes = modes,
                CurrentModeId = Text(o["currentModeId"]),
                ReplicationSource = Int(o["replicationSource"]),
                HdrCapable = o["hdr"] is not null,
                HdrOn = o["hdr"]?.GetValue<bool>() == true,
                VrrCapable = o["vrrPolicy"] is not null,
                Vrr = o["vrrPolicy"] is { } vrr && Enum.IsDefined(typeof(VrrPolicy), Int(vrr)) ? (VrrPolicy)Int(vrr) : VrrPolicy.Automatic,
                IccCapable = o["iccProfilePath"] is not null,
                IccProfilePath = Text(o["iccProfilePath"]),
                ColourSource = c?.Source ?? ColourProfileSource.Unknown,
                HdrColourSource = c?.HdrSource ?? ColourProfileSource.Unknown,
                HdrIccProfilePath = c?.HdrIcc ?? "",
            });
        }
        return list.OrderBy(o => o.Enabled ? 0 : 1).ThenBy(o => o.Priority is > 0 ? o.Priority : int.MaxValue).ThenBy(o => o.X).ToArray();
    }

    private sealed record TextColours(ColourProfileSource Source, ColourProfileSource HdrSource, string HdrIcc);

    /// <summary>
    /// The colour lines of <c>kscreen-doctor -o</c> per output: "Color profile source: EDID", and inside its HDR block
    /// "HDR color profile source: ICC" and "HDR ICC profile: /path" ("none" = no file).
    /// </summary>
    private static Dictionary<string, TextColours> ParseText(string text)
    {
        var result = new Dictionary<string, TextColours>(StringComparer.Ordinal);
        string? output = null;
        ColourProfileSource source = ColourProfileSource.Unknown, hdrSource = ColourProfileSource.Unknown;
        var hdrIcc = "";
        void Flush()
        {
            if (output is not null) result[output] = new TextColours(source, hdrSource, hdrIcc);
        }
        foreach (var raw in AnsiColour().Replace(text, "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("Output:", StringComparison.Ordinal))
            {
                Flush();
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                output = parts.Length > 2 ? parts[2] : null;
                source = hdrSource = ColourProfileSource.Unknown;
                hdrIcc = "";
            }
            else if (line.StartsWith("HDR color profile source:", StringComparison.Ordinal)) hdrSource = Source(After(line));
            else if (line.StartsWith("HDR ICC profile:", StringComparison.Ordinal)) hdrIcc = Path(After(line));
            else if (line.StartsWith("Color profile source:", StringComparison.Ordinal)) source = Source(After(line));
        }
        Flush();
        return result;
    }

    private static string After(string line) => line[(line.IndexOf(':') + 1)..].Trim();

    private static string Path(string value) => value.StartsWith('/') ? value : "";

    private static ColourProfileSource Source(string value) => value.ToUpperInvariant() switch
    {
        "SRGB" => ColourProfileSource.SRgb,
        "ICC" => ColourProfileSource.Icc,
        "EDID" => ColourProfileSource.Edid,
        _ => ColourProfileSource.Unknown
    };

    private static string Text(JsonNode? node) => node is JsonValue value
        ? value.TryGetValue<string>(out var s) ? s : value.ToJsonString()
        : "";

    private static int Int(JsonNode? node)
    {
        if (node is not JsonValue value) return 0;
        if (value.TryGetValue<int>(out var i)) return i;
        if (value.TryGetValue<double>(out var d)) return (int)d;
        return int.TryParse(Text(node), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
    }

    private static double Number(JsonNode? node)
        => node is JsonValue value && value.TryGetValue<double>(out var d) ? d : 0;
}

/// <summary>kscreen-doctor named an output or mode outside the shapes RHI accepts; nothing from that answer is used.</summary>
public sealed class UnsafeKScreenAnswerException() : Exception("kscreen-doctor named an output or mode RHI does not accept.");
