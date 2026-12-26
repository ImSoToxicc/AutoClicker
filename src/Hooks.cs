using System.Runtime.InteropServices;
using static AutoClicker.Native;

namespace AutoClicker;

public enum MouseEvent { Move, Down, Up, Wheel, HWheel }

public readonly record struct MouseInfo(MouseEvent Type, int X, int Y, MouseButton Button, int Delta);

/// <summary>
/// Listens to the keyboard and mouse system-wide, on its own thread so the emergency stop responds
/// even when the UI is busy. Our own simulated events are ignored. Nothing is stored unless a recording is running.
/// </summary>
public static class Hooks
{
    const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14, LLKHF_EXTENDED = 0x01, LLKHF_UP = 0x80;
    const uint WM_QUIT = 0x0012, ReinstallMessage = 0x8001;

    static readonly HookProc KeyProcRef = KeyProc, MouseProcRef = MouseProc; // kept alive for Windows
    static nint _keyHook, _mouseHook;
    static uint _thread;

    static readonly HashSet<int> Down = [];      // keys physically held down
    static readonly HashSet<int> Swallowed = []; // keys whose release must be hidden too

    /// <summary>While set, receives every key. Returns true to hide the key from applications.</summary>
    public static volatile Func<int, bool, bool>? KeyFilter;
    /// <summary>While set, receives every mouse event. Returns true to hide the event.</summary>
    public static volatile Func<MouseInfo, bool>? MouseFilter;
    /// <summary>Called when a key goes down or up. Returns true if it is one of our shortcuts (then hidden).</summary>
    public static volatile Func<Hotkey, bool, bool>? HotkeyHandler;
    public static volatile Recorder? Recorder;

    public static void Start()
    {
        var ready = new ManualResetEventSlim();
        new Thread(() =>
        {
            _thread = GetCurrentThreadId();
            Install();
            ready.Set();
            while (GetMessageW(out var msg, 0, 0, 0) > 0)
                if (msg.message == ReinstallMessage) Install();
            Remove();
        }) { IsBackground = true, Name = "Hooks", Priority = ThreadPriority.Highest }.Start();
        ready.Wait();
    }

    /// <summary>Windows may silently remove a hook it finds too slow, so it is installed again before each start.</summary>
    public static void Refresh() => PostThreadMessageW(_thread, ReinstallMessage, 0, 0);
    public static void Stop() => PostThreadMessageW(_thread, WM_QUIT, 0, 0);

    static void Install()
    {
        Remove();
        var module = GetModuleHandleW(null);
        _keyHook = SetWindowsHookExW(WH_KEYBOARD_LL, KeyProcRef, module, 0);
        _mouseHook = SetWindowsHookExW(WH_MOUSE_LL, MouseProcRef, module, 0);
    }

    static void Remove()
    {
        if (_keyHook != 0) UnhookWindowsHookEx(_keyHook);
        if (_mouseHook != 0) UnhookWindowsHookEx(_mouseHook);
        _keyHook = _mouseHook = 0;
    }

    static nint KeyProc(int code, nint w, nint l)
    {
        if (code >= 0)
        {
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(l);
            // 0x200: the fake Ctrl that Windows adds before AltGr.
            if (k.dwExtraInfo != Input.Signature && (k.scanCode & 0x200) == 0)
            {
                int key = (int)k.vkCode;
                if (key == 0x0D && (k.flags & LLKHF_EXTENDED) != 0) key = Keys.NumEnter;
                if (OnKey(key, (k.flags & LLKHF_UP) == 0)) return 1;
            }
        }
        return CallNextHookEx(_keyHook, code, w, l);
    }

    static bool OnKey(int key, bool down)
    {
        bool first = down ? Down.Add(key) : Down.Remove(key);
        if (KeyFilter is { } filter)
        {
            bool hide = filter(key, down);
            if (hide && down) Swallowed.Add(key);
            if (!down && Swallowed.Remove(key)) return true;
            return hide;
        }
        if (down)
        {
            if (!first) return Swallowed.Contains(key); // auto-repeat
            if (!Keys.IsModifier(key) && HotkeyHandler?.Invoke(new(CurrentMods(), key), true) == true)
            {
                Swallowed.Add(key);
                return true;
            }
        }
        else if (Swallowed.Remove(key))
        {
            HotkeyHandler?.Invoke(new(CurrentMods(), key), false);
            return true;
        }
        Recorder?.OnKey(key, down);
        return false;
    }

    static Mods CurrentMods()
    {
        // A release can be missed (locked screen, elevated window), so check again.
        Down.RemoveWhere(k => Keys.IsModifier(k) && GetAsyncKeyState(k) >= 0);
        return Down.Aggregate(Mods.None, (m, k) => m | Hotkey.ModOf(k));
    }

    static nint MouseProc(int code, nint w, nint l)
    {
        if (code >= 0)
        {
            var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(l);
            if (m.dwExtraInfo != Input.Signature && ToInfo((int)w, m) is { } info && OnMouse(info)) return 1;
        }
        return CallNextHookEx(_mouseHook, code, w, l);
    }

    static MouseInfo? ToInfo(int msg, in MSLLHOOKSTRUCT m)
    {
        int hi = m.mouseData >> 16;
        var x = hi == 2 ? MouseButton.X2 : MouseButton.X1;
        (MouseEvent, MouseButton, int)? e = msg switch
        {
            // WM_MOUSEMOVE, then down/up for left, right, middle and side buttons, then the two wheels
            0x200 => (MouseEvent.Move, default, 0),
            0x201 => (MouseEvent.Down, MouseButton.Left, 0),
            0x202 => (MouseEvent.Up, MouseButton.Left, 0),
            0x204 => (MouseEvent.Down, MouseButton.Right, 0),
            0x205 => (MouseEvent.Up, MouseButton.Right, 0),
            0x207 => (MouseEvent.Down, MouseButton.Middle, 0),
            0x208 => (MouseEvent.Up, MouseButton.Middle, 0),
            0x20B => (MouseEvent.Down, x, 0),
            0x20C => (MouseEvent.Up, x, 0),
            0x20A => (MouseEvent.Wheel, default, hi),
            0x20E => (MouseEvent.HWheel, default, hi),
            _ => null,
        };
        return e is var (type, button, delta) ? new(type, m.pt.X, m.pt.Y, button, delta) : null;
    }

    static bool OnMouse(MouseInfo e)
    {
        if (MouseFilter is { } filter) return filter(e);
        if (e.Button >= MouseButton.X1)
        {
            // Side buttons can be used as shortcuts.
            int key = e.Button == MouseButton.X1 ? 5 : 6;
            if (e.Type == MouseEvent.Down && HotkeyHandler?.Invoke(new(CurrentMods(), key), true) == true)
            {
                Swallowed.Add(key);
                return true;
            }
            if (e.Type == MouseEvent.Up && Swallowed.Remove(key))
            {
                HotkeyHandler?.Invoke(new(CurrentMods(), key), false);
                return true;
            }
        }
        Recorder?.OnMouse(e);
        return false;
    }
}
