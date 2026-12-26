using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AutoClicker;

/// <summary>A key combination drawn as keyboard keys.</summary>
public sealed class KeyCaps : StackPanel
{
    public static readonly DependencyProperty KeysProperty = DependencyProperty.Register(nameof(Keys), typeof(string), typeof(KeyCaps),
        new PropertyMetadata("", (d, _) => ((KeyCaps)d).Render()));

    public string Keys { get => (string)GetValue(KeysProperty); set => SetValue(KeysProperty, value); }

    public KeyCaps() { Orientation = Orientation.Horizontal; VerticalAlignment = VerticalAlignment.Center; }

    void Render()
    {
        Children.Clear();
        if (string.IsNullOrEmpty(Keys)) return;
        foreach (var key in Keys.Split(" + "))
        {
            var cap = new Border
            {
                CornerRadius = new(4), BorderThickness = new(1, 1, 1, 2), Padding = new(6, 0, 6, 1), MinWidth = 22,
                Margin = new(Children.Count > 0 ? 3 : 0, 0, 0, 0),
                Child = new TextBlock { Text = key, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center },
            };
            cap.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
            cap.SetResourceReference(Border.BorderBrushProperty, "ControlStrongStrokeColorDefaultBrush");
            Children.Add(cap);
        }
    }
}

/// <summary>Expected length of a macro.</summary>
public readonly record struct Estimate(double Ms, bool Endless, bool AtLeast)
{
    /// <summary>Length of a single step, ignoring loops and speed.</summary>
    public static double Of(Step s) => s.Kind switch
    {
        Kind.Wait => s.MaxMs > s.Ms ? (s.Ms + s.MaxMs) / 2.0 : s.Ms,
        Kind.Click or Kind.ClickImage => Math.Max(1, s.Count) * s.HoldMs + (Math.Max(1, s.Count) - 1) * 40,
        Kind.Key => Math.Max(1, s.Count) * s.HoldMs + (Math.Max(1, s.Count) - 1) * 30,
        Kind.Move or Kind.Wheel => s.DurationMs,
        Kind.Drag => Math.Max(60, s.DurationMs) + 100,
        Kind.Text => s.Text.Length * (double)s.EachMs,
        Kind.Path => s.PathMs,
        _ => 0,
    };

    /// <summary>One full run. "At least" when the length depends on what is on screen.</summary>
    public static Estimate Once(IReadOnlyList<Step> steps)
    {
        int[] jump;
        try { jump = Player.Link(steps); } catch (MacroException) { return new(steps.Sum(Of), false, true); }
        double total = 0; bool endless = false, atLeast = false;
        var factor = new Stack<double>([1]);
        for (int i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            if (!s.Enabled && s.Opens) { i = jump[i]; if (steps[i].Kind == Kind.Else) i = jump[i]; continue; }
            if (s.Kind == Kind.Loop) { endless |= s.Count == 0; factor.Push(factor.Peek() * Math.Max(1, s.Count)); }
            else if (s.Kind == Kind.EndLoop) factor.Pop();
            if (!s.Enabled) continue;
            atLeast |= s.Kind is Kind.IfColor or Kind.IfImage or Kind.WaitColor or Kind.WaitImage or Kind.ClickImage or Kind.Break or Kind.Stop or Kind.Window or Kind.Run;
            total += Of(s) * factor.Peek();
        }
        return new(total, endless, atLeast);
    }

    public static string Clock(double ms)
    {
        if (ms < 995) return $"{ms:0} ms";
        if (ms < 59_950) return $"{ms / 1000:0.#} s";
        var t = TimeSpan.FromMilliseconds(ms);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min" : $"{t.Minutes} min {t.Seconds:00} s";
    }

    public static string Describe(Macro m)
    {
        if (m.Steps.Count == 0) return "";
        var e = Once(m.Steps);
        var steps = m.Steps.Count == 1 ? T("1 étape", "1 step") : T($"{m.Steps.Count} étapes", $"{m.Steps.Count} steps");
        if (e.Endless) return steps + T(", sans fin", ", endless");
        string about = e.AtLeast ? T("au moins ", "at least ") : T("environ ", "about ");
        var one = about + Clock(e.Ms / m.Speed);
        return m.Repeat switch
        {
            1 => $"{steps}, {one}",
            0 => $"{steps}, {one} {T("par tour, sans fin", "per round, endless")}",
            _ => $"{steps}, {about}{Clock((e.Ms + m.GapMs) / m.Speed * m.Repeat - m.GapMs / m.Speed)} {T("pour", "for")} {m.Repeat} {T("tours", "rounds")}",
        };
    }
}

