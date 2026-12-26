using System.Windows;
using System.Windows.Controls;

namespace AutoClicker;

/// <summary>A button that shows a key combination and replaces it with the next one pressed.</summary>
public sealed class KeyBox : Button
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(string), typeof(KeyBox),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((KeyBox)d).Render()));

    public string Value { get => (string)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    /// <summary>Global shortcut: a lone modifier is refused, and Esc cancels.</summary>
    public bool ForHotkey { get; set; }
    /// <summary>Can refuse a value by returning the reason.</summary>
    public Func<string, string?>? Check { get; set; }

    Func<int, bool, bool>? _filter;
    readonly List<int> _held = [];

    public KeyBox()
    {
        SetResourceReference(StyleProperty, typeof(Button));
        MinWidth = 130;
        HorizontalAlignment = HorizontalAlignment.Left;
        Render();
        Click += (_, _) => { if (_filter is null) Listen(); else Cancel(); };
        LostKeyboardFocus += (_, _) => Cancel();
        Unloaded += (_, _) => Cancel();
    }

    void Render() => Content = _filter != null ? T("Appuyer sur une touche…", "Press a key…") : string.IsNullOrEmpty(Value) ? T("Choisir une touche", "Choose a key") : new KeyCaps { Keys = Value };

    void Listen()
    {
        if (Engine.State != EngineState.Idle) return;
        _held.Clear();
        Hooks.KeyFilter = _filter = (key, down) =>
        {
            // Hook thread: note the keys here, the UI follows.
            if (down)
            {
                if (_held.Contains(key)) return true;
                _held.Add(key);
                if (!Keys.IsModifier(key)) Accept([.. _held]);
            }
            else if (_held.Remove(key) && Keys.IsModifier(key) && !ForHotkey) Accept([key]);
            return true;
        };
        // Mouse side buttons are accepted as shortcuts too.
        if (ForHotkey) Hooks.MouseFilter = e =>
        {
            if (e.Button < MouseButton.X1) return false;
            if (e.Type == MouseEvent.Down) Accept([.. _held, e.Button == MouseButton.X1 ? 5 : 6]);
            return true;
        };
        Render();
    }

    void Accept(int[] keys)
    {
        var mine = _filter;
        if (mine is null) return;
        Hooks.KeyFilter = null;
        if (ForHotkey) Hooks.MouseFilter = null;
        Dispatcher.BeginInvoke(() =>
        {
            if (_filter != mine) return;
            _filter = null;
            if (!(ForHotkey && keys is [Keys.Escape]))
            {
                var text = Keys.Format(keys);
                if (Check?.Invoke(text) is { } problem)
                    MessageBox.Show(Window.GetWindow(this), problem, "AutoClicker", MessageBoxButton.OK, MessageBoxImage.Information);
                else Value = text;
            }
            Render();
        });
    }

    void Cancel()
    {
        if (_filter is null) return;
        if (Hooks.KeyFilter == _filter)
        {
            Hooks.KeyFilter = null;
            if (ForHotkey) Hooks.MouseFilter = null;
        }
        _filter = null;
        Render();
    }
}
