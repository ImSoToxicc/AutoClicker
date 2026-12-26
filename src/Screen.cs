using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static AutoClicker.Native;

namespace AutoClicker;

/// <summary>An in-memory image, pixels as 0x??RRGGBB.</summary>
public sealed record Bitmap32(int Width, int Height, uint[] Pixels)
{
    public static unsafe Bitmap32 Capture(int x, int y, int w, int h)
    {
        var screen = GetDC(0);
        var dc = CreateCompatibleDC(screen);
        var info = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        var bmp = CreateDIBSection(dc, ref info, 0, out var bits, 0, 0);
        try
        {
            if (bmp == 0) throw new MacroException(T("Windows n'a pas pu capturer l'écran.", "Windows could not capture the screen."));
            var old = SelectObject(dc, bmp);
            bool ok = BitBlt(dc, 0, 0, w, h, screen, x, y, 0x00CC0020);
            SelectObject(dc, old);
            if (!ok) throw new MacroException(T("Windows a refusé la capture de l'écran (écran verrouillé ?).", "Windows refused to capture the screen (is it locked?)."));
            var pixels = new uint[w * h];
            new ReadOnlySpan<uint>((void*)bits, w * h).CopyTo(pixels);
            return new(w, h, pixels);
        }
        finally { DeleteObject(bmp); DeleteDC(dc); ReleaseDC(0, screen); }
    }

    public string ToPng()
    {
        var src = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgr32, null, Pixels, Width * 4);
        var enc = new PngBitmapEncoder { Frames = { BitmapFrame.Create(src) } };
        using var ms = new MemoryStream();
        enc.Save(ms);
        return Convert.ToBase64String(ms.ToArray());
    }

    public static BitmapSource DecodePng(string base64)
    {
        using var ms = new MemoryStream(Convert.FromBase64String(base64));
        var f = BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        f.Freeze();
        return f;
    }

    public static Bitmap32 FromPng(string base64)
    {
        var src = new FormatConvertedBitmap(DecodePng(base64), PixelFormats.Bgr32, null, 0);
        var px = new uint[src.PixelWidth * src.PixelHeight];
        src.CopyPixels(new Int32Rect(0, 0, src.PixelWidth, src.PixelHeight), px, src.PixelWidth * 4, 0);
        return new(src.PixelWidth, src.PixelHeight, px);
    }
}

/// <summary>A pattern to find on screen. Works out once which points to test first.</summary>
public sealed class Pattern
{
    const int Probes = 24, ProbeMisses = 2;
    const double Match = 0.97; // share of pixels that must match
    readonly Bitmap32 _t;
    readonly int[] _probes;

    public Pattern(Bitmap32 template)
    {
        _t = template;
        // The rarest colours of the pattern rule out wrong positions fastest.
        static uint Bucket(uint p) => p >> 4 & 0x0F0F0F;
        var freq = _t.Pixels.GroupBy(Bucket).ToDictionary(g => g.Key, g => g.Count());
        var rnd = new Random(1);
        _probes = Enumerable.Range(0, _t.Pixels.Length).OrderBy(i => freq[Bucket(_t.Pixels[i])]).ThenBy(_ => rnd.Next())
            .Take(Probes / 2).Concat(Enumerable.Range(0, Probes / 2).Select(_ => rnd.Next(_t.Pixels.Length))).ToArray();
    }

    static bool Near(uint a, uint b, int tol) =>
        Math.Abs((int)(a & 255) - (int)(b & 255)) <= tol
        && Math.Abs((int)(a >> 8 & 255) - (int)(b >> 8 & 255)) <= tol
        && Math.Abs((int)(a >> 16 & 255) - (int)(b >> 16 & 255)) <= tol;

    /// <summary>Position (top-left corner) of the first match, searching from the top.</summary>
    public (int X, int Y)? FindIn(Bitmap32 s, int tolerance)
    {
        int tw = _t.Width, th = _t.Height;
        if (tw > s.Width || th > s.Height) return null;
        var probes = _probes.Select(p => (Offset: p / tw * s.Width + p % tw, Color: _t.Pixels[p])).ToArray();
        int allowed = (int)(_t.Pixels.Length * (1 - Match));
        long best = long.MaxValue;
        var gate = new object();
        Parallel.For(0, s.Height - th + 1, (y, state) =>
        {
            if ((long)y * s.Width > Interlocked.Read(ref best)) return;
            for (int x = 0; x <= s.Width - tw; x++)
            {
                int at = y * s.Width + x, miss = 0;
                foreach (var (offset, color) in probes)
                    if (!Near(s.Pixels[at + offset], color, tolerance) && ++miss > ProbeMisses) break;
                if (miss > ProbeMisses || !Full(s, at, tolerance, allowed)) continue;
                lock (gate) best = Math.Min(best, at);
                return;
            }
        });
        return best == long.MaxValue ? null : ((int)(best % s.Width), (int)(best / s.Width));
    }

    bool Full(Bitmap32 s, int at, int tol, int allowed)
    {
        for (int y = 0; y < _t.Height; y++)
            for (int x = 0; x < _t.Width; x++)
                if (!Near(s.Pixels[at + y * s.Width + x], _t.Pixels[y * _t.Width + x], tol) && --allowed < 0) return false;
        return true;
    }

    /// <summary>Centre of the pattern, in screen coordinates.</summary>
    public (int X, int Y)? FindOnScreen(int tolerance)
    {
        var (vx, vy, w, h) = VirtualScreen();
        return FindIn(Bitmap32.Capture(vx, vy, w, h), tolerance) is var (x, y) ? (vx + x + _t.Width / 2, vy + y + _t.Height / 2) : null;
    }
}

public static class PixelColor
{
    public static uint At(int x, int y) => Bitmap32.Capture(x, y, 1, 1).Pixels[0] & 0xFFFFFF;
    public static string Hex(uint c) => "#" + c.ToString("X6");
    public static uint? Parse(string s) =>
        uint.TryParse(s.Trim().TrimStart('#'), System.Globalization.NumberStyles.HexNumber, null, out var c) && s.Trim().TrimStart('#').Length == 6 ? c : null;
    public static bool Near(uint a, uint b, int tol) =>
        Enumerable.Range(0, 3).All(i => Math.Abs((int)(a >> i * 8 & 255) - (int)(b >> i * 8 & 255)) <= tol);
}
