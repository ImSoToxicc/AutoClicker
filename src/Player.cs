using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using static AutoClicker.Native;

namespace AutoClicker;

/// <summary>A problem to show to the user as is.</summary>
public sealed class MacroException(string message, int step = -1) : Exception(message)
{
    /// <summary>Index of the faulty step, or -1.</summary>
    public int Step => step;
}

/// <summary>Runs a macro on the calling thread until it ends, fails or is cancelled.</summary>
public sealed class Player : IDisposable
{
    readonly Step[] _steps;
    readonly int[] _jump;
    readonly Macro _macro;
    readonly CancellationToken _ct;
    readonly Clock _clock;
    readonly Input _input = new();
    readonly Random _random = new();
    readonly Dictionary<string, Pattern> _patterns = [];
    readonly double _speed;

    readonly int _from;

    public volatile Step? Current;
    /// <summary>Number of the current run, starting at 1.</summary>
    public volatile int Lap;

    /// <param name="from">First step played during the first run.</param>
    public Player(Macro macro, CancellationToken ct, int from = 0)
    {
        _from = from;
        _macro = macro;
        _steps = macro.Steps.ToArray();
        _jump = Link(_steps);
        _ct = ct;
        _clock = new(ct);
        _speed = Math.Clamp(macro.Speed, 0.05, 100);
    }

    /// <summary>
    /// Links each block start to its end. Loop and EndLoop point to each other; IfX points to Else or EndIf;
    /// Else points to EndIf; Break points to the EndLoop of its loop.
    /// </summary>
    public static int[] Link(IReadOnlyList<Step> steps)
    {
        var jump = new int[steps.Count];
        var open = new Stack<int>();
        var breaks = new List<(int Break, int Loop)>();
        for (int i = 0; i < steps.Count; i++)
        {
            var kind = steps[i].Kind;
            MacroException Error(string m) => new(T($"Étape {i + 1} : {m}", $"Step {i + 1}: {m}"), i);
            if (steps[i].Opens) open.Push(i);
            else if (kind == Kind.EndLoop)
            {
                if (open.Count == 0 || steps[open.Peek()].Kind != Kind.Loop) throw Error(T("cette fin de boucle ne correspond à aucune boucle ouverte.", "this end of loop does not match any open loop."));
                int start = open.Pop();
                jump[start] = i; jump[i] = start;
            }
            else if (kind == Kind.Else)
            {
                if (open.Count == 0 || steps[open.Peek()].Kind is Kind.Loop or Kind.Else) throw Error(T("ce « Sinon » n'est pas dans une condition.", "this \"Otherwise\" is not inside a condition."));
                jump[open.Pop()] = i;
                open.Push(i);
            }
            else if (kind == Kind.EndIf)
            {
                if (open.Count == 0 || steps[open.Peek()].Kind == Kind.Loop) throw Error(T("cette fin de condition ne correspond à aucune condition ouverte.", "this end of condition does not match any open condition."));
                jump[open.Pop()] = i;
            }
            else if (kind == Kind.Break)
            {
                int loop = open.FirstOrDefault(o => steps[o].Kind == Kind.Loop, -1);
                if (loop < 0) throw Error(T("« Sortir de la boucle » doit être placé dans une boucle.", "\"Leave the loop\" must be placed inside a loop."));
                breaks.Add((i, loop));
            }
        }
        if (open.Count > 0) throw new MacroException(T($"Étape {open.Peek() + 1} : il manque la fin de ce bloc.", $"Step {open.Peek() + 1}: the end of this block is missing."), open.Peek());
        foreach (var (b, l) in breaks) jump[b] = jump[l];
        return jump;
    }

    /// <summary>Checks before starting that the macro can run to the end: balanced blocks, complete steps.</summary>
    public static void Check(IReadOnlyList<Step> steps)
    {
        var jump = Link(steps);
        if (!steps.Any(s => s.Enabled)) throw new MacroException(T("La macro est vide. Enregistrer des actions ou ajouter une étape.", "The macro is empty. Record some actions or add a step."));
        for (int i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            if (!s.Enabled && s.Opens) i = EndOf(steps, jump, i);
            else if (s.Enabled && s.Problem is { } p) throw Fail(i, p + ".");
        }
    }

