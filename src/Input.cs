using System.Runtime.InteropServices;
using static AutoClicker.Native;

namespace AutoClicker;

public enum MouseButton { Left, Right, Middle, X1, X2 }

/// <summary>
/// Sends mouse and keyboard input to the system (SendInput), hence to any application.
/// Remembers what is held down so everything is released at the end, even after an emergency stop.
/// </summary>
public sealed class Input
{
    /// <summary>Marks our own events, so shortcuts and the recorder ignore them.</summary>
    public const nint Signature = 0x41434C4B;

    readonly HashSet<int> _keys = [];
    readonly HashSet<MouseButton> _buttons = [];

    static void Send(params INPUT[] inputs) => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());

    static INPUT Mouse(uint flags, int dx = 0, int dy = 0, int data = 0) => new()
    {
        type = 0,
        u = new() { mi = new() { dx = dx, dy = dy, mouseData = data, dwFlags = flags, dwExtraInfo = Signature } },
    };

    public static (int X, int Y) Cursor() { GetCursorPos(out var p); return (p.X, p.Y); }

    public void MoveTo(int x, int y)
    {
        var (vx, vy, w, h) = VirtualScreen();
        x = Math.Clamp(x, vx, vx + w - 1);
        y = Math.Clamp(y, vy, vy + h - 1);
        int nx = (int)(((long)(x - vx) * 65536 + 32768) / w), ny = (int)(((long)(y - vy) * 65536 + 32768) / h);
        Send(Mouse(0x0001 | 0x8000 | 0x4000, nx, ny)); // MOVE | ABSOLUTE | VIRTUALDESK
    }

    public void MoveBy(int dx, int dy) => Send(Mouse(0x0001, dx, dy));

    public void Button(MouseButton b, bool down)
    {
        if (down) _buttons.Add(b); else _buttons.Remove(b);
        // If Windows swaps the buttons (left-handed), SendInput swaps them too: compensate.
        if (b <= MouseButton.Right && GetSystemMetrics(23) != 0) b = 1 - b;
        Send(b switch
        {
            MouseButton.Left => Mouse(down ? 0x0002u : 0x0004u),
            MouseButton.Right => Mouse(down ? 0x0008u : 0x0010u),
            MouseButton.Middle => Mouse(down ? 0x0020u : 0x0040u),
            _ => Mouse(down ? 0x0080u : 0x0100u, data: b == MouseButton.X1 ? 1 : 2),
        });
    }

    public void Wheel(int delta, bool horizontal) => Send(Mouse(horizontal ? 0x1000u : 0x0800u, data: delta));

    public void Key(int code, bool down)
    {
        if (down) _keys.Add(code); else _keys.Remove(code);
        int vk = code & 0xFF;
        var layout = GetKeyboardLayout(GetWindowThreadProcessId(GetForegroundWindow(), out _));
        uint scan = code switch { 0x2C => 0x37, 0x13 => 0x45, 0x90 => 0x45, _ => MapVirtualKeyExW((uint)vk, 0, layout) & 0xFF };
        // Hardware scan code (games need it), except for keys that have no reliable one.
        bool byScan = scan != 0 && code != 0x13 && code is not (>= 0x60 and <= 0x6E) && code is not (>= 0xA6 and <= 0xB7);
        uint flags = (down ? 0u : 2u) | (Keys.IsExtended(code) ? 1u : 0u) | (byScan ? 8u : 0u);
        Send(new INPUT
        {
            type = 1,
            u = new() { ki = new() { wVk = byScan ? (ushort)0 : (ushort)vk, wScan = (ushort)scan, dwFlags = flags, dwExtraInfo = Signature } },
        });
    }

    /// <summary>Types a character whatever the keyboard layout (accents and emoji included).</summary>
    public void Char(char c)
    {
        INPUT Unicode(uint flags) => new()
        {
            type = 1,
            u = new() { ki = new() { wScan = c, dwFlags = 4 | flags, dwExtraInfo = Signature } },
        };
        Send(Unicode(0), Unicode(2));
    }

    public void ReleaseAll()
    {
        foreach (var b in _buttons.ToArray()) Button(b, false);
        foreach (var k in _keys.ToArray()) Key(k, false);
    }
}
