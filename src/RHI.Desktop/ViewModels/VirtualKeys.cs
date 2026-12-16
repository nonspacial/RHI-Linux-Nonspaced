namespace RHI.Desktop.ViewModels;

/// <summary>
/// Avalonia's keys as Windows virtual-key codes, the form upstream saves keys in: Uplift's NR hotkey and the RHI overlay key
/// (w15/overlay fix round 1, C16: one map for both).
/// </summary>
public static class VirtualKeys
{
    /// <summary>The key's virtual-key code, or null for a key with none here (modifiers, the Windows keys, Escape, Backspace…).</summary>
    public static int? Of(Avalonia.Input.Key key) => KeyCodes.TryGetValue(key, out var vk) ? vk : null;

    private static readonly IReadOnlyDictionary<Avalonia.Input.Key, int> KeyCodes = BuildKeyCodes();

    private static Dictionary<Avalonia.Input.Key, int> BuildKeyCodes()
    {
        var codes = new Dictionary<Avalonia.Input.Key, int>();
        for (var i = 0; i < 26; i++) codes[Avalonia.Input.Key.A + i] = 0x41 + i;
        for (var i = 0; i < 10; i++) codes[Avalonia.Input.Key.D0 + i] = 0x30 + i;
        for (var i = 0; i < 10; i++) codes[Avalonia.Input.Key.NumPad0 + i] = 0x60 + i;
        for (var i = 0; i < 24; i++) codes[Avalonia.Input.Key.F1 + i] = 0x70 + i;
        foreach (var (key, vk) in new (Avalonia.Input.Key, int)[]
                 {
                     (Avalonia.Input.Key.Multiply, 0x6A), (Avalonia.Input.Key.Add, 0x6B), (Avalonia.Input.Key.Subtract, 0x6D),
                     (Avalonia.Input.Key.Decimal, 0x6E), (Avalonia.Input.Key.Divide, 0x6F),
                     (Avalonia.Input.Key.Insert, 0x2D), (Avalonia.Input.Key.Delete, 0x2E), (Avalonia.Input.Key.Home, 0x24),
                     (Avalonia.Input.Key.End, 0x23), (Avalonia.Input.Key.PageUp, 0x21), (Avalonia.Input.Key.PageDown, 0x22),
                     (Avalonia.Input.Key.Pause, 0x13), (Avalonia.Input.Key.Scroll, 0x91), (Avalonia.Input.Key.NumLock, 0x90),
                     (Avalonia.Input.Key.CapsLock, 0x14), (Avalonia.Input.Key.PrintScreen, 0x2C), (Avalonia.Input.Key.Space, 0x20),
                     (Avalonia.Input.Key.Left, 0x25), (Avalonia.Input.Key.Up, 0x26), (Avalonia.Input.Key.Right, 0x27), (Avalonia.Input.Key.Down, 0x28),
                     (Avalonia.Input.Key.OemSemicolon, 0xBA), (Avalonia.Input.Key.OemPlus, 0xBB), (Avalonia.Input.Key.OemComma, 0xBC),
                     (Avalonia.Input.Key.OemMinus, 0xBD), (Avalonia.Input.Key.OemPeriod, 0xBE), (Avalonia.Input.Key.OemQuestion, 0xBF),
                     (Avalonia.Input.Key.OemTilde, 0xC0), (Avalonia.Input.Key.OemOpenBrackets, 0xDB), (Avalonia.Input.Key.OemPipe, 0xDC),
                     (Avalonia.Input.Key.OemCloseBrackets, 0xDD), (Avalonia.Input.Key.OemQuotes, 0xDE), (Avalonia.Input.Key.OemBackslash, 0xE2),
                 })
            codes[key] = vk;
        return codes;
    }
}
