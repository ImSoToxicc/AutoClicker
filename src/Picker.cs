using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace AutoClicker;

/// <summary>Picks a point or an area directly on screen, without the application underneath receiving the click.</summary>
public static class Picker
{
    public static bool Active { get; private set; }

    public static async Task<(int X, int Y, string Color)?> Point(Window owner, string title)
    {
        var done = new TaskCompletionSource<(int, int)?>(TaskCreationOptions.RunContinuationsAsynchronously);
        return await Session(owner, title, T("clic pour valider, Échap pour annuler", "click to confirm, Esc to cancel"), done, e =>
        {
            if (e.Button == MouseButton.Left && e.Type == MouseEvent.Up) done.TrySetResult((e.X, e.Y));
            return e.Type != MouseEvent.Move;
        }, p => (p.Item1, p.Item2, PixelColor.Hex(PixelColor.At(p.Item1, p.Item2))));
    }

    /// <summary>Returns the PNG image (base64) of the framed area.</summary>
    public static async Task<string?> Region(Window owner)
    {
        var done = new TaskCompletionSource<(int, int, int, int)?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var frame = new SelectionFrame();
        (int X, int Y)? from = null;
        try
        {
            var png = await Session(owner, T("Entourer l'élément à reconnaître", "Draw a box around what to look for"), T("glisser avec la souris, Échap pour annuler", "drag with the mouse, Esc to cancel"), done, e =>
            {
                if (e.Type == MouseEvent.Down && e.Button == MouseButton.Left) from = (e.X, e.Y);
                else if (from is var (fx, fy))
                {
                    int x = Math.Min(fx, e.X), y = Math.Min(fy, e.Y), w = Math.Abs(e.X - fx), h = Math.Abs(e.Y - fy);
                    if (e.Type == MouseEvent.Move) owner.Dispatcher.BeginInvoke(() => { if (Active) frame.Place(x, y, w, h); });
                    if (e.Type == MouseEvent.Up && e.Button == MouseButton.Left)
                    {
                        if (w >= 4 && h >= 4) done.TrySetResult((x, y, w, h)); else from = null;
                    }
                }
                return e.Type != MouseEvent.Move;
            }, r => (Png: Bitmap32.Capture(r.Item1, r.Item2, r.Item3, r.Item4).ToPng(), 0));
            return png?.Png;
        }
        finally { frame.Close(); }
    }

    /// <summary>Frames a point on screen for a moment.</summary>
    public static async Task Reveal(int x, int y)
    {
        if (Active) return;
        var frame = new SelectionFrame();
        frame.Place(x - 18, y - 18, 36, 36);
        await Task.Delay(1500);
        frame.Close();
    }

    static async Task<TOut?> Session<TIn, TOut>(Window owner, string title, string hint, TaskCompletionSource<TIn?> done,
        Func<MouseInfo, bool> onMouse, Func<TIn, TOut> read) where TIn : struct where TOut : struct
    {
        if (Active || Engine.State != EngineState.Idle) return null;
        Active = true;
        var overlay = new Overlay();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        timer.Tick += (_, _) =>
        {
            var (x, y) = Input.Cursor();
            var c = PixelColor.At(x, y);
            overlay.Say(title, $"{x}, {y}   {PixelColor.Hex(c)}   {hint}", false,
                new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c)));
        };
        var before = owner.WindowState;
        try
        {
            owner.WindowState = WindowState.Minimized;
            await Task.Delay(250); // end of the minimise animation
            Hooks.Refresh();
            timer.Start();
            Hooks.KeyFilter = (key, down) => { if (key == Keys.Escape && !down) done.TrySetResult(null); return true; };
            Hooks.MouseFilter = onMouse;
            var result = await done.Task;
            return result is { } r ? read(r) : null;
        }
        finally
        {
            Hooks.MouseFilter = null;
            Hooks.KeyFilter = null;
            timer.Stop();
            overlay.Close();
            owner.WindowState = before;
            owner.Activate();
            Active = false;
        }
    }
}
