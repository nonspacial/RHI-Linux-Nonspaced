using System.Globalization;

namespace RHI.Platform.Linux.Overlay;

/// <summary>
/// w15/overlay (#315, upstream <c>RhiOverlayHotkey</c>): the RHI overlay's key in upstream's saved form, "vk,ctrl,shift,alt"
/// (a Windows virtual-key code, as ReShade's keys). Linux's default is Ctrl + Alt + G ("71,1,0,1"; upstream's is Alt + `,
/// which KDE uses and whose key moves on non-US layouts: <see cref="DefaultText"/>). On Linux it is handed to the desktop as
/// the GlobalShortcuts portal's trigger (the XDG shortcuts format: "CTRL+ALT+g") or as KGlobalAccel's Qt key code.
/// </summary>
public readonly record struct OverlayKey(int VirtualKey, bool Ctrl, bool Shift, bool Alt)
{
    /// <summary>
    /// RHI Linux's default, Ctrl + Alt + G (owner's decision, 2026-12-16): free in the shipped defaults of Plasma 6, GNOME,
    /// Cinnamon, XFCE, MATE, Budgie, COSMIC, Hyprland, Sway and i3, and of Steam's, MangoHud's, ReShade's and vkBasalt's keys.
    /// </summary>
    public const string DefaultText = "71,1,0,1";

    /// <summary>Upstream's default, Alt + ` (VK_OEM_3): KDE's "Walk Through Windows of Current Application".</summary>
    public const string UpstreamDefaultText = "192,0,0,1";

    public static OverlayKey Default => Parse(DefaultText)!.Value;

    /// <summary>The key from its saved form; null when it isn't one, or names a key RHI can't hand to the desktop.</summary>
    public static OverlayKey? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 4) return null;
        var numbers = new int[4];
        for (var i = 0; i < 4; i++)
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i])) return null;
        var key = new OverlayKey(numbers[0], numbers[1] != 0, numbers[2] != 0, numbers[3] != 0);
        return Keys.ContainsKey(key.VirtualKey) ? key : null;
    }

    /// <summary>The saved form, "vk,ctrl,shift,alt".</summary>
    public string ToText() => string.Create(CultureInfo.InvariantCulture, $"{VirtualKey},{(Ctrl ? 1 : 0)},{(Shift ? 1 : 0)},{(Alt ? 1 : 0)}");

    /// <summary>Whether RHI knows <paramref name="virtualKey"/> (its desktop names).</summary>
    public static bool Known(int virtualKey) => Keys.ContainsKey(virtualKey);

    private static bool FunctionKey(int vk) => vk is >= 112 and <= 135;

    /// <summary>
    /// Upstream's rule for the overlay key: with Ctrl or Alt (or Shift with an F key), so games and other programs still get
    /// the key on its own while RHI holds it.
    /// </summary>
    public bool HasModifier => Ctrl || Alt || (Shift && FunctionKey(VirtualKey));

    /// <summary>"Alt + `", as upstream shows it.</summary>
    public string Display()
    {
        var parts = new List<string>(4);
        if (Ctrl) parts.Add("Ctrl");
        if (Shift) parts.Add("Shift");
        if (Alt) parts.Add("Alt");
        parts.Add(Keys.TryGetValue(VirtualKey, out var k) ? k.Name : "?");
        return string.Join(" + ", parts);
    }

    /// <summary>The portal's trigger, the XDG shortcuts format (modifiers, then the key's XKB keysym name): "ALT+grave".</summary>
    public string XdgTrigger()
    {
        var parts = new List<string>(4);
        if (Ctrl) parts.Add("CTRL");
        if (Alt) parts.Add("ALT");
        if (Shift) parts.Add("SHIFT");
        parts.Add(Keys[VirtualKey].Keysym);
        return string.Join('+', parts);
    }

    /// <summary>KGlobalAccel's key: Qt's key code with Qt's modifier bits (Shift 0x02000000, Ctrl 0x04000000, Alt 0x08000000).</summary>
    public int QtKey()
    {
        var code = Keys[VirtualKey].Qt;
        if (Shift) code |= 0x02000000;
        if (Ctrl) code |= 0x04000000;
        if (Alt) code |= 0x08000000;
        return code;
    }

    private readonly record struct KeyNames(string Name, string Keysym, int Qt);

    // Windows virtual-key code -> shown name, XKB keysym, Qt key (Qt::Key; the keypad keys carry Qt::KeypadModifier).
    private static readonly Dictionary<int, KeyNames> Keys = Build();

    private static Dictionary<int, KeyNames> Build()
    {
        var keys = new Dictionary<int, KeyNames>
        {
            [9] = new("Tab", "Tab", 0x01000001),
            [13] = new("Enter", "Return", 0x01000004),
            [19] = new("Pause", "Pause", 0x01000008),
            [32] = new("Space", "space", 0x20),
            [33] = new("Page Up", "Prior", 0x01000016),
            [34] = new("Page Down", "Next", 0x01000017),
            [35] = new("End", "End", 0x01000011),
            [36] = new("Home", "Home", 0x01000010),
            [37] = new("Left", "Left", 0x01000012),
            [38] = new("Up", "Up", 0x01000013),
            [39] = new("Right", "Right", 0x01000014),
            [40] = new("Down", "Down", 0x01000015),
            [44] = new("Print Screen", "Print", 0x01000009),
            [45] = new("Insert", "Insert", 0x01000006),
            [46] = new("Delete", "Delete", 0x01000007),
            [106] = new("Num *", "KP_Multiply", 0x20000000 | 0x2a),
            [107] = new("Num +", "KP_Add", 0x20000000 | 0x2b),
            [109] = new("Num -", "KP_Subtract", 0x20000000 | 0x2d),
            [110] = new("Num .", "KP_Decimal", 0x20000000 | 0x2e),
            [111] = new("Num /", "KP_Divide", 0x20000000 | 0x2f),
            [145] = new("Scroll Lock", "Scroll_Lock", 0x01000026),
            [186] = new(";", "semicolon", 0x3b),
            [187] = new("=", "equal", 0x3d),
            [188] = new(",", "comma", 0x2c),
            [189] = new("-", "minus", 0x2d),
            [190] = new(".", "period", 0x2e),
            [191] = new("/", "slash", 0x2f),
            [192] = new("`", "grave", 0x60),
            [219] = new("[", "bracketleft", 0x5b),
            [220] = new("\\", "backslash", 0x5c),
            [221] = new("]", "bracketright", 0x5d),
            [222] = new("'", "apostrophe", 0x27),
        };
        for (var d = 0; d <= 9; d++)
        {
            keys[48 + d] = new(d.ToString(CultureInfo.InvariantCulture), d.ToString(CultureInfo.InvariantCulture), 0x30 + d);
            keys[96 + d] = new("Num " + d.ToString(CultureInfo.InvariantCulture), "KP_" + d.ToString(CultureInfo.InvariantCulture), 0x20000000 | (0x30 + d));
        }
        for (var c = 'A'; c <= 'Z'; c++) keys[c] = new(c.ToString(), char.ToLowerInvariant(c).ToString(), c);
        for (var f = 1; f <= 24; f++)
        {
            var name = "F" + f.ToString(CultureInfo.InvariantCulture);
            keys[111 + f] = new(name, name, 0x01000030 + f - 1);
        }
        return keys;
    }
}