    /// <summary>Index of the end of the block opened at i.</summary>
    static int EndOf(IReadOnlyList<Step> steps, int[] jump, int i)
    {
        i = jump[i];
        return steps[i].Kind == Kind.Else ? jump[i] : i;
    }

    public void Run()
    {
        Check(_steps);
        try
        {
            _clock.Reset();
            for (int n = 0; _macro.Repeat <= 0 || n < _macro.Repeat; n++)
            {
                if (n > 0) Pause(Math.Max(1, _macro.GapMs));
                Lap = n + 1;
                if (!RunOnce(n == 0 ? _from : 0)) break;
            }
        }
        finally { _input.ReleaseAll(); }
    }

    /// <summary>Returns false if the "stop macro" step was reached.</summary>
    bool RunOnce(int from)
    {
        var left = new int[_steps.Length];
        var lapStart = new double[_steps.Length];
        // Starting in the middle of a loop: it still does all its rounds.
        for (int i = 0; i < from; i++)
            if (_steps[i].Kind == Kind.Loop && _jump[i] >= from) left[i] = _steps[i].Count <= 0 ? -1 : _steps[i].Count;
        for (int i = from; i < _steps.Length; i++)
        {
            _ct.ThrowIfCancellationRequested();
            var s = _steps[i];
            if (!s.Enabled && s.Kind is not (Kind.Else or Kind.EndIf or Kind.EndLoop))
            {
                // Disabling the first line of a block skips the whole block.
                if (s.Opens) i = EndOf(_steps, _jump, i);
                continue;
            }
            Current = s;
            switch (s.Kind)
            {
                case Kind.Loop: left[i] = s.Count <= 0 ? -1 : s.Count; lapStart[i] = _clock.Now; break;
                case Kind.EndLoop:
                    int start = _jump[i];
                    if (!_steps[start].Enabled) break;
                    if (left[start] > 0) left[start]--;
                    if (left[start] == 0) break;
                    // A loop without a pause would freeze the PC: at least 1 ms per round.
                    if (_clock.Now - lapStart[start] < 1) { _clock.Reset(); _clock.Pause(1); }
                    lapStart[start] = _clock.Now;
                    i = start;
                    break;
                case Kind.Break: case Kind.Else: i = _jump[i]; break;
                case Kind.IfColor: if (ColorOk(s) == s.Invert) i = _jump[i]; break;
                case Kind.IfImage: if (Find(s, i) is not null == s.Invert) i = _jump[i]; break;
                case Kind.EndIf: break;
                case Kind.Stop: return false;
                default: Do(s, i); break;
            }
        }
        return true;
    }

    void Pause(double ms) => _clock.Pause(ms / _speed);
    static MacroException Fail(int i, string message) => new(T($"Étape {i + 1} : {message}", $"Step {i + 1}: {message}"), i);

