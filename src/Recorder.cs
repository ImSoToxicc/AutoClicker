using System.Diagnostics;
using System.Text;

namespace AutoClicker;

/// <summary>Captures raw events, then turns them into readable steps (click, Ctrl + C, path…).</summary>
public sealed class Recorder
{
    enum Raw { Move, Down, Up, Wheel, HWheel, KeyDown, KeyUp }
    record struct Ev(double T, Raw Type, int X, int Y, int Code);

    readonly List<Ev> _events = [];
    readonly HashSet<int> _held = [];
    readonly Stopwatch _watch = Stopwatch.StartNew();
    readonly bool _path;
    int _pressed;

    public Recorder(bool recordPath) => _path = recordPath;

    void Add(Raw type, int x, int y, int code) => Add(_watch.Elapsed.TotalMilliseconds, type, x, y, code);
    void Add(double t, Raw type, int x, int y, int code) { lock (_events) _events.Add(new(t, type, x, y, code)); }

    public void OnKey(int key, bool down)
    {
        // Ignores auto-repeat and keys that were already down at the start.
        if (down ? _held.Add(key) : _held.Remove(key)) Add(down ? Raw.KeyDown : Raw.KeyUp, 0, 0, key);
    }

    public void OnMouse(MouseInfo m)
    {
        var (vx, vy, w, h) = Native.VirtualScreen(); // Windows sometimes reports a point outside the screen
        int x = Math.Clamp(m.X, vx, vx + w - 1), y = Math.Clamp(m.Y, vy, vy + h - 1);
        switch (m.Type)
        {
            // Without paths, only keep moves made with a button held (drag and drop).
            case MouseEvent.Move: if (_path || _pressed > 0) Add(Raw.Move, x, y, 0); break;
            case MouseEvent.Down: _pressed++; Add(Raw.Down, x, y, (int)m.Button); break;
            case MouseEvent.Up: _pressed = Math.Max(0, _pressed - 1); Add(Raw.Up, x, y, (int)m.Button); break;
            case MouseEvent.Wheel: Add(Raw.Wheel, x, y, m.Delta); break;
            case MouseEvent.HWheel: Add(Raw.HWheel, x, y, m.Delta); break;
        }
    }

