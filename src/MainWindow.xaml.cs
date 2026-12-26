using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace AutoClicker;

public partial class MainWindow : Window
{
    enum Command { Clicker, Play, Record, Stop, Macro }
    sealed record Shortcut(Hotkey Hotkey, Command Command, Macro? Macro);

    readonly Settings _settings = Store.LoadSettings();
    readonly ObservableCollection<Macro> _macros = [];
    readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(600) };
    readonly DispatcherTimer _live = new() { Interval = TimeSpan.FromMilliseconds(60) };
    readonly Overlay _overlay = new();
    readonly Stack<string> _undo = [], _redo = [];
    volatile Shortcut[] _hotkeys = [];
    Macro? _macro;
    string _saved = "";
    Step? _lit;
    WindowState? _before; // we minimised the window: state to give back
    long _noticeUntil;

    public MainWindow()
    {
        InitializeComponent();
        Ask = AskInFront;

        ClickButton.ItemsSource = new Dictionary<MouseButton, string> { [MouseButton.Left] = "gauche", [MouseButton.Right] = "droit", [MouseButton.Middle] = "du milieu" };
        ClickCount.ItemsSource = new Dictionary<int, string> { [1] = "simple", [2] = "double" };
        ClickerForm.DataContext = _settings.Clicker;
        Beat.Follow(_settings.Clicker);
        foreach (var (text, ms) in new[] { ("1 par s", 1000), ("10 par s", 100), ("50 par s", 20), ("1000 par s", 1) })
        {
            var b = new Button { Content = text, FontSize = 12, Padding = new(8, 3, 8, 4), Margin = new(0, 0, 6, 0) };
            b.Click += (_, _) => _settings.Clicker.IntervalMs = ms;
            Speeds.Children.Add(b);
        }
        Partition.Picked += Reveal;
        SettingsForm.DataContext = _settings;
        BuildHotkeyRows();
        AdminButton.Visibility = Environment.IsPrivilegedProcess ? Visibility.Collapsed : Visibility.Visible;
        if (Environment.IsPrivilegedProcess) Title += " (administrateur)";

        var (macros, broken) = Store.LoadAll();
        foreach (var m in macros) Track(m);
        if (_macros.Count == 0) CreateMacro("Ma première macro");
        MacroList.ItemsSource = _macros;
        MacroList.SelectedItem = _macros.FirstOrDefault(m => m.Name == _settings.LastMacro) ?? _macros[0];
        if (broken.Count > 0) Say("Fichiers de macro illisibles, laissés tels quels : " + string.Join(", ", broken));

        _settings.PropertyChanged += (_, _) => { RebuildHotkeys(); SaveSoon(); };
        _settings.Clicker.PropertyChanged += (_, _) => { Refresh(); SaveSoon(); };
        _save.Tick += (_, _) => Flush();
        _live.Tick += (_, _) => Tick();

        Engine.Changed += () => Dispatcher.BeginInvoke(Refresh);
        Engine.Finished += (error, at) => Dispatcher.BeginInvoke(() => OnFinished(error, at));
        Engine.Recorded += steps => Dispatcher.BeginInvoke(() => OnRecorded(steps));
        Engine.Notice += text => Dispatcher.BeginInvoke(() => Warn(text));
        Hooks.HotkeyHandler = OnHotkey;
        RebuildHotkeys();
        RestorePlace();
        Closing += (_, _) => { Engine.Stop(); CommitFocus(); KeepPlace(); Flush(); Hooks.HotkeyHandler = null; _overlay.Close(); };
    }

    // ───────── Window placement ─────────

    void KeepPlace()
    {
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (r.IsEmpty || double.IsNaN(r.X + r.Y) || r.Width <= 0) return;
        _settings.Place = [r.X, r.Y, r.Width, r.Height];
        _settings.Maximized = WindowState == WindowState.Maximized;
    }

    void RestorePlace()
    {
        if (_settings.Place is [var x, var y, var w, var h])
        {
            var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            var bar = new Rect(x, y, Math.Max(w, 1), 40);
            bar.Intersect(screens);
            // An unplugged screen must not leave the window out of reach: the title bar has to be visible.
            if (!bar.IsEmpty && bar.Width >= 200 && bar.Height >= 30)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                (Left, Top) = (x, y);
            }
            (Width, Height) = (Math.Clamp(w, MinWidth, screens.Width), Math.Clamp(h, MinHeight, screens.Height));
        }
        if (_settings.Maximized) WindowState = WindowState.Maximized;
    }

    /// <summary>Starting the program a second time brings this window back.</summary>
    public void ComeForward()
    {
        if (Picker.Active) return;
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
        Activate();
    }

    // ───────── Global shortcuts ─────────

    (string Label, string Property, Func<string> Get)[] FixedHotkeys => [
        ("Démarrer ou arrêter l'auto-clic", nameof(Settings.HotClicker), () => _settings.HotClicker),
        ("Jouer ou arrêter la macro affichée", nameof(Settings.HotPlay), () => _settings.HotPlay),
        ("Commencer ou finir un enregistrement", nameof(Settings.HotRecord), () => _settings.HotRecord),
        ("Tout arrêter immédiatement", nameof(Settings.HotStop), () => _settings.HotStop)];

    void BuildHotkeyRows()
    {
        foreach (var (label, property, _) in FixedHotkeys)
        {
            int row = HotkeyGrid.RowDefinitions.Count;
            HotkeyGrid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            var box = new KeyBox { ForHotkey = true, Margin = new(0, 4, 0, 4), Check = t => Conflict(t, property, null) };
            box.SetBinding(KeyBox.ValueProperty, new Binding(property));
            Grid.SetRow(text, row); Grid.SetRow(box, row); Grid.SetColumn(box, 1);
            HotkeyGrid.Children.Add(text); HotkeyGrid.Children.Add(box);
        }
        ClickerHotkey.Check = t => Conflict(t, nameof(Settings.HotClicker), null);
        ClickerHotkey.SetBinding(KeyBox.ValueProperty, new Binding(nameof(Settings.HotClicker)) { Source = _settings });
        MacroHotkey.Check = t => Conflict(t, null, _macro);
    }

    string? Conflict(string text, string? property, Macro? macro)
    {
        if (Hotkey.Parse(text) is not { } wanted) return "Cette touche ne peut pas servir de raccourci.";
        foreach (var (label, p, get) in FixedHotkeys)
            if (p != property && Hotkey.Parse(get()) == wanted) return $"{text} sert déjà à : {label.ToLower()}.";
        var other = _macros.FirstOrDefault(m => m != macro && Hotkey.Parse(m.Hotkey) == wanted);
        return other is null ? null : $"{text} lance déjà la macro « {other.Name} ».";
    }

    void RebuildHotkeys()
    {
        var list = new List<Shortcut>();
        void Add(string text, Command c, Macro? m = null) { if (Hotkey.Parse(text) is { } h) list.Add(new(h, c, m)); }
        Add(_settings.HotStop, Command.Stop);
        Add(_settings.HotClicker, Command.Clicker);
        Add(_settings.HotPlay, Command.Play);
        Add(_settings.HotRecord, Command.Record);
        foreach (var m in _macros) Add(m.Hotkey, Command.Macro, m);
        _hotkeys = [.. list];
        Refresh();
    }

    /// <summary>Called on the hook thread. Returns true if the key is ours (applications do not see it).</summary>
    bool OnHotkey(Hotkey pressed, bool down)
    {
        var state = Engine.State;
        var hit = _hotkeys.FirstOrDefault(b => b.Hotkey == pressed);
        // During an activity, stopping must work even with Shift or Ctrl held.
        if (state != EngineState.Idle || !down) hit ??= _hotkeys.FirstOrDefault(b => b.Hotkey.Key == pressed.Key);
        if (hit is null) return false;

        if (!down)
        {
            if (hit.Command == Command.Clicker && _settings.Clicker.Mode == ClickMode.Hold && state == EngineState.Clicking) Engine.Stop();
            return true;
        }
        if (state == EngineState.Idle)
        {
            switch (hit.Command)
            {
                case Command.Stop: return false;
                case Command.Clicker: Engine.StartClicker(_settings.Clicker); break;
                case Command.Play: Dispatcher.BeginInvoke(() => Play(_macro)); break;
                case Command.Macro: Dispatcher.BeginInvoke(() => Play(hit.Macro)); break;
                case Command.Record: Dispatcher.BeginInvoke(Record); break;
            }
            return true;
        }
        bool mine = hit.Command switch
        {
            Command.Stop => true,
            Command.Clicker => state is EngineState.Clicking or EngineState.Countdown,
            Command.Record => state == EngineState.Recording,
            Command.Play => state == EngineState.Playing,
            _ => state == EngineState.Playing && Engine.Playing == hit.Macro,
        };
        if (mine) Engine.Stop();
        return mine;
    }

    // ───────── Start and stop ─────────

    /// <summary>Minimises the window if it is in front, so actions reach the intended application.</summary>
    bool StepAside()
    {
        if (!_settings.Minimize || Native.GetForegroundWindow() != new WindowInteropHelper(this).Handle) return false;
        _before = WindowState;
        WindowState = WindowState.Minimized;
        return true;
    }

    /// <param name="from">First step to play.</param>
    void Play(Macro? macro, int from = 0)
    {
        if (macro is null || Engine.State != EngineState.Idle || Picker.Active) return;
        CommitFocus();
        try { Player.Check(macro.Steps); }
        catch (MacroException e)
        {
            Warn((macro == _macro ? "" : $"« {macro.Name} » : ") + e.Message);
            if (macro == _macro && e.Step >= 0) Reveal(macro.Steps[e.Step]);
            return;
        }
        if (!Approved(macro)) return;
        Say("");
        Engine.PlayMacro(macro, StepAside() ? 400 : 0, from);
    }

    /// <summary>Asks the user; tests replace it.</summary>
    internal Func<string, bool> Ask;
    bool _asking;

    bool AskInFront(string text)
    {
        ComeForward(); // a shortcut may have been pressed in another application
        return MessageBox.Show(this, text, "AutoClicker", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    public static string TrustQuestion(Macro m) =>
        $"La macro « {m.Name} » contient des étapes créées ou modifiées en dehors d'AutoClicker sur ce PC.\n\n"
        + $"Une macro peut faire tout ce que vous pouvez faire au clavier et à la souris. Celle-ci :\n{m.Abilities()}\n\nLa jouer quand même ?";

    /// <summary>A macro that came from elsewhere only plays once the user has seen what it does and agreed.</summary>
    bool Approved(Macro macro)
    {
        if (macro.Trusted) return true;
        if (_asking) return false;
        _asking = true;
        bool agreed;
        try { agreed = Ask(TrustQuestion(macro)); }
        finally { _asking = false; }
        if (!agreed) { Say("Macro non jouée."); return false; }
        try { Store.Trust(macro); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say("Sauvegarde impossible. " + e.Message); }
        return true;
    }

    void PlayFromEditor(Step step, bool alone)
    {
        if (_macro is null) return;
        if (!alone) { Play(_macro, Math.Max(0, _macro.Steps.IndexOf(step))); return; }
        CommitFocus();
        if (!step.Enabled) { Say("Cette étape est désactivée. La réactiver pour la tester."); return; }
        var one = new Macro { Name = step.Title, Speed = _macro.Speed };
        one.Steps.Add(step);
        if (step.Problem is { } p) { Say("Impossible de tester cette étape : " + p + "."); return; }
        if (Approved(_macro)) Play(one);
    }

    void Reveal(Step step)
    {
        Tabs.SelectedIndex = 1;
        StepList.SelectedItem = step;
        StepList.ScrollIntoView(step);
    }

    void Record()
    {
        if (Engine.State != EngineState.Idle || Picker.Active) return;
        CommitFocus();
        StepAside();
        Engine.StartRecording(_settings.RecordPath);
    }

    void OnRecorded(List<Step> steps)
    {
        if (steps.Count == 0 || _macro is null) { Say("Rien n'a été enregistré."); return; }
        Flush();
        foreach (var s in steps) _macro.Steps.Add(s);
        Say(steps.Count == 1 ? "1 étape enregistrée." : $"{steps.Count} étapes enregistrées.");
        Tabs.SelectedIndex = 1;
        StepList.ScrollIntoView(steps[0]);
    }

    void OnFinished(string? error, Step? at)
    {
        if (_before is { } state) { _before = null; WindowState = state; Activate(); }
        if (error is null) return;
        Warn(error);
        if (at != null && _macro?.Steps.Contains(at) == true) Reveal(at);
    }

    void Refresh()
    {
        var state = Engine.State;
        bool idle = state == EngineState.Idle;
        ClickerButton.Content = state is EngineState.Clicking or EngineState.Countdown ? $"Arrêter ({_settings.HotClicker})" : $"Démarrer ({_settings.HotClicker})";
        PlayButton.Content = state == EngineState.Playing ? $"Arrêter ({_settings.HotPlay})" : $"Jouer ({_settings.HotPlay})";
        RecordText.Text = state == EngineState.Recording ? $"Terminer ({_settings.HotRecord})" : $"Enregistrer ({_settings.HotRecord})";
        RecordDot.CornerRadius = new(state == EngineState.Recording ? 2 : 5); // circle: record, square: stop
        ClickerButton.IsEnabled = idle || state is EngineState.Clicking or EngineState.Countdown;
        PlayButton.IsEnabled = idle || state == EngineState.Playing;
        RecordButton.IsEnabled = idle || state == EngineState.Recording;
        EmptyText.Text = $"Enregistrer ce que vous faites à la souris et au clavier avec {_settings.HotRecord}, ou ajouter les étapes une par une.";

        var c = _settings.Clicker;
        Sentence.Text = Describe(c, _settings.HotClicker);
        ClearHotkey.Visibility = string.IsNullOrEmpty(_macro?.Hotkey) ? Visibility.Collapsed : Visibility.Visible;
        ShowReminder();
        ShowLength();

        if (state != EngineState.Clicking) Beat.Sweep(false);
        if (idle) { _live.Stop(); Light(null); if (Environment.TickCount64 >= _noticeUntil) _overlay.Hide(); }
        else { _live.Start(); Tick(); }
    }

    static string Describe(ClickerConfig c, string hotkey)
    {
        string what = c.Target == ClickTarget.Key ? "Touche " + (c.Keys == "" ? "à choisir" : c.Keys)
            : (c.Count == 2 ? "Double-clic " : "Clic ") + Step.ButtonName(c.Button);
        string rhythm = (c.JitterMs > 0 ? " environ toutes les " : " toutes les ") + (c.IntervalMs == 1000 ? "secondes" : Estimate.Clock(c.IntervalMs));
        string where = c.Target == ClickTarget.Key ? "" : c.Fixed ? $" en {c.X}, {c.Y}" : " sous le curseur";
        string end = c.Limit > 0 ? $", {c.Limit:N0} fois" : c.Mode == ClickMode.Hold ? $", tant que {hotkey} est maintenu" : ", jusqu'à l'arrêt";
        return what + rhythm + where + end;
    }

    string _reminder = "";
    /// <summary>Keeps the useful shortcuts in sight and up to date.</summary>
    void ShowReminder()
    {
        var items = new[] { (_settings.HotClicker, "auto-clic"), (_settings.HotPlay, "jouer"), (_settings.HotRecord, "enregistrer"), (_settings.HotStop, "tout arrêter") };
        var now = string.Concat(items);
        if (now == _reminder) return;
        _reminder = now;
        Reminder.Children.Clear();
        foreach (var (keys, label) in items)
        {
            Reminder.Children.Add(new KeyCaps { Keys = keys });
            Reminder.Children.Add(new TextBlock { Text = label, FontSize = 12, Margin = new(6, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center, Style = (Style)FindResource("Secondary") });
        }
    }

    void ShowLength()
    {
        Partition.InvalidateVisual();
        LengthText.Text = _macro is null ? "" : Estimate.Describe(_macro);
        ScorePanel.Visibility = _macro?.Steps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void Tick()
    {
        string stop = $"{_settings.HotStop} pour arrêter";
        switch (Engine.State)
        {
            case EngineState.Countdown: _overlay.Say($"L'auto-clic démarre dans {Engine.CountdownLeft} s", stop, false); break;
            case EngineState.Clicking:
                ClicksText.Text = $"{Engine.Clicks:N0} {(Engine.Clicks < 2 ? "répétition" : "répétitions")}";
                Beat.Sweep(true);
                _overlay.Say("Auto-clic en cours", stop, false); break;
            case EngineState.Playing:
                var m = Engine.Playing;
                string lap = m is null || m.Repeat == 1 ? "" : m.Repeat == 0 ? $", tour {Engine.Lap}" : $", tour {Engine.Lap} sur {m.Repeat}";
                _overlay.Say($"Lecture de « {m?.Name} »{lap}", stop, false);
                Light(Engine.CurrentStep); break;
            case EngineState.Recording: _overlay.Say($"Enregistrement en cours, {Engine.Elapsed:m\\:ss}", $"{_settings.HotRecord} pour terminer", true); break;
            case EngineState.Idle when Environment.TickCount64 >= _noticeUntil: _live.Stop(); _overlay.Hide(); break;
        }
    }

    void Light(Step? step)
    {
        if (_lit == step) return;
        if (_lit != null) _lit.IsCurrent = false;
        if (step != null) step.IsCurrent = true;
        _lit = step;
        Partition.InvalidateVisual();
    }

    void Say(string text) => Status.Text = text;

    /// <summary>Shows a message in the window and, if it is not active, in the banner.</summary>
    void Warn(string text)
    {
        Say(text);
        if (IsActive) return;
        _noticeUntil = Environment.TickCount64 + 6000;
        _overlay.Say("AutoClicker", text, true);
        _live.Start();
    }

    void Clicker_Click(object s, RoutedEventArgs e)
    {
        if (Engine.State != EngineState.Idle) { Engine.Stop(); return; }
        CommitFocus();
        Engine.StartClicker(_settings.Clicker, 3); // time to place the cursor
    }
    void Play_Click(object s, RoutedEventArgs e) { if (Engine.State == EngineState.Idle) Play(_macro); else Engine.Stop(); }
    void Record_Click(object s, RoutedEventArgs e) { if (Engine.State == EngineState.Idle) Record(); else Engine.Stop(); }

    async void PickClicker_Click(object s, RoutedEventArgs e)
    {
        if (await Picker.Point(this, "Cliquer à l'endroit voulu") is not var (x, y, _)) return;
        (_settings.Clicker.X, _settings.Clicker.Y, _settings.Clicker.Fixed) = (x, y, true);
    }

    void Admin_Click(object s, RoutedEventArgs e)
    {
        CommitFocus(); Flush();
        if (!App.RestartElevated()) Say("Passage en administrateur annulé.");
    }

    void OpenFolder_Click(object s, RoutedEventArgs e) => Process.Start(new ProcessStartInfo(Store.MacroDir) { UseShellExecute = true })?.Dispose();

    // ───────── Autosave and undo ─────────

    void SaveSoon() { _save.Stop(); _save.Start(); }

    /// <summary>Commits the field being edited (otherwise that only happens when leaving it).</summary>
    void CommitFocus()
    {
        if (Keyboard.FocusedElement is TextBox box) box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
    }

    void Flush()
    {
        _save.Stop();
        try
        {
            if (_macro != null && Json.Write(_macro) is var json && json != _saved)
            {
                _undo.Push(_saved);
                _redo.Clear();
                _saved = json;
                Store.Save(_macro);
            }
            _settings.LastMacro = _macro?.Name ?? "";
            Store.Save(_settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say("Sauvegarde impossible. " + e.Message); }
    }

    void Undo() => Travel(_undo, _redo, "Rien à annuler.");
    void Redo() => Travel(_redo, _undo, "Rien à rétablir.");

    /// <summary>Restores a past state of the macro and keeps the current one on the other stack.</summary>
    void Travel(Stack<string> from, Stack<string> to, string nothing)
    {
        CommitFocus();
        Flush();
        if (_macro is null || !from.TryPop(out var json)) { Say(nothing); return; }
        to.Push(_saved);
        int at = StepList.SelectedIndex;
        var old = Json.Read<Macro>(json)!;
        (_macro.Repeat, _macro.Speed, _macro.GapMs) = (old.Repeat, old.Speed, old.GapMs);
        // Another macro may have taken the shortcut in the meantime.
        if (old.Hotkey == "" || Conflict(old.Hotkey, null, _macro) is null) _macro.Hotkey = old.Hotkey;
        _macro.Steps.Clear();
        foreach (var s in old.Steps) _macro.Steps.Add(s);
        _saved = Json.Write(_macro);
        try { Store.Save(_macro); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say("Sauvegarde impossible. " + e.Message); }
        StepList.SelectedIndex = Math.Min(at, _macro.Steps.Count - 1);
    }

    // ───────── Macros ─────────

    void Track(Macro m)
    {
        m.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Macro.Hotkey)) RebuildHotkeys(); ShowLength(); SaveSoon(); };
        _macros.Add(m);
    }

    Macro CreateMacro(string name, Macro? from = null)
    {
        var m = from is null ? new Macro() : Json.Read<Macro>(Json.Write(from))!;
        m.Name = Store.FreeName(name);
        m.Hotkey = "";
        m.Trusted = from?.Trusted ?? true;
        Store.Save(m);
        Track(m);
        return m;
    }

    void MacroList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MacroList.SelectedItem is not Macro m || m == _macro) return;
        CommitFocus();
        Flush();
        if (_macro != null) { _macro.Steps.CollectionChanged -= Steps_Changed; foreach (var s in _macro.Steps) s.PropertyChanged -= Step_Changed; }
        _macro = m;
        _undo.Clear();
        _redo.Clear();
        _saved = Json.Write(m);
        m.Steps.CollectionChanged += Steps_Changed;
        foreach (var s in m.Steps) s.PropertyChanged += Step_Changed;
        StepList.ItemsSource = m.Steps;
        Partition.Show(m.Steps);
        MacroOptions.DataContext = m;
        Renumber();
        ShowEditor();
        Refresh();
    }

    void NewMacro_Click(object s, RoutedEventArgs e) => Show(CreateMacro("Nouvelle macro"));
    void MacroList_DoubleClick(object s, MouseButtonEventArgs e)
    {
        // Only on a name, not on the empty area or the scroll bar.
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(MacroList, d) is ListBoxItem) Rename();
    }
    void ClearHotkey_Click(object s, RoutedEventArgs e) { if (_macro != null) _macro.Hotkey = ""; }

    void Rename_Click(object s, RoutedEventArgs e) => Rename();
    void DeleteMacro_Click(object s, RoutedEventArgs e) => DeleteMacro();
    void Duplicate_Click(object s, RoutedEventArgs e)
    {
        if (_macro is null) return;
        CommitFocus();
        Show(CreateMacro(_macro.Name, _macro));
    }
    void MacroList_KeyDown(object s, KeyEventArgs e) { if (e.Key == Key.F2) { e.Handled = true; Rename(); } }
    void Show(Macro m) { MacroList.SelectedItem = m; MacroList.ScrollIntoView(m); }

    void Rename()
    {
        if (_macro is null) return;
        var box = new TextBox { Text = _macro.Name, MinWidth = 300 };
        var ok = new Button { Content = "Renommer", IsDefault = true, Margin = new(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
        var dialog = new Window
        {
            Title = "Renommer la macro", Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight, ShowInTaskbar = false, Content = new StackPanel { Margin = new(20), Children = { box, ok } },
        };
        dialog.PreviewKeyDown += (_, k) => { if (k.Key == Key.Escape) dialog.Close(); };
        ok.Click += (_, _) => dialog.DialogResult = true;
        dialog.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        if (dialog.ShowDialog() == true) RenameTo(box.Text.Trim());
    }

    void RenameTo(string wanted)
    {
        if (_macro is null || wanted == "" || wanted == _macro.Name) return;
        Flush();
        try
        {
            // Changing only the case points to the same file: that is not a duplicate.
            var name = wanted.Equals(_macro.Name, StringComparison.OrdinalIgnoreCase) ? wanted : Store.FreeName(wanted);
            Store.Rename(_macro, name);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Say("Impossible de renommer. " + x.Message); }
    }

    void DeleteMacro()
    {
        if (_macro is not { } m || Engine.Playing == m) return;
        if (MessageBox.Show(this, $"Supprimer la macro « {m.Name} » ? Son fichier ira dans la corbeille.", "AutoClicker", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        Flush();
        try
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(Store.FileOf(m.Name),
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or OperationCanceledException) { Say("Suppression impossible. " + x.Message); return; }
        int at = _macros.IndexOf(m);
        _macro = null; // the file is gone: do not write it again
        _macros.Remove(m);
        if (_macros.Count == 0) CreateMacro("Nouvelle macro");
        MacroList.SelectedIndex = Math.Min(at, _macros.Count - 1);
        RebuildHotkeys();
    }

    // ───────── Steps ─────────

    void Steps_Changed(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Move)
        {
            foreach (Step s in e.OldItems ?? Array.Empty<Step>()) s.PropertyChanged -= Step_Changed;
            foreach (Step s in e.NewItems ?? Array.Empty<Step>()) s.PropertyChanged += Step_Changed;
        }
        // Renumber once after a burst of additions.
        if (!_renumbering) { _renumbering = true; Dispatcher.BeginInvoke(() => { _renumbering = false; Renumber(); }); }
        SaveSoon();
    }
    bool _renumbering;

    void Step_Changed(object? sender, PropertyChangedEventArgs e) 
    {
        if (Step.IsDisplayOnly(e.PropertyName)) return;
        Say(""); // any earlier complaint no longer applies
        ShowLength();
        SaveSoon();
    }

    void Renumber()
    {
        int depth = 0, n = 0;
        foreach (var s in _macro?.Steps ?? [])
        {
            if (s.Closes || s.Kind == Kind.Else) depth = Math.Max(0, depth - 1);
            s.Number = ++n;
            s.Indent = depth * 20;
            if (s.Opens || s.Kind == Kind.Else) depth++;
        }
        // An unbalanced block shows right away, not when playing.
        string? trouble = null;
        try { if (_macro != null) Player.Link(_macro.Steps); } catch (MacroException e) { trouble = e.Message; }
        ShowLength();
        Trouble.Text = trouble ?? "";
        Trouble.Visibility = trouble is null ? Visibility.Collapsed : Visibility.Visible;
        EmptyHint.Visibility = n == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    List<Step> Selected() => StepList.SelectedItems.Cast<Step>().OrderBy(s => _macro!.Steps.IndexOf(s)).ToList();

    void StepList_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        Partition.Select(StepList.SelectedItems.Cast<Step>());
        ShowEditor();
    }

    void ShowEditor()
    {
        CommitFocus();
        // Nothing selected, or several steps: offer what to add.
        if (StepList.SelectedItems.Count != 1) { ShowPalette(); return; }
        var step = (Step)StepList.SelectedItem;
        Editor.Content = StepEditor.Build(step, this, alone => PlayFromEditor(step, alone));
        EditorScroll.ScrollToTop();
    }

    void Add_Click(object sender, RoutedEventArgs e) => ShowPalette();

    /// <summary>Every possible step, in the right-hand panel. The selection is kept: the new step goes right after it.</summary>
    void ShowPalette()
    {
        CommitFocus();
        var panel = new StackPanel { Children = { new TextBlock { Text = "Ajouter une étape", FontSize = 18, FontWeight = FontWeights.SemiBold } } };
        if (StepList.SelectedItems.Count > 0) panel.Children.Add(new TextBlock
        {
            Style = (Style)FindResource("Secondary"), Margin = new(0, 6, 0, 0),
            Text = StepList.SelectedItems.Count == 1 ? $"Elle sera placée après l'étape {Selected()[0].Number}."
                : $"{StepList.SelectedItems.Count} étapes sélectionnées : une boucle ou une condition les entourera.",
        });
        void Group(string name, string brush, params (string, Kind)[] items)
        {
            panel.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, Margin = new(0, 16, 0, 4) });
            foreach (var (text, kind) in items)
            {
                var tile = new Border
                {
                    Width = 26, Height = 26, CornerRadius = new(6), Margin = new(0, 0, 10, 0), Background = (Brush)FindResource("Family." + brush),
                    Child = new TextBlock
                    {
                        Text = Step.GlyphOf(kind) is { Length: > 0 } g ? g : "\uE8AB", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 14,
                        Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    },
                };
                var b = new Button
                {
                    Tag = kind, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new(6, 4, 6, 4),
                    Background = Brushes.Transparent, BorderBrush = Brushes.Transparent,
                    Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { tile, new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } } },
                };
                System.Windows.Automation.AutomationProperties.SetName(b, text);
                b.Click += (_, _) => Insert(kind);
                panel.Children.Add(b);
            }
        }
        Group("Souris", "Mouse", ("Clic", Kind.Click), ("Déplacer la souris", Kind.Move), ("Glisser-déposer", Kind.Drag), ("Molette", Kind.Wheel),
            ("Cliquer sur une image", Kind.ClickImage), ("Enfoncer un bouton", Kind.MouseDown), ("Relâcher un bouton", Kind.MouseUp));
        Group("Attente", "Wait", ("Pause", Kind.Wait), ("Attendre une couleur", Kind.WaitColor), ("Attendre une image", Kind.WaitImage));
        Group("Clavier", "Keyboard", ("Appuyer sur une touche", Kind.Key), ("Écrire un texte", Kind.Text), ("Enfoncer une touche", Kind.KeyDown), ("Relâcher une touche", Kind.KeyUp));
        Group("Boucles et conditions", "Logic", ("Répéter", Kind.Loop), ("Sortir de la boucle", Kind.Break), ("Si une couleur…", Kind.IfColor),
            ("Si une image…", Kind.IfImage), ("Sinon", Kind.Else), ("Arrêter la macro", Kind.Stop));
        Group("Applications", "App", ("Activer une fenêtre", Kind.Window), ("Ouvrir un programme ou un site", Kind.Run));
        Editor.Content = panel;
        EditorScroll.ScrollToTop();
    }

    void Insert(Kind kind)
    {
        if (_macro is null) return;
        Flush();
        var steps = _macro.Steps;
        var selected = Selected();
        int at = selected.Count > 0 ? steps.IndexOf(selected[^1]) + 1 : steps.Count;
        var step = new Step { Kind = kind, Count = kind == Kind.Loop ? 10 : 1, DurationMs = kind is Kind.Move or Kind.Drag ? 300 : 0 };
        if (step.Opens)
        {
            // With several steps selected, the block wraps them.
            steps.Insert(at, Step.CloseFor(step));
            if (selected.Count > 1) at = steps.IndexOf(selected[0]);
        }
        steps.Insert(at, step);
        StepList.SelectedItem = step;
        StepList.ScrollIntoView(step);
    }

    void Delete()
    {
        if (_macro is null || StepList.SelectedItems.Count == 0) return;
        Flush();
        var steps = _macro.Steps;
        var doomed = StepList.SelectedItems.Cast<Step>().ToHashSet();
        int at = steps.IndexOf(Selected()[0]);
        // The bounds of a block go together; its content is kept.
        var open = new Stack<List<Step>>();
        foreach (var s in steps)
        {
            if (s.Opens) open.Push([s]);
            else if (s.Kind == Kind.Else && open.Count > 0) open.Peek().Add(s);
            else if (s.Closes && open.TryPop(out var block))
            {
                block.Add(s);
                if (doomed.Contains(block[0]) || doomed.Contains(s)) doomed.UnionWith(block);
            }
        }
        // Clear the selection first, or the right-hand panel is rebuilt for every removed step.
        StepList.SelectedItems.Clear();
        for (int i = steps.Count - 1; i >= 0; i--) if (doomed.Contains(steps[i])) steps.RemoveAt(i);
        if (steps.Count > 0) StepList.SelectedIndex = Math.Min(at, steps.Count - 1);
        StepList.Focus();
    }

    /// <summary>The selection, plus the whole content of loops and conditions whose first line is selected.</summary>
    List<Step> SelectedBlocks()
    {
        var chosen = StepList.SelectedItems.Cast<Step>().ToHashSet();
        var result = new List<Step>();
        int depth = 0; // depth inside a block taken as a whole
        foreach (var s in _macro!.Steps)
        {
            if (depth == 0 && !chosen.Contains(s)) continue;
            result.Add(s);
            if (s.Opens) depth++;
            else if (s.Closes && depth > 0) depth--;
        }
        return result;
    }

    /// <summary>Moves these steps, in order, before the step at the given index (index before the move).</summary>
    void MoveTo(List<Step> moved, int before)
    {
        if (_macro is null || moved.Count == 0) return;
        var steps = _macro.Steps;
        var set = moved.ToHashSet();
        var anchor = steps.Skip(before).FirstOrDefault(s => !set.Contains(s));
        var order = steps.Where(s => !set.Contains(s)).ToList();
        order.InsertRange(anchor is null ? order.Count : order.IndexOf(anchor), moved);
        if (order.SequenceEqual(steps)) return;
        Flush();
        var selected = StepList.SelectedItems.Cast<Step>().ToList();
        for (int i = 0; i < order.Count; i++)
            if (steps[i] != order[i]) steps.Move(steps.IndexOf(order[i]), i);
        foreach (var s in selected) if (!StepList.SelectedItems.Contains(s)) StepList.SelectedItems.Add(s);
        StepList.ScrollIntoView(moved[0]);
    }

    void Shift(int by)
    {
        if (_macro is null || StepList.SelectedItems.Count == 0) return;
        var moved = SelectedBlocks();
        var steps = _macro.Steps;
        if (by < 0) { int first = steps.IndexOf(moved[0]); if (first > 0) MoveTo(moved, first - 1); }
        else { int last = steps.IndexOf(moved[^1]); if (last < steps.Count - 1) MoveTo(moved, last + 2); }
    }

    Point? _dragFrom;

    void StepList_MouseDown(object sender, MouseButtonEventArgs e) =>
        _dragFrom = Keyboard.Modifiers == ModifierKeys.None && RowAt(e.OriginalSource) != null ? e.GetPosition(StepList) : null;

    ListBoxItem? RowAt(object source) => source is DependencyObject d ? ItemsControl.ContainerFromElement(StepList, d) as ListBoxItem : null;

    void StepList_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragFrom is not { } from || e.LeftButton != MouseButtonState.Pressed || Engine.State != EngineState.Idle) return;
        var d = e.GetPosition(StepList) - from;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragFrom = null;
        if (StepList.SelectedItems.Count == 0) return;
        try { DragDrop.DoDragDrop(StepList, new DataObject(typeof(MainWindow), this), DragDropEffects.Move); }
        finally { DropLine.Visibility = Visibility.Collapsed; }
    }

    /// <summary>Index to insert at for this height in the list, and height of the line to draw.</summary>
    (int Before, double Y) DropAt(Point p)
    {
        double bottom = 0; int last = 0;
        for (int i = 0; i < StepList.Items.Count; i++)
        {
            if (StepList.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem { IsVisible: true } row) continue; // out of view
            double top = row.TranslatePoint(new(), StepList).Y;
            if (p.Y < top + row.ActualHeight / 2) return (i, top);
            (bottom, last) = (top + row.ActualHeight, i + 1);
        }
        return (last, bottom);
    }

    void StepList_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = e.Data.GetDataPresent(typeof(MainWindow)) ? DragDropEffects.Move : DragDropEffects.None;
        if (e.Effects == DragDropEffects.None) return;
        var p = e.GetPosition(StepList);
        // Near an edge, scroll the list to reach hidden steps.
        if (FindScroll(StepList) is { } scroll) { if (p.Y < 24) scroll.LineUp(); else if (p.Y > StepList.ActualHeight - 24) scroll.LineDown(); }
        DropLine.Margin = new(8, Math.Clamp(DropAt(p).Y - 1.5, 0, Math.Max(0, StepList.ActualHeight - 3)), 8, 0);
        DropLine.Visibility = Visibility.Visible;
    }

    static ScrollViewer? FindScroll(DependencyObject d)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if ((c as ScrollViewer ?? FindScroll(c)) is { } found) return found;
        }
        return null;
    }

    void StepList_DragLeave(object sender, DragEventArgs e) => DropLine.Visibility = Visibility.Collapsed;

    void StepList_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        DropLine.Visibility = Visibility.Collapsed;
        if (_macro != null && e.Data.GetDataPresent(typeof(MainWindow))) MoveTo(SelectedBlocks(), DropAt(e.GetPosition(StepList)).Before);
    }

    string _copied = "";
    void Copy()
    {
        if (Selected() is not { Count: > 0 } s) return;
        try { Clipboard.SetText(_copied = Json.Write(s)); }
        catch (System.Runtime.InteropServices.COMException) { Say("Le presse-papiers est occupé par une autre application. Réessayer."); }
    }

    void Paste()
    {
        if (_macro is null) return;
        List<Step>? list = null;
        string text = "";
        try
        {
            if (Clipboard.ContainsText()) list = Json.Read<List<Step>>(text = Clipboard.GetText());
            if (list != null) Store.CheckSteps(list);
        }
        catch (Exception e) when (e is JsonException or System.Runtime.InteropServices.COMException) { list = null; }
        if (list is not { Count: > 0 }) { Say("Le presse-papiers ne contient pas d'étapes."); return; }
        Flush();
        if (text != _copied) _macro.Trusted = false; // steps copied from a web page or a chat
        var selected = Selected();
        int at = selected.Count > 0 ? _macro.Steps.IndexOf(selected[^1]) + 1 : _macro.Steps.Count;
        foreach (var s in list) _macro.Steps.Insert(at++, s);
        StepList.SelectedItems.Clear();
        foreach (var s in list) StepList.SelectedItems.Add(s);
    }

    void Up_Click(object s, RoutedEventArgs e) => Shift(-1);
    void Down_Click(object s, RoutedEventArgs e) => Shift(1);
    void Undo_Click(object s, RoutedEventArgs e) => Undo();
    void Redo_Click(object s, RoutedEventArgs e) => Redo();
    void Delete_Click(object s, RoutedEventArgs e) => Delete();

    void StepList_KeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        Action? run = (Keyboard.Modifiers, key) switch
        {
            (ModifierKeys.None, Key.Delete) => Delete,
            (ModifierKeys.Alt, Key.Up) => () => Shift(-1),
            (ModifierKeys.Alt, Key.Down) => () => Shift(1),
            (ModifierKeys.Control, Key.C) => Copy,
            (ModifierKeys.Control, Key.X) => () => { Copy(); Delete(); },
            (ModifierKeys.Control, Key.V) => Paste,
            (ModifierKeys.Control, Key.D) => () => { Copy(); Paste(); },
            _ => null,
        };
        if (run is null) return;
        e.Handled = true;
        run();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Enter && Keyboard.FocusedElement is TextBox { AcceptsReturn: false }) CommitFocus();
        // In a text field Ctrl + Z undoes typing; elsewhere, the last change to the macro.
        if (Tabs.SelectedIndex != 1 || Keyboard.Modifiers != ModifierKeys.Control || Keyboard.FocusedElement is TextBox) return;
        if (e.Key == Key.Z) { e.Handled = true; Undo(); }
        else if (e.Key == Key.Y) { e.Handled = true; Redo(); }
    }
}
