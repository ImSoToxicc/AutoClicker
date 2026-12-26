using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using AutoClicker;

// Live tests: a target window, in another process, notes what it receives from Windows.
// Without options, nothing touches the mouse, the keyboard or the screen.
// With --live, the mouse and keyboard move on their own for about thirty seconds: hands off.
// Live tests stop as soon as the target window is no longer in front.
static partial class Program
{
    const string TargetTitle = "Cible AutoClicker";
    static int _failed;
    static readonly List<string> Log = [];

    [STAThread]
    static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Lang.Use(args.Contains("--english") ? "en" : "fr");
        if (args is ["--target"]) { Target.Run(TargetTitle); return 0; }
        if (args.Contains("--live")) Live(); // never by default
        else { if (!Lang.English) { Pure(); Offline(); } Ui(args.FirstOrDefault(a => a.StartsWith("--images="))?[9..], args.Contains("--light")); }
        Console.WriteLine(_failed == 0 ? "\nTout est bon." : $"\n{_failed} échec(s).");
        return _failed;
    }

    static void Check(string name, bool ok, object? got = null)
    {
        if (!ok) _failed++;
        if (!ok && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != null) Console.WriteLine($"::error::{name} ({got})"); // shown on the run page
        Console.WriteLine($"{(ok ? "ok   " : "ÉCHEC")} {name}{(ok ? "" : "   obtenu : " + got)}");
    }

    static Macro M(params Step[] steps) { var m = new Macro { Name = "test" }; foreach (var s in steps) m.Steps.Add(s); return m; }
    static string Shape(IEnumerable<Step> s) => string.Join(" | ", s.Where(x => x.Kind != Kind.Wait).Select(x => x.Title));

    static void Pure()
    {
        foreach (var t in new[] { "Ctrl + C", "Ctrl + Maj + F5", "AltGr + 0", "Num plus", "Volume plus", "Échap", "Win + D", "Num Entrée" })
            Check("touches : " + t, Keys.Parse(t) is { } k && Keys.Format(k) == t, Keys.Parse(t) is { } g ? Keys.Format(g) : "null");
        for (int vk = 0xBA; vk <= 0xDF; vk++)
            if (!Keys.Name(vk).StartsWith("Touche")) Check($"ponctuation {Keys.Name(vk)}", Keys.Parse(Keys.Format([Keys.LCtrl, vk])) is [Keys.LCtrl, var b] && Keys.Name(b) == Keys.Name(vk));
        foreach (var t in new[] { "Ctrl + Maj + Suppr", "Échap", "Page préc.", "Num Entrée", "Verr maj", "Win droite + Gauche", "Touche 0xF0" })
        {
            Lang.Use("en"); var english = Keys.Localize(t);
            Lang.Use("fr"); Check($"touches d'une langue à l'autre : {t} = {english}", english != t && Keys.Localize(english) == t);
        }
        Check("touche inconnue refusée", Keys.Parse("Ctrl + Zorglub") is null);

        var back = Json.Read<Step>(Json.Write(new Step { Kind = Kind.Loop, Count = 0 }))!;
        Check("boucle sans fin conservée à l'enregistrement", back.Count == 0, back.Count);

        foreach (var (name, kinds) in new (string, Kind[])[] {
            ("boucle non fermée", [Kind.Loop]), ("fin sans boucle", [Kind.EndLoop]), ("blocs croisés", [Kind.Loop, Kind.IfColor, Kind.EndLoop, Kind.EndIf]),
            ("sinon isolé", [Kind.Else]), ("deux sinon", [Kind.IfColor, Kind.Else, Kind.Else, Kind.EndIf]), ("sortie hors boucle", [Kind.Break]) })
        {
            bool refused = false;
            try { Player.Link(kinds.Select(k => new Step { Kind = k }).ToList()); } catch (MacroException) { refused = true; }
            Check("structure refusée : " + name, refused);
        }

        var rnd = new Random(3);
        var screen = new Bitmap32(1600, 900, Enumerable.Range(0, 1600 * 900).Select(_ => (uint)rnd.Next(0x1000000)).ToArray());
        var tpl = new Bitmap32(40, 30, Enumerable.Range(0, 1200).Select(i => screen.Pixels[(500 + i / 40) * 1600 + 777 + i % 40]).ToArray());
        Check("image retrouvée", new Pattern(tpl).FindIn(screen, 5) == (777, 500));
        var blank = new Bitmap32(3840, 1080, new uint[3840 * 1080]);
        var sw = Stopwatch.StartNew();
        Check("image absente non trouvée", new Pattern(tpl).FindIn(blank, 12) is null);
        Console.WriteLine($"      recherche sur 3840 × 1080 : {sw.ElapsedMilliseconds} ms");
    }

    static Process _target = null!;
    static string[] Take() { Thread.Sleep(150); lock (Log) { var r = Log.ToArray(); Log.Clear(); return r; } }

    static string? Play(Macro m, int timeout = 15000, int from = 0)
    {
        using var cts = new CancellationTokenSource(timeout);
        using var p = new Player(m, cts.Token, from);
        try { p.Run(); return null; } catch (MacroException e) { return e.Message; } catch (OperationCanceledException) { return "annulé"; }
    }

    /// <summary>Simulates real input: without our signature, so the hooks see it.</summary>
    static void Raw(ushort vk, bool down) => Native.SendInput(1, [new() { type = 1, u = new() { ki = new() { wVk = vk, wScan = (ushort)Native.MapVirtualKeyExW(vk, 0, 0), dwFlags = down ? 0u : 2u } } }], Marshal.SizeOf<Native.INPUT>());
    static void RawMouse(uint flags, int data = 0) => Native.SendInput(1, [new() { type = 0, u = new() { mi = new() { dwFlags = flags, mouseData = data } } }], Marshal.SizeOf<Native.INPUT>());
    static void RawMove(int x, int y)
    {
        var (vx, vy, w, h) = Native.VirtualScreen();
        Native.SendInput(1, [new() { type = 0, u = new() { mi = new() { dwFlags = 0xC001, dx = (int)(((long)(x - vx) * 65536 + 32768) / w), dy = (int)(((long)(y - vy) * 65536 + 32768) / h) } } }], Marshal.SizeOf<Native.INPUT>());
    }
    static void Tap(ushort vk, int ms = 40) { Raw(vk, true); Thread.Sleep(ms); Raw(vk, false); Thread.Sleep(40); }

    static void Live()
    {
        var home = Input.Cursor();
        _target = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--target") { RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8 })!;
        _target.OutputDataReceived += (_, e) => { if (e.Data != null) lock (Log) Log.Add(e.Data); };
        _target.BeginOutputReadLine();
        try
        {
            Check("activer une fenêtre", Play(M(new Step { Kind = Kind.Window, Target = TargetTitle })) is null);
            Thread.Sleep(600);
            if (Native.PidOf(Native.GetForegroundWindow()) != _target.Id) { Check("fenêtre cible au premier plan (essais arrêtés)", false); return; }
            Hooks.Start();
            Take();
            foreach (var group in new Action[] { Mouse, Keyboard, Logic, Clicker, Record })
            {
                if (Native.PidOf(Native.GetForegroundWindow()) != _target.Id) { Check("fenêtre cible encore au premier plan (essais arrêtés)", false); return; }
                group();
            }
        }
        finally { new Input().MoveTo(home.X, home.Y); _target.Kill(); }
    }

    static void Mouse()
    {
        // The target covers 600 × 400 from 300, 200.
        Play(M(new Step { Kind = Kind.Click, X = 350, Y = 250 }, new Step { Kind = Kind.Wait, Ms = 700 }, new Step { Kind = Kind.Click, X = 401, Y = 263, Button = MouseButton.Right, Count = 2 }));
        var r = Take();
        Check("clics au pixel près", r.SequenceEqual(["clic Left 350,250 x1", "clic Right 401,263 x1", "clic Right 401,263 x2"]), string.Join(" ; ", r));
        Play(M(new Step { Kind = Kind.Wheel, Notches = -3, X = 400, Y = 300 }));
        r = Take(); Check("molette", r.SequenceEqual(["molette -120", "molette -120", "molette -120"]), string.Join(" ; ", r));
        Play(M(new Step { Kind = Kind.Drag, X = 350, Y = 250, X2 = 500, Y2 = 420, DurationMs = 200 }));
        r = Take(); Check("glisser-déposer", r is ["clic Left 350,250 x1", "relâche Left 500,420"], string.Join(" ; ", r));
        var (vx, vy, w, h) = Native.VirtualScreen();
        bool exact = true; var input = new Input();
        foreach (var (x, y) in new[] { (0, 0), (1919, 1079), (1234, 777), (3, 1079), (vx, 100), (vx + w - 1, vy + 100), (-1, 5), (-1000, 333) })
        {
            if (x < vx || x >= vx + w) continue;
            input.MoveTo(x, y); Thread.Sleep(5);
            if (Input.Cursor() != (x, y)) { exact = false; Console.WriteLine($"      {x},{y} -> {Input.Cursor()}"); }
        }
        Check($"positions exactes sur tous les écrans ({w} × {h}, origine {vx}, {vy})", exact);
    }

    static void Keyboard()
    {
        const string text = "Été à Noël, ça coûte 12 € ! {[@#]} 日本 🎉";
        Play(M(new Step { Kind = Kind.Click, X = 500, Y = 560 }, new Step { Kind = Kind.Text, Text = text, EachMs = 5 }, new Step { Kind = Kind.Key, Keys = "F2" }));
        var r = Take(); Check("texte accentué et émoji", r.Contains("texte " + text), string.Join(" ; ", r));
        Play(M(new Step { Kind = Kind.Key, Keys = "Ctrl + A" }, new Step { Kind = Kind.Key, Keys = "Suppr" }, new Step { Kind = Kind.Key, Keys = "A" }, new Step { Kind = Kind.Key, Keys = "Maj + Z" },
            new Step { Kind = Kind.Key, Keys = "AltGr + 0" }, new Step { Kind = Kind.Key, Keys = "Num 7" }, new Step { Kind = Kind.Key, Keys = "Gauche", Count = 2 }, new Step { Kind = Kind.Key, Keys = "Q" }, new Step { Kind = Kind.Key, Keys = "F2" }));
        r = Take(); Check("touches, Ctrl, Maj, AltGr, pavé numérique, flèches", r.Contains("texte aZq@7"), string.Join(" ; ", r));
        Play(M(new Step { Kind = Kind.KeyDown, Keys = "Maj" }, new Step { Kind = Kind.MouseDown, X = 400, Y = 300 }));
        Thread.Sleep(50);
        Check("tout est relâché en fin de macro", Native.GetAsyncKeyState(0x10) >= 0 && Native.GetAsyncKeyState(1) >= 0);
        Take();
    }

    static void Logic()
    {
        Step Loop(int n) => new() { Kind = Kind.Loop, Count = n };
        Step End() => new() { Kind = Kind.EndLoop };
        Step Click() => new() { Kind = Kind.Click, X = 350, Y = 250, HoldMs = 5 };
        Play(M(Loop(3), Loop(2), Click(), End(), End()));
        Check("boucles imbriquées 3 × 2", Take().Count(l => l.StartsWith("clic")) == 6);
        // Red square: 700,300 → 760,360
        Step Red(Kind k, bool invert = false) => new() { Kind = k, X = 720, Y = 320, Color = "#E01020", Invert = invert, TimeoutMs = 300 };
        Play(M(Red(Kind.IfColor), Click(), new() { Kind = Kind.Else }, Click(), Click(), new() { Kind = Kind.EndIf }));
        Check("si la couleur est présente", Take().Count(l => l.StartsWith("clic")) == 1);
        Play(M(Red(Kind.IfColor, true), Click(), new() { Kind = Kind.Else }, Click(), Click(), new() { Kind = Kind.EndIf }));
        Check("sinon", Take().Count(l => l.StartsWith("clic")) == 2);
        Play(M(Loop(0), Click(), Red(Kind.IfColor), new() { Kind = Kind.Break }, new() { Kind = Kind.EndIf }, End(), Click()));
        Check("sortie de boucle sans fin", Take().Count(l => l.StartsWith("clic")) == 2);
        var off = Loop(5); off.Enabled = false;
        Play(M(off, Click(), End(), Click()));
        Check("bloc désactivé sauté", Take().Count(l => l.StartsWith("clic")) == 1);
        var error = Play(M(Red(Kind.WaitColor, true)));
        Check("délai dépassé signalé", error == "Étape 1 : la couleur est toujours là après 300 ms.", error);
        var png = Bitmap32.Capture(690, 290, 40, 40).ToPng();
        error = Play(M(new Step { Kind = Kind.ClickImage, Image = png }));
        var r = Take(); Check("clic sur une image", r is ["clic Left 710,310 x1"], error + string.Join(" ; ", r));
        var m = M(Click()); m.Repeat = 4; m.GapMs = 10; Play(m);
        Check("macro jouée 4 fois", Take().Count(l => l.StartsWith("clic")) == 4);
        m = M(new Step { Kind = Kind.Wait, Ms = 500 }); m.Speed = 5;
        var sw = Stopwatch.StartNew(); Play(m); Check("vitesse × 5", sw.ElapsedMilliseconds is >= 98 and < 125, sw.ElapsedMilliseconds);
        m = M(Loop(200), new Step { Kind = Kind.Wait, Ms = 5 }, End());
        sw.Restart(); Play(m); Check("200 pauses de 5 ms = 1 s", sw.ElapsedMilliseconds is >= 995 and < 1030, sw.ElapsedMilliseconds);
    }

    static void WaitIdle(int max = 5000) { for (int t = 0; t < max && Engine.State != EngineState.Idle; t += 10) Thread.Sleep(10); }

    static void Clicker()
    {
        new Input().MoveTo(350, 250); Thread.Sleep(50); Take();
        foreach (var (ms, n) in new[] { (100, 10), (10, 100), (2, 500) })
        {
            var sw = Stopwatch.StartNew();
            Engine.StartClicker(new() { IntervalMs = ms, Limit = n }); WaitIdle();
            var time = sw.ElapsedMilliseconds; Thread.Sleep(300);
            int got = Take().Count(l => l.StartsWith("clic"));
            Check($"auto-clic : {n} clics toutes les {ms} ms", got == n && Math.Abs(time - ms * n) < 150, $"{got} clics en {time} ms");
        }
        // Stop shortcut during an endless auto-click, as if the user pressed F9.
        Hooks.HotkeyHandler = (h, down) => { if (h.Key != 0x78) return false; if (down) Engine.Stop(); return true; };
        Engine.StartClicker(new() { IntervalMs = 1 });
        Thread.Sleep(300);
        var stop = Stopwatch.StartNew();
        Raw(0x78, true); WaitIdle(); var delay = stop.ElapsedMilliseconds; Raw(0x78, false);
        Check($"arrêt d'urgence à 1000 clics/s ({delay} ms)", Engine.State == EngineState.Idle && delay < 100, delay);
        Thread.Sleep(300);
        Check("raccourci masqué à l'application", !Take().Any(l => l == "touche F9"));
        Hooks.HotkeyHandler = null;
    }

    static void Record()
    {
        List<Step> Capture(bool path, Action act)
        {
            List<Step>? got = null;
            void On(List<Step> s) => got = s;
            Engine.Recorded += On;
            Engine.StartRecording(path); Thread.Sleep(100);
            act(); Thread.Sleep(50);
            Engine.Stop();
            for (int i = 0; i < 100 && got is null; i++) Thread.Sleep(10);
            Engine.Recorded -= On;
            return got ?? [];
        }
        void Scenario()
        {
            RawMove(500, 560); Thread.Sleep(30); RawMouse(2); Thread.Sleep(40); RawMouse(4); Thread.Sleep(120);
            Raw(0xA2, true); Thread.Sleep(20); Tap(0x41); Raw(0xA2, false); Thread.Sleep(50); // Ctrl + A
            Tap(0x42); Raw(0xA0, true); Thread.Sleep(20); Tap(0x43); Raw(0xA0, false); Thread.Sleep(60); // b, Shift + C
            // Fast typing with overlapping keys: d then e
            Raw(0x44, true); Thread.Sleep(40); Raw(0x45, true); Thread.Sleep(30); Raw(0x44, false); Thread.Sleep(40); Raw(0x45, false); Thread.Sleep(60);
            RawMove(350, 250); Thread.Sleep(30); RawMouse(2); for (int i = 1; i <= 10; i++) { RawMove(350 + 10 * i, 250 + 5 * i); Thread.Sleep(10); } RawMouse(4); Thread.Sleep(60);
            RawMouse(0x800, -120); Thread.Sleep(40); RawMouse(0x800, -120); Thread.Sleep(60);
        }
        var steps = Capture(false, Scenario);
        Check("enregistrement lisible", Shape(steps) == "Clic gauche | Appuyer sur Ctrl + A | Appuyer sur B | Appuyer sur Maj + C | Appuyer sur D | Appuyer sur E | Glisser-déposer | Molette", Shape(steps));

        steps = Capture(true, Scenario);
        Console.WriteLine("      avec trajets : " + Shape(steps));
        Raw(0x71, true); Raw(0x71, false); // F2: writes the text down
        var original = Take().Where(l => !l.StartsWith("touche")).ToArray();
        var error = Play(M([.. steps, new Step { Kind = Kind.Key, Keys = "F2" }]));
        var replay = Take().Where(l => !l.StartsWith("touche")).ToArray();
        // The scenario ran twice (with and without paths): compare the last half.
        original = original[^Math.Min(replay.Length, original.Length)..];
        Check("lecture identique à l'original", error is null && replay.Length > 4 && replay.SequenceEqual(original), $"{error}\n        original {string.Join(" ; ", original)}\n        relu     {string.Join(" ; ", replay)}");

        steps = Capture(true, () => { Raw(0x57, true); for (int i = 0; i < 30; i++) { RawMove(400 + i, 300); Thread.Sleep(15); } Raw(0x57, false); });
        Check("touche maintenue pendant un mouvement (jeu)", Shape(steps) == "Enfoncer W | Trajet de souris | Relâcher W", Shape(steps));
        Take();
    }
}