    public List<Step> Build()
    {
        Ev[] ev;
        lock (_events) ev = _events.ToArray();
        ev = Paired(ev);

        var steps = new List<Step>();
        var used = new bool[ev.Length];
        double clock = ev.Length > 0 ? ev[0].T : 0;

        void Emit(double start, double end, Step step)
        {
            int wait = (int)Math.Round(start - clock);
            if (wait >= 5) { steps.Add(new() { Kind = Kind.Wait, Ms = wait }); clock += wait; }
            steps.Add(step);
            clock = Math.Max(clock, end);
        }
        int UpOf(int i, Raw up) => Array.FindIndex(ev, i + 1, e => e.Type == up && e.Code == ev[i].Code);
        // Press length, shortened if the next event comes before the release (fast typing).
        double HoldUntilNext(int i, double up)
        {
            for (int k = i + 1; k < ev.Length && ev[k].T < up; k++) if (!used[k]) return ev[k].T;
            return up;
        }

        for (int i = 0; i < ev.Length; i++)
        {
            if (used[i]) continue;
            used[i] = true;
            var e = ev[i];
            switch (e.Type)
            {
                case Raw.Move:
                {
                    var sb = new StringBuilder();
                    int gap = (int)Math.Round(e.T - clock);
                    if (gap >= 200) { steps.Add(new() { Kind = Kind.Wait, Ms = gap }); clock += gap; }
                    int last = i;
                    for (int k = i; k < ev.Length && (used[k] || ev[k].Type == Raw.Move); k++)
                    {
                        if (ev[k].Type != Raw.Move || (k != i && used[k])) continue;
                        // A long stillness becomes a separate, editable Wait step.
                        if (k != i && ev[k].T - ev[last].T >= 200) break;
                        int d = Math.Max(0, (int)Math.Round(ev[k].T - clock));
                        sb.Append(d).Append(',').Append(ev[k].X).Append(',').Append(ev[k].Y).Append(';');
                        clock += d; used[k] = true; last = k;
                    }
                    steps.Add(new() { Kind = Kind.Path, Points = sb.ToString().TrimEnd(';') });
                    break;
                }
                case Raw.Down:
                {
                    int j = UpOf(i, Raw.Up);
                    var button = (MouseButton)e.Code;
                    var inside = Enumerable.Range(i + 1, j - i - 1).Where(k => !used[k]).ToArray();
                    bool onlyMoves = inside.All(k => ev[k].Type == Raw.Move);
                    bool still = inside.Append(j).All(k => ev[k].Type != Raw.Move && k != j || Math.Abs(ev[k].X - e.X) <= 4 && Math.Abs(ev[k].Y - e.Y) <= 4);
                    int length = (int)Math.Round(ev[j].T - e.T);
                    if (onlyMoves && still)
                    {
                        foreach (var k in inside) used[k] = true;
                        used[j] = true;
                        Emit(e.T, ev[j].T, new() { Kind = Kind.Click, Button = button, X = e.X, Y = e.Y, HoldMs = length });
                    }
                    else if (onlyMoves && !_path)
                    {
                        foreach (var k in inside) used[k] = true;
                        used[j] = true;
                        Emit(e.T, ev[j].T, new() { Kind = Kind.Drag, Button = button, X = e.X, Y = e.Y, X2 = ev[j].X, Y2 = ev[j].Y, DurationMs = length });
                    }
                    else Emit(e.T, e.T, new() { Kind = Kind.MouseDown, Button = button, X = e.X, Y = e.Y });
                    break;
                }
                case Raw.Up:
                    Emit(e.T, e.T, new() { Kind = Kind.MouseUp, Button = (MouseButton)e.Code, X = e.X, Y = e.Y });
                    break;
                case Raw.Wheel or Raw.HWheel:
                {
                    int total = e.Code; double end = e.T;
                    for (int k = i + 1; k < ev.Length && ev[k].Type == e.Type && Math.Sign(ev[k].Code) == Math.Sign(e.Code) && ev[k].T - end < 150; k++)
                    { total += ev[k].Code; end = ev[k].T; used[k] = true; }
                    Emit(e.T, end, new()
                    {
                        Kind = Kind.Wheel, Horizontal = e.Type == Raw.HWheel, X = e.X, Y = e.Y,
                        Notches = total / 120.0, DurationMs = (int)Math.Round(end - e.T),
                    });
                    break;
                }
                case Raw.KeyDown:
                {
                    if (Keys.IsModifier(e.Code) && Combo(ev, used, i) is var (keys, members, end, main)
                        && (keys.Count > 1 ? main < 500 : main < 250 || Enumerable.Range(i + 1, members[^1] - i - 1).All(k => used[k])))
                    {
                        foreach (var k in members) used[k] = true;
                        var until = HoldUntilNext(i, end);
                        if (keys.Count > 1) until = Math.Min(until, e.T + 30);
                        Emit(e.T, until, new() { Kind = Kind.Key, Keys = Keys.Format(keys), HoldMs = (int)Math.Round(until - e.T) });
                        break;
                    }
                    int j = UpOf(i, Raw.KeyUp);
                    double hold = ev[j].T - e.T;
                    bool alone = Enumerable.Range(i + 1, j - i - 1).All(k => used[k]);
                    if (!Keys.IsModifier(e.Code) && (alone || hold < 250))
                    {
                        used[j] = true;
                        var until = HoldUntilNext(i, ev[j].T);
                        Emit(e.T, until, new() { Kind = Kind.Key, Keys = Keys.Name(e.Code), HoldMs = (int)Math.Round(until - e.T) });
                    }
                    else Emit(e.T, e.T, new() { Kind = Kind.KeyDown, Keys = Keys.Name(e.Code) });
                    break;
                }
                case Raw.KeyUp:
                    Emit(e.T, e.T, new() { Kind = Kind.KeyUp, Keys = Keys.Name(e.Code) });
                    break;
            }
        }
        return steps;
    }

    /// <summary>Drops presses that were never released (stop shortcut) and releases without a press.</summary>
    static Ev[] Paired(Ev[] ev)
    {
        var keep = new bool[ev.Length];
        var open = new Dictionary<(bool Key, int Code), int>();
        for (int i = 0; i < ev.Length; i++)
        {
            var e = ev[i];
            var id = (e.Type is Raw.KeyDown or Raw.KeyUp, e.Code);
            if (e.Type is Raw.Down or Raw.KeyDown) open[id] = i;
            else if (e.Type is Raw.Up or Raw.KeyUp) { if (open.Remove(id, out var d)) keep[d] = keep[i] = true; }
            else keep[i] = true;
        }
        return ev.Where((_, i) => keep[i]).ToArray();
    }

    /// <summary>Recognises "modifiers + one key" released with nothing else in between.</summary>
    static (List<int> Keys, List<int> Members, double End, double MainHold)? Combo(Ev[] ev, bool[] used, int start)
    {
        var keys = new List<int>(); var members = new List<int>(); var held = new HashSet<int>();
        bool main = false, releasing = false;
        double pressed = 0, hold = 0; // last key pressed: it is the one that matters
        for (int i = start; i < ev.Length; i++)
        {
            var e = ev[i];
            if (e.Type == Raw.Move || used[i] && i != start) continue;
            if (e.Type == Raw.KeyDown && !releasing && !main)
            {
                main = !Keys.IsModifier(e.Code);
                keys.Add(e.Code); held.Add(e.Code); pressed = e.T;
            }
            else if (e.Type == Raw.KeyUp && held.Remove(e.Code))
            {
                releasing = true;
                if (e.Code == keys[^1]) hold = e.T - pressed;
            }
            else return null;
            members.Add(i);
            if (held.Count == 0) return (keys, members, e.T, hold);
        }
        return null;
    }
}