/// <summary>
/// The macro seen as a musical score: actions are coloured bars, pauses are rests,
/// loops are brackets underneath. A click selects the step.
/// </summary>
public sealed class Score : FrameworkElement
{
    readonly record struct Bar(Step Step, double X, double W);
    readonly List<Bar> _bars = [];
    IReadOnlyList<Step>? _steps;
    readonly HashSet<Step> _selected = [];

    public event Action<Step>? Picked;

    public Score()
    {
        Height = 46;
        ClipToBounds = true;
        Cursor = Cursors.Hand;
        ToolTipService.SetInitialShowDelay(this, 150);
        SizeChanged += (_, _) => InvalidateVisual();
    }

    public void Show(IReadOnlyList<Step>? steps) { _steps = steps; InvalidateVisual(); }
    public void Select(IEnumerable<Step> steps) { _selected.Clear(); _selected.UnionWith(steps); InvalidateVisual(); }

    Brush Res(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;

    /// <summary>Every step has a minimum width so it stays clickable; the rest follows its length.</summary>
    void Arrange(double width)
    {
        _bars.Clear();
        if (_steps is null) return;
        var shown = _steps.Where(s => s.Family != Family.Logic || s.Kind == Kind.Stop).ToList();
        if (shown.Count == 0) return;
        double min = Math.Min(7, width / shown.Count);
        double total = shown.Sum(Estimate.Of), spare = Math.Max(0, width - min * shown.Count), x = 0;
        foreach (var s in shown)
        {
            double w = min + (total > 0 ? Estimate.Of(s) / total * spare : 0);
            _bars.Add(new(s, x, w));
            x += w;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new(0, 0, w, h)); // makes the whole area clickable
        Arrange(w);
        if (_bars.Count == 0) return;
        const double top = 4, tall = 26, mid = top + tall / 2;
        var at = _bars.ToDictionary(b => b.Step);
        dc.DrawRectangle(Res("ControlStrongStrokeColorDefaultBrush"), null, new(0, mid - 0.5, w, 1));
        foreach (var b in _bars)
        {
            bool chosen = _selected.Contains(b.Step);
            if (chosen) dc.DrawRoundedRectangle(Res("SubtleFillColorTertiaryBrush"), new Pen(Res("AccentFillColorDefaultBrush"), 1.5), new(b.X + 0.75, 1.5, Math.Max(3, b.W - 1.5), tall + 5), 3, 3);
            if (b.Step.Kind == Kind.Wait) continue; // a rest
            dc.PushOpacity(b.Step.Enabled ? 1 : 0.3);
            double gap = b.W > 5 ? 1.5 : 0;
            dc.DrawRoundedRectangle(Res("Family." + b.Step.Family), null, new(b.X + gap, top, Math.Max(1, b.W - gap * 2), tall), 2, 2);
            dc.Pop();
        }
        // Brackets for loops and conditions
        var open = new Stack<(Step Opener, double? From, double To)>();
        foreach (var s in _steps!)
        {
            if (at.TryGetValue(s, out var bar))
            {
                var all = open.ToArray(); open.Clear();
                foreach (var o in all.Reverse()) open.Push((o.Opener, o.From ?? bar.X, bar.X + bar.W));
            }
            if (s.Opens) open.Push((s, null, 0));
            else if (s.Closes && open.TryPop(out var block) && block.From is { } from)
            {
                double y = h - 9 + Math.Min(6, open.Count * 3);
                var pen = new Pen(Res("Family.Logic"), 1.5);
                dc.DrawLine(pen, new(from + 2, y), new(block.To - 2, y));
                dc.DrawLine(pen, new(from + 2, y - 4), new(from + 2, y));
                dc.DrawLine(pen, new(block.To - 2, y - 4), new(block.To - 2, y));
            }
        }
        // Playhead
        if (_steps.FirstOrDefault(s => s.IsCurrent) is { } live && at.TryGetValue(live, out var now))
            dc.DrawRectangle(Res("TextFillColorPrimaryBrush"), null, new(now.X + now.W / 2 - 1, 0, 2, tall + 8));
    }

    Step? At(Point p) => _bars.Where(b => p.X >= b.X && p.X < b.X + b.W).Select(b => b.Step).FirstOrDefault();

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var s = At(e.GetPosition(this));
        ToolTip = s is null ? null : $"{s.Number}. {s.Title} {s.Detail}".TrimEnd();
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { if (At(e.GetPosition(this)) is { } s) Picked?.Invoke(s); }
}

/// <summary>The upcoming clicks of the auto-clicker, laid out on a time ruler.</summary>
public sealed class Cadence : FrameworkElement
{
    ClickerConfig? _c;
    double? _phase; // position of the sweep while clicking, from 0 to 1

