using System.Globalization;

namespace AutoClicker;

/// <summary>
/// Key names. A code is a Windows virtual-key code, plus 0x100 for the numeric keypad Enter
/// (which shares its virtual-key code with the main Enter).
/// </summary>
public static class Keys
{
    public const int LShift = 0xA0, RShift = 0xA1, LCtrl = 0xA2, RCtrl = 0xA3, LAlt = 0xA4, RAlt = 0xA5, LWin = 0x5B, RWin = 0x5C;
    public const int Escape = 0x1B, NumEnter = 0x10D;
    const string Sep = " + ";

    static readonly Dictionary<int, string> Names = new()
    {
        [LCtrl] = "Ctrl", [RCtrl] = "Ctrl droite", [LShift] = "Maj", [RShift] = "Maj droite",
        [LAlt] = "Alt", [RAlt] = "AltGr", [LWin] = "Win", [RWin] = "Win droite",
        [0x05] = "Souris 4", [0x06] = "Souris 5",
        [0x08] = "Retour arrière", [0x09] = "Tab", [0x0D] = "Entrée", [NumEnter] = "Num Entrée", [0x13] = "Pause",
        [0x14] = "Verr maj", [0x1B] = "Échap", [0x20] = "Espace", [0x21] = "Page préc.", [0x22] = "Page suiv.",
        [0x23] = "Fin", [0x24] = "Début", [0x25] = "Gauche", [0x26] = "Haut", [0x27] = "Droite", [0x28] = "Bas",
        [0x2C] = "Impr écran", [0x2D] = "Inser", [0x2E] = "Suppr", [0x5D] = "Menu",
        [0x6A] = "Num *", [0x6B] = "Num plus", [0x6D] = "Num -", [0x6E] = "Num .", [0x6F] = "Num /",
        [0x90] = "Verr num", [0x91] = "Arrêt défil",
        [0xA6] = "Navigateur préc.", [0xA7] = "Navigateur suiv.",
        [0xAD] = "Muet", [0xAE] = "Volume -", [0xAF] = "Volume plus",
        [0xB0] = "Piste suiv.", [0xB1] = "Piste préc.", [0xB2] = "Média stop", [0xB3] = "Lecture/pause",
    };
    static readonly Dictionary<string, int> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Shift"] = LShift, ["Control"] = LCtrl, ["Windows"] = LWin, ["Enter"] = 0x0D, ["Entree"] = 0x0D,
        ["Esc"] = 0x1B, ["Escape"] = 0x1B, ["Echap"] = 0x1B, ["Space"] = 0x20, ["Del"] = 0x2E, ["Delete"] = 0x2E,
        ["Backspace"] = 0x08, ["Up"] = 0x26, ["Down"] = 0x28, ["Left"] = 0x25, ["Right"] = 0x27,
        ["Home"] = 0x24, ["End"] = 0x23, ["PageUp"] = 0x21, ["PageDown"] = 0x22, ["Insert"] = 0x2D,
    };
    static readonly HashSet<int> Extended =
        [0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2C, 0x2D, 0x2E, 0x5B, 0x5C, 0x5D, 0x6F, 0x90, RCtrl, RAlt, NumEnter];

    static Keys()
    {
        for (int i = 1; i <= 24; i++) Names[0x6F + i] = "F" + i;
        for (int i = 0; i <= 9; i++) { Names[0x30 + i] = i.ToString(); Names[0x60 + i] = "Num " + i; }
        for (char c = 'A'; c <= 'Z'; c++) Names[c] = c.ToString();
    }

    public static bool IsModifier(int code) => code is >= LShift and <= RAlt or LWin or RWin;
    public static bool IsExtended(int code) => Extended.Contains(code) || code is >= 0xA6 and <= 0xB7;

    public static string Name(int code)
    {
        if (Names.TryGetValue(code, out var n)) return n;
        var ch = (char)(Native.MapVirtualKeyExW((uint)code, 2, Native.GetKeyboardLayout(0)) & 0x7FFF);
        return ch > ' ' ? char.ToUpper(ch).ToString() : "Touche 0x" + code.ToString("X2");
    }

    public static string Format(IEnumerable<int> codes) => string.Join(Sep, codes.Select(Name));

    /// <summary>Reads "Ctrl + C" (or "Ctrl+C"). Returns null if a key is unknown or the text is empty.</summary>
    public static int[]? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        var parts = text.Contains(Sep) ? text.Split(Sep) : text.Length > 1 ? text.Split('+') : [text];
        var codes = new List<int>();
        foreach (var raw in parts)
        {
            if (Find(raw.Trim()) is not int code) return null;
            codes.Add(code);
        }
        return codes.ToArray();
    }

    static int? Find(string name)
    {
        if (name.Length == 0) return null;
        foreach (var (code, n) in Names)
            if (n.Equals(name, StringComparison.OrdinalIgnoreCase)) return code;
        if (Aliases.TryGetValue(name, out var a)) return a;
        if (name.StartsWith("Touche 0x", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(name[9..], NumberStyles.HexNumber, null, out var hex) && hex is > 0 and < 255) return hex;
        // Punctuation keys: their name depends on the keyboard layout.
        for (int vk = 0xBA; vk <= 0xE2; vk++)
            if (Name(vk).Equals(name, StringComparison.OrdinalIgnoreCase)) return vk;
        return null;
    }
}

[Flags] public enum Mods { None = 0, Ctrl = 1, Shift = 2, Alt = 4, Win = 8 }

public readonly record struct Hotkey(Mods Mods, int Key)
{
    public static Mods ModOf(int code) => code switch
    {
        Keys.LCtrl or Keys.RCtrl => Mods.Ctrl,
        Keys.LShift or Keys.RShift => Mods.Shift,
        Keys.LAlt or Keys.RAlt => Mods.Alt,
        Keys.LWin or Keys.RWin => Mods.Win,
        _ => Mods.None,
    };

    public static Hotkey? Parse(string? text)
    {
        if (Keys.Parse(text) is not { } codes || Keys.IsModifier(codes[^1])) return null;
        return new(codes[..^1].Aggregate(Mods.None, (m, c) => m | ModOf(c)), codes[^1]);
    }
}