    void Do(Step s, int i)
    {
        switch (s.Kind)
        {
            case Kind.Click: Go(s); Click(s); break;
            case Kind.MouseDown: Go(s); _input.Button(s.Button, true); break;
            case Kind.MouseUp: Go(s); _input.Button(s.Button, false); break;
            case Kind.Move:
                if (s.Relative) GlideBy(s.X, s.Y, s.DurationMs); else Glide(s.X, s.Y, s.DurationMs);
                break;
            case Kind.Path:
                foreach (var (ms, x, y) in s.ReadPoints()) { Pause(ms); _input.MoveTo(x, y); }
                break;
            case Kind.Drag:
                _input.MoveTo(s.X, s.Y); Pause(20);
                _input.Button(s.Button, true); Pause(40);
                Glide(s.X2, s.Y2, Math.Max(s.DurationMs, 60)); Pause(40);
                _input.Button(s.Button, false);
                break;
            case Kind.Wheel:
                Go(s);
                int total = (int)Math.Round(s.Notches * 120), n = Math.Max(1, (Math.Abs(total) + 119) / 120);
                for (int k = 0; k < n; k++)
                {
                    if (k > 0) Pause(Math.Max(8, s.DurationMs / (double)n));
                    _input.Wheel(Math.Sign(total) * Math.Min(120, Math.Abs(total) - 120 * k), s.Horizontal);
                }
                break;
            case Kind.Key:
                var keys = KeysOf(s, i);
                for (int k = 0; k < Math.Max(1, s.Count); k++)
                {
                    if (k > 0) Pause(30);
                    Press(keys, s.HoldMs);
                }
                break;
            case Kind.KeyDown: foreach (var k in KeysOf(s, i)) _input.Key(k, true); break;
            case Kind.KeyUp: foreach (var k in KeysOf(s, i).Reverse()) _input.Key(k, false); break;
            case Kind.Text:
                foreach (var c in s.Text.ReplaceLineEndings("\n"))
                {
                    if (c is '\n' or '\t') { int k = c == '\n' ? 0x0D : 0x09; _input.Key(k, true); _input.Key(k, false); }
                    else _input.Char(c);
                    // A surrogate pair (emoji) must not be split by a pause.
                    if (!char.IsHighSurrogate(c)) Pause(s.EachMs);
                }
                break;
            case Kind.Wait: Pause(s.MaxMs > s.Ms ? _random.Next(s.Ms, s.MaxMs + 1) : s.Ms); break;
            case Kind.WaitColor:
                if (PixelColor.Parse(s.Color) is null) throw Fail(i, T($"« {s.Color} » n'est pas une couleur. Exemple attendu : #FF8800.", $"\"{s.Color}\" is not a colour. Expected something like #FF8800."));
                Until(s, i, () => ColorOk(s) != s.Invert, s.Invert ? T("la couleur est toujours là", "the colour is still there") : T("la couleur n'est pas apparue", "the colour did not appear"));
                break;
            case Kind.WaitImage:
                Until(s, i, () => Find(s, i) is not null != s.Invert, s.Invert ? T("l'image est toujours visible", "the image is still visible") : T("l'image est introuvable à l'écran", "the image was not found on screen"));
                break;
            case Kind.ClickImage:
                (int X, int Y)? at = null;
                Until(s, i, () => (at = Find(s, i)) is not null, T("l'image est introuvable à l'écran", "the image was not found on screen"));
                _input.MoveTo(at!.Value.X, at.Value.Y); Pause(15);
                Click(s);
                break;
            case Kind.Window: Activate(s, i); break;
            case Kind.Run:
                if (string.IsNullOrWhiteSpace(s.Target)) throw Fail(i, T("indiquer le programme, le fichier ou l'adresse à ouvrir.", "enter the program, file or address to open."));
                try { Process.Start(new ProcessStartInfo(Environment.ExpandEnvironmentVariables(s.Target), s.Args) { UseShellExecute = true })?.Dispose(); }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException or System.IO.FileNotFoundException) { throw Fail(i, T($"impossible d'ouvrir « {s.Target} ». {e.Message}", $"could not open \"{s.Target}\". {e.Message}")); }
                _clock.Reset();
                break;
        }
    }

    static int[] KeysOf(Step s, int i) =>
        Keys.Parse(s.Keys) ?? throw Fail(i, s.Keys == "" ? T("aucune touche choisie.", "no key chosen.") : T($"touche inconnue : « {s.Keys} ».", $"unknown key: \"{s.Keys}\"."));

    /// <summary>Presses a combination, with the auto-repeat of a real keyboard if it is held long enough.</summary>
    void Press(int[] keys, int hold)
    {
        foreach (var k in keys) _input.Key(k, true);
        if (hold <= 500) Pause(hold);
        else
        {
            Pause(500);
            for (int t = 500; t < hold; t += 33)
            {
                if (!Keys.IsModifier(keys[^1])) _input.Key(keys[^1], true);
                Pause(Math.Min(33, hold - t));
            }
        }
        foreach (var k in keys.Reverse()) _input.Key(k, false);
    }

    void Go(Step s)
    {
        if (s.Here || Input.Cursor() == (s.X, s.Y)) return;
        _input.MoveTo(s.X, s.Y);
        Pause(10); // gives the application time to notice the hover
    }

    void Click(Step s)
    {
        for (int k = 0; k < Math.Max(1, s.Count); k++)
        {
            if (k > 0) Pause(40);
            _input.Button(s.Button, true);
            Pause(s.HoldMs);
            _input.Button(s.Button, false);
        }
    }

    void Glide(int x, int y, int ms)
    {
        var (sx, sy) = Input.Cursor();
        int n = Math.Max(1, ms / 8);
        for (int k = 1; k <= n; k++)
        {
            double t = k / (double)n; t = t * t * (3 - 2 * t); // smooth start and finish
            if (ms > 0) Pause(ms / (double)n);
            _input.MoveTo((int)Math.Round(sx + (x - sx) * t), (int)Math.Round(sy + (y - sy) * t));
        }
    }

    void GlideBy(int dx, int dy, int ms)
    {
        int n = Math.Max(1, ms / 8), doneX = 0, doneY = 0;
        for (int k = 1; k <= n; k++)
        {
            int tx = (int)((long)dx * k / n), ty = (int)((long)dy * k / n);
            if (ms > 0) Pause(ms / (double)n);
            _input.MoveBy(tx - doneX, ty - doneY);
            (doneX, doneY) = (tx, ty);
        }
    }

    static bool ColorOk(Step s)
    {
        var (vx, vy, w, h) = VirtualScreen();
        if (s.X < vx || s.Y < vy || s.X >= vx + w || s.Y >= vy + h) return false;
        return PixelColor.Parse(s.Color) is { } c && PixelColor.Near(PixelColor.At(s.X, s.Y), c, s.Tolerance);
    }

    (int X, int Y)? Find(Step s, int i)
    {
        if (s.Image == "") throw Fail(i, T("aucune image choisie. Capturer la zone à reconnaître.", "no image chosen. Capture the area to look for."));
        if (!_patterns.TryGetValue(s.Image, out var p))
            try { _patterns[s.Image] = p = new(Bitmap32.FromPng(s.Image)); }
            catch (Exception e) when (e is FormatException or NotSupportedException or System.IO.IOException) { throw Fail(i, T("l'image enregistrée est illisible. La capturer à nouveau.", "the saved image cannot be read. Capture it again.")); }
        return p.FindOnScreen(s.Tolerance);
    }

    /// <summary>Waits for the condition to become true. Timeout 0 = wait forever.</summary>
    void Until(Step s, int i, Func<bool> done, string otherwise)
    {
        double start = _clock.Now;
        while (!done())
        {
            if (s.TimeoutMs > 0 && _clock.Now - start >= s.TimeoutMs) throw Fail(i, otherwise + T(" après ", " after ") + Step.Duration(s.TimeoutMs) + ".");
            _clock.Reset();
            _clock.Pause(50);
        }
        _clock.Reset();
    }

    void Activate(Step s, int i)
    {
        if (string.IsNullOrWhiteSpace(s.Target)) throw Fail(i, T("indiquer une partie du titre de la fenêtre.", "enter part of the window title."));
        nint hwnd = 0;
        Until(s, i, () => (hwnd = FindWindow(s.Target)) != 0, T($"aucune fenêtre ouverte dont le titre contient « {s.Target} »", $"no open window with \"{s.Target}\" in its title"));
        Until(new() { TimeoutMs = 3000 }, i, () => Focus(hwnd), T($"Windows a refusé de passer « {s.Target} » au premier plan", $"Windows refused to bring \"{s.Target}\" forward"));
        _clock.Pause(80);
    }

    public static nint FindWindow(string title)
    {
        nint found = 0;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            var sb = new StringBuilder(512);
            GetWindowTextW(h, sb, sb.Capacity);
            if (!sb.ToString().Contains(title, StringComparison.CurrentCultureIgnoreCase) || PidOf(h) == Environment.ProcessId) return true;
            found = h;
            return false;
        }, 0);
        return found;
    }

    bool Focus(nint hwnd)
    {
        if (GetForegroundWindow() == hwnd) return true;
        if (IsIconic(hwnd)) ShowWindow(hwnd, 9);
        uint me = GetCurrentThreadId(), front = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        bool attached = front != 0 && front != me && AttachThreadInput(me, front, true);
        _input.MoveBy(0, 0); // Windows only lets the program behind the latest input take the foreground
        BringWindowToTop(hwnd);
        SetForegroundWindow(hwnd);
        if (attached) AttachThreadInput(me, front, false);
        return GetForegroundWindow() == hwnd;
    }

    public void Dispose() => _clock.Dispose();
}