    public Cadence() { Height = 52; ClipToBounds = true; SizeChanged += (_, _) => InvalidateVisual(); }

    public void Follow(ClickerConfig c) { _c = c; c.PropertyChanged += (_, _) => Dispatcher.BeginInvoke(InvalidateVisual); }

    /// <summary>Time shown: one second, or more if clicks are far apart.</summary>
    public static double Span(int interval) => interval <= 250 ? 1000 : interval * 5.0;

    public void Sweep(bool on)
    {
        double? next = on && _c != null ? Environment.TickCount64 % Span(_c.IntervalMs) / Span(_c.IntervalMs) : null;
        if (next is null && _phase is null) return;
        _phase = next;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_c is null || ActualWidth < 10) return;
        Brush Res(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;
        double w = ActualWidth, span = Span(_c.IntervalMs), px = w / span, line = 32;
        var mark = Res(_c.Target == ClickTarget.Key ? "Family.Keyboard" : "Family.Mouse");
        dc.DrawRectangle(Res("ControlStrongStrokeColorDefaultBrush"), null, new(0, line, w, 1));
        double step = _c.IntervalMs * px;
        if (step < 3)
        {
            // Too tight for separate marks: a solid band.
            dc.DrawRectangle(mark, null, new(0, 4, w, line - 4));
        }
        else for (double t = 0; t < span - 0.5; t += _c.IntervalMs)
        {
            double x = t * px;
            if (_c.JitterMs > 0)
            {
                // The blur around the mark: where the click may land.
                double half = Math.Min(_c.JitterMs, _c.IntervalMs) * px;
                dc.PushOpacity(0.18);
                dc.DrawRectangle(mark, null, new(Math.Max(0, x - half), 10, Math.Min(half * 2, w), line - 10));
                dc.Pop();
            }
            double wide = Math.Clamp(step * 0.3, 1.5, 5);
            for (int k = 0; k < (_c.Target == ClickTarget.Mouse ? _c.Count : 1); k++)
                dc.DrawRoundedRectangle(mark, null, new(x + k * (wide + 2), 4, wide, line - 4), 1, 1);
        }
        if (_phase is { } p) dc.DrawRectangle(Res("TextFillColorPrimaryBrush"), null, new(p * w, 0, 2, line + 4));
        void Label(string text, double x, bool right)
        {
            var f = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, Res("TextFillColorSecondaryBrush"), VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(f, new(right ? x - f.Width : x, line + 3));
        }
        Label("0", 0, false);
        Label(Estimate.Clock(span), w, true);
    }
}
