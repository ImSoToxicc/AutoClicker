using System.Diagnostics;
using static AutoClicker.Native;

namespace AutoClicker;

public enum EngineState { Idle, Countdown, Clicking, Playing, Recording }

/// <summary>Conductor: one activity at a time, which any thread can stop.</summary>
public static class Engine
{
    static readonly object Gate = new();
    static CancellationTokenSource? _cts;
    static Player? _player;
    static Recorder? _recorder;
    static long _clicks;
    static long _since;

    public static EngineState State { get; private set; }
    public static Macro? Playing { get; private set; }
    public static Step? CurrentStep => _player?.Current;
    public static int Lap => _player?.Lap ?? 0;
    public static long Clicks => Interlocked.Read(ref _clicks);
    /// <summary>Length of the current recording.</summary>
    public static TimeSpan Elapsed => TimeSpan.FromMilliseconds(Environment.TickCount64 - _since);
    public static int CountdownLeft { get; private set; }

    /// <summary>The state changed (raised on any thread).</summary>
    public static event Action? Changed;
    /// <summary>An activity ended, with the error and the faulty step if there is one.</summary>
    public static event Action<string?, Step?>? Finished;
    public static event Action<List<Step>>? Recorded;
    /// <summary>A warning that does not interrupt anything.</summary>
    public static event Action<string>? Notice;

    static void Enter(EngineState s) { State = s; Changed?.Invoke(); }

    static bool Begin(EngineState state, Action<CancellationToken> work)
    {
        CancellationTokenSource cts;
        lock (Gate)
        {
            if (State != EngineState.Idle) return false;
            State = state;
            _cts = cts = new();
        }
        Hooks.Refresh();
        Changed?.Invoke();
        new Thread(() =>
        {
            string? error = null;
            Step? at = null;
            try { work(cts.Token); }
            catch (OperationCanceledException) { }
            catch (Exception e) { at = _player?.Current; error = e is MacroException ? e.Message : T("Erreur inattendue : ", "Unexpected error: ") + e.Message; }
            lock (Gate) { _cts = null; _player = null; Playing = null; State = EngineState.Idle; }
            cts.Dispose();
            Changed?.Invoke();
            Finished?.Invoke(error, at);
        }) { IsBackground = true, Name = "Engine", Priority = ThreadPriority.AboveNormal }.Start();
        return true;
    }

    public static void Stop()
    {
        lock (Gate)
        {
            _cts?.Cancel();
            if (State != EngineState.Recording) return;
        }
        StopRecording();
    }

    public static bool PlayMacro(Macro macro, int delayMs = 0, int from = 0) => Begin(EngineState.Playing, ct =>
    {
        Playing = macro;
        if (ct.WaitHandle.WaitOne(delayMs)) return;
        WaitModifiersUp(ct);
        if (macro.Steps.FirstOrDefault(s => s.Enabled)?.Family != Family.App) CheckElevation();
        using var player = new Player(macro, ct, from);
        _player = player;
        player.Run();
    });

    public static bool StartRecording(bool path)
    {
        lock (Gate)
        {
            if (State != EngineState.Idle) return false;
            State = EngineState.Recording;
            _since = Environment.TickCount64;
            Hooks.Recorder = _recorder = new(path);
        }
        Hooks.Refresh();
        Changed?.Invoke();
        return true;
    }

    static void StopRecording()
    {
        Recorder? r;
        lock (Gate)
        {
            Hooks.Recorder = null;
            (r, _recorder) = (_recorder, null);
            State = EngineState.Idle;
        }
        Changed?.Invoke();
        if (r is null) return;
        // Off the hook thread: shaping a long recording takes time.
        Task.Run(() => { Recorded?.Invoke(r.Build()); Finished?.Invoke(null, null); });
    }

    public static bool StartClicker(ClickerConfig c, int countdown = 0) =>
        Begin(countdown > 0 ? EngineState.Countdown : EngineState.Clicking, ct =>
        {
            Interlocked.Exchange(ref _clicks, 0);
            for (CountdownLeft = countdown; CountdownLeft > 0; CountdownLeft--)
            {
                Enter(EngineState.Countdown);
                if (ct.WaitHandle.WaitOne(1000)) return;
            }
            if (countdown > 0) Enter(EngineState.Clicking);
            if (c.Mode == ClickMode.Toggle) WaitModifiersUp(ct);
            CheckElevation();
            RunClicker(c, ct);
        });

    static void RunClicker(ClickerConfig c, CancellationToken ct)
    {
        var keys = c.Target == ClickTarget.Key
            ? Keys.Parse(c.Keys) ?? throw new MacroException(T("Choisir la touche à répéter.", "Choose the key to repeat.")) : [];
        var input = new Input();
        var random = new Random();
        using var clock = new Clock(ct);
        clock.Reset();
        try
        {
            while (c.Limit == 0 || Clicks < c.Limit)
            {
                double wait = Math.Max(1, c.IntervalMs + (c.JitterMs > 0 ? random.Next(-c.JitterMs, c.JitterMs + 1) : 0));
                double hold = Math.Min(30, wait * 0.4);
                if (c.Target == ClickTarget.Key)
                {
                    if (OverOurselves(GetForegroundWindow())) { clock.Pause(Math.Max(wait, 20)); continue; }
                    foreach (var k in keys) input.Key(k, true);
                    clock.Pause(hold);
                    foreach (var k in keys.Reverse()) input.Key(k, false);
                }
                else
                {
                    if (c.Fixed && Input.Cursor() != (c.X, c.Y)) input.MoveTo(c.X, c.Y);
                    GetCursorPos(out var p);
                    // Never click our own window: the Stop button stays usable.
                    if (OverOurselves(WindowFromPoint(p))) { clock.Pause(Math.Max(wait, 20)); continue; }
                    double each = hold / (c.Count * 2 - 1);
                    for (int i = 0; i < c.Count; i++)
                    {
                        if (i > 0) clock.Pause(each);
                        input.Button(c.Button, true);
                        clock.Pause(each);
                        input.Button(c.Button, false);
                    }
                }
                Interlocked.Increment(ref _clicks);
                clock.Pause(wait - hold);
            }
        }
        finally { input.ReleaseAll(); }
    }

    /// <summary>A shortcut such as Ctrl + Alt + M leaves Ctrl and Alt down for a moment, which would distort the first actions.</summary>
    static void WaitModifiersUp(CancellationToken ct)
    {
        int[] mods = [0x10, 0x11, 0x12, Keys.LWin, Keys.RWin];
        for (int t = 0; t < 1000 && mods.Any(k => GetAsyncKeyState(k) < 0); t += 10) ct.WaitHandle.WaitOne(10);
        ct.ThrowIfCancellationRequested();
    }

    static bool OverOurselves(nint hwnd) => hwnd != 0 && PidOf(hwnd) == Environment.ProcessId;

    /// <summary>Windows silently drops input sent to an elevated application: better to say so.</summary>
    static void CheckElevation()
    {
        var front = GetForegroundWindow();
        if (Environment.IsPrivilegedProcess || front == 0 || !IsElevated(PidOf(front))) return;
        Notice?.Invoke(T("L'application au premier plan tourne en administrateur : Windows bloque les actions simulées. Utiliser « Passer en administrateur » dans AutoClicker.",
            "The application in front runs as administrator, so Windows blocks simulated input. Use \"Restart as administrator\" in AutoClicker."));
    }
}