static class Target
{
    public static void Run(string title)
    {
        var box = new TextBox { Height = 40, VerticalAlignment = VerticalAlignment.Bottom, Margin = new(20) };
        var red = new Border { Background = new SolidColorBrush(Color.FromRgb(0xE0, 0x10, 0x20)), Width = 60, Height = 60, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new(400, 100, 0, 0) };
        var w = new Window { Title = title, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Topmost = true, Background = Brushes.WhiteSmoke, Content = new Grid { Children = { red, box } } };
        w.SourceInitialized += (_, _) => Native.SetWindowPos(new WindowInteropHelper(w).Handle, -1, 300, 200, 600, 400, 0);
        static string At() { Native.GetCursorPos(out var p); return $"{p.X},{p.Y}"; }
        w.PreviewMouseDown += (_, e) => Console.WriteLine($"clic {e.ChangedButton} {At()} x{(e.ClickCount - 1) % 2 + 1}");
        var down = "";
        w.PreviewMouseDown += (_, _) => down = At();
        w.PreviewMouseUp += (_, e) => { if (At() != down) Console.WriteLine($"relâche {e.ChangedButton} {At()}"); };
        w.PreviewMouseWheel += (_, e) => Console.WriteLine($"molette {e.Delta}");
        w.PreviewKeyDown += (_, e) => { Console.WriteLine($"touche {e.Key}"); if (e.Key == System.Windows.Input.Key.F2) Console.WriteLine("texte " + box.Text); };
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        new Application().Run(w);
    }
}
