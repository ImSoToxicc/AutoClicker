using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace AutoClicker;

/// <summary>Decorative window: always on top, clicks go through it, absent from screenshots.</summary>
public abstract class GhostWindow : Window
{
    protected GhostWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Focusable = false;
        IsHitTestVisible = false;
    }

    protected nint Handle => new WindowInteropHelper(this).EnsureHandle();

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        const int exStyle = -20;
        // LAYERED | TRANSPARENT | NOACTIVATE | TOOLWINDOW
        Native.SetWindowLongPtrW(Handle, exStyle, Native.GetWindowLongPtrW(Handle, exStyle) | 0x80000 | 0x20 | 0x08000000 | 0x80);
        Native.SetWindowDisplayAffinity(Handle, 0x11);
    }
}

/// <summary>Banner at the top of the screen: what the program is doing and how to stop it.</summary>
public sealed class Overlay : GhostWindow
{
    readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
    readonly TextBlock _hint = new() { Margin = new(12, 0, 0, 0), Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xCD, 0xD3)) };
    readonly Border _dot = new() { Width = 10, Height = 10, Margin = new(0, 1, 10, 0), VerticalAlignment = VerticalAlignment.Center };

    public Overlay()
    {
        SizeToContent = SizeToContent.WidthAndHeight;
        FontSize = 14;
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x20, 0x25, 0x2B)),
            CornerRadius = new(6), Padding = new(16, 9, 16, 10),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _dot, _title, _hint } },
        };
        SizeChanged += (_, _) => { Left = (SystemParameters.PrimaryScreenWidth - ActualWidth) / 2; Top = 12; };
    }

    public void Say(string title, string hint, bool recording, Brush? swatch = null)
    {
        _title.Text = title;
        _hint.Text = hint;
        _dot.Background = swatch ?? (recording ? Brushes.OrangeRed : Brushes.LimeGreen);
        _dot.CornerRadius = new(swatch is null ? 5 : 2);
        if (!IsVisible) Show();
    }
}

/// <summary>Frame drawn while selecting an area. Placed in physical pixels, whatever the screen scaling.</summary>
public sealed class SelectionFrame : GhostWindow
{
    public SelectionFrame() => Content = new Border
    {
        BorderBrush = new SolidColorBrush(Color.FromRgb(0x2F, 0x7F, 0xD6)), BorderThickness = new(2),
        Background = new SolidColorBrush(Color.FromArgb(0x30, 0x2F, 0x7F, 0xD6)),
    };

    public void Place(int x, int y, int w, int h)
    {
        Native.SetWindowPos(Handle, -1, x, y, Math.Max(1, w), Math.Max(1, h), 0x0010); // NOACTIVATE
        if (!IsVisible) { Show(); Native.SetWindowPos(Handle, -1, x, y, Math.Max(1, w), Math.Max(1, h), 0x0010); }
    }
}
