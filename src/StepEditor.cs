using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace AutoClicker;

/// <summary>A number in a text field: accepts both comma and dot.</summary>
public sealed class NumberConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => System.Convert.ToDouble(value).ToString("0.###", CultureInfo.CurrentCulture);
    public object ConvertBack(object value, Type t, object p, CultureInfo c)
    {
        if (!double.TryParse(((string)value).Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) || Math.Abs(d) > int.MaxValue)
            return DependencyProperty.UnsetValue;
        return t == typeof(int) ? (int)Math.Round(d) : d;
    }
}

/// <summary>Checks a radio button when the value equals the parameter.</summary>
public sealed class EqualsConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => Equals(value?.ToString(), p?.ToString());
    public object ConvertBack(object value, Type t, object p, CultureInfo c) =>
        value is not true ? Binding.DoNothing : t.IsEnum ? Enum.Parse(t, (string)p) : System.Convert.ChangeType(p, t, CultureInfo.InvariantCulture);
}

/// <summary>Builds the form for the selected step.</summary>
public static class StepEditor
{
    /// <param name="play">Plays the step alone (true) or the macro from that step (false).</param>
    public static FrameworkElement Build(Step s, Window owner, Action<bool> play)
    {
        var form = new StackPanel { DataContext = s };
        void Add(UIElement e) => form.Children.Add(e);
        void Label(string text) => Add(new TextBlock { Text = text, Margin = new(0, 12, 0, 5), TextWrapping = TextWrapping.Wrap });
        void Note(string text)
        {
            var t = new TextBlock { Text = text, Margin = new(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, FontSize = 12 };
            t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            Add(t);
        }
        TextBox Box(string path, double width) 
        {
            var b = new TextBox { Width = width, HorizontalAlignment = HorizontalAlignment.Left };
            b.SetBinding(TextBox.TextProperty, new Binding(path) { Converter = new NumberConverter() });
            return b;
        }
        void Number(string label, string path, string unit = "")
        {
            Label(label);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Box(path, 100));
            row.Children.Add(new TextBlock { Text = unit, Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            Add(row);
        }
        void Text(string label, string path, bool multiline = false)
        {
            Label(label);
            var b = new TextBox { AcceptsReturn = multiline, AcceptsTab = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap };
            if (multiline) { b.MinHeight = 90; b.MaxHeight = 240; b.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; b.VerticalContentAlignment = VerticalAlignment.Top; }
            b.SetBinding(TextBox.TextProperty, new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
            Add(b);
        }
        void Check(string label, string path)
        {
            var c = new CheckBox { Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, Margin = new(0, 10, 0, 0) };
            c.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(path));
            Add(c);
        }
        void Press(string label, Func<Task> action)
        {
            var b = new Button { Content = label, Margin = new(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
            b.Click += async (_, _) => await action();
            Add(b);
        }
        void ButtonChoice()
        {
            Label(T("Bouton", "Button"));
            var c = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, DisplayMemberPath = "Value", SelectedValuePath = "Key" };
            c.ItemsSource = new Dictionary<MouseButton, string>
            {
                [MouseButton.Left] = T("Gauche", "Left"), [MouseButton.Right] = T("Droit", "Right"), [MouseButton.Middle] = T("Milieu (molette)", "Middle (wheel)"),
                [MouseButton.X1] = T("Latéral 1 (précédent)", "Side 1 (back)"), [MouseButton.X2] = T("Latéral 2 (suivant)", "Side 2 (forward)"),
            };
            c.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedValueProperty, new Binding(nameof(Step.Button)));
            Add(c);
        }
        void Position(string label, string x, string y, Action<int, int, string> set, bool pick = true)
        {
            Label(label);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Box(x, 80));
            row.Children.Add(new TextBlock { Text = "×", Margin = new(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(Box(y, 80));
            var eye = new Button { Content = "\uE7B3", ToolTip = T("Montrer cet endroit à l'écran", "Show this place on screen"), Width = 36, Height = 32, Padding = new(0), Margin = new(8, 0, 0, 0) };
            eye.SetResourceReference(Control.FontFamilyProperty, "Icons");
            System.Windows.Automation.AutomationProperties.SetName(eye, T("Montrer cet endroit à l'écran", "Show this place on screen"));
            // Read from the step at click time: fields were already committed when they lost focus.
            eye.Click += async (_, _) => await Picker.Reveal((int)typeof(Step).GetProperty(x)!.GetValue(s)!, (int)typeof(Step).GetProperty(y)!.GetValue(s)!);
            row.Children.Add(eye);
            Add(row);
            if (pick) Press(T("Choisir à l'écran", "Pick on screen"), async () => { if (await Picker.Point(owner, T("Cliquer à l'endroit voulu", "Click the place you want")) is var (px, py, c)) set(px, py, c); });
        }
        void Here()
        {
            Check(T("À la position actuelle du curseur", "Wherever the cursor is"), nameof(Step.Here));
            Position("Position", nameof(Step.X), nameof(Step.Y), (x, y, _) => { s.X = x; s.Y = y; s.Here = false; });
        }
        void KeyField(string label)
        {
            Label(label);
            var k = new KeyBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            k.SetBinding(KeyBox.ValueProperty, new Binding(nameof(Step.Keys)));
            Add(k);
            Note(T("Cliquer, puis taper la touche ou la combinaison, par exemple Ctrl + C.", "Click, then press the key or combination, for example Ctrl + C."));
        }
        void ColorField()
        {
            Position(T("Pixel à surveiller", "Pixel to watch"), nameof(Step.X), nameof(Step.Y), (x, y, c) => { s.X = x; s.Y = y; s.Color = c; });
            Label(T("Couleur attendue", "Expected colour"));
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var text = new TextBox { Width = 100 };
            text.SetBinding(TextBox.TextProperty, new Binding(nameof(Step.Color)));
            var swatch = new Border { Width = 30, Margin = new(8, 0, 0, 0), CornerRadius = new(4), BorderThickness = new(1) };
            swatch.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
            void Paint() => swatch.Background = PixelColor.Parse(s.Color) is { } c ? new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c)) : null;
            Paint();
            text.TextChanged += (_, _) => Paint();
            row.Children.Add(text); row.Children.Add(swatch);
            Add(row);
            Number(T("Écart de couleur accepté", "Colour tolerance"), nameof(Step.Tolerance), T("sur 255", "out of 255"));
        }
        void ImageField()
        {
            Label(T("Image à reconnaître", "Image to look for"));
            var image = new Image { MaxHeight = 140, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
            var frame = new Border { Child = image, Padding = new(8), MinHeight = 48, CornerRadius = new(4), BorderThickness = new(1) };
            frame.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
            void Show() { try { image.Source = s.Image == "" ? null : Bitmap32.DecodePng(s.Image); } catch (Exception e) when (e is FormatException or NotSupportedException or System.IO.IOException) { image.Source = null; } }
            Show();
            Add(frame);
            Press(T("Capturer une zone de l'écran", "Capture an area of the screen"), async () => { if (await Picker.Region(owner) is { } png) { s.Image = png; Show(); } });
            Number(T("Écart de couleur accepté", "Colour tolerance"), nameof(Step.Tolerance), T("sur 255", "out of 255"));
            Note(T("Entourer un petit élément bien distinct, comme une icône ou un bouton. Son emplacement peut changer, pas sa taille.", "Pick something small and distinct, such as an icon or a button. It may move around, but not change size."));
        }
        void Timeout() { Number(T("Abandonner après", "Give up after"), nameof(Step.TimeoutMs), "ms"); Note(T("La macro s'arrête avec un message si le délai est dépassé. 0 = attendre sans limite.", "The macro stops with a message if this time runs out. 0 = wait forever.")); }

        var title = new TextBlock { FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        title.SetBinding(TextBlock.TextProperty, new Binding(nameof(Step.Title)));
        Add(title);

        switch (s.Kind)
        {
            case Kind.Click:
                ButtonChoice(); Number(T("Nombre de clics", "Number of clicks"), nameof(Step.Count)); Here(); Number(T("Durée de l'appui", "Press length"), nameof(Step.HoldMs), "ms"); break;
            case Kind.MouseDown: case Kind.MouseUp: ButtonChoice(); Here(); break;
            case Kind.Move:
                Position("Destination", nameof(Step.X), nameof(Step.Y), (x, y, _) => { s.X = x; s.Y = y; s.Relative = false; });
                Number(T("Durée du mouvement", "Movement length"), nameof(Step.DurationMs), "ms");
                Check(T("Déplacer de cette distance au lieu d'aller à cette position (utile pour la caméra des jeux 3D)", "Move by this distance instead of going to this position (useful for the camera in 3D games)"), nameof(Step.Relative));
                break;
            case Kind.Path: Note(T($"Trajet enregistré : {s.ReadPoints().Length} points. Pour le changer, supprimer cette étape et enregistrer à nouveau.", $"Recorded path: {s.ReadPoints().Length} points. To change it, delete this step and record again.")); break;
            case Kind.Drag:
                ButtonChoice();
                Position(T("Départ", "Start"), nameof(Step.X), nameof(Step.Y), (x, y, _) => { s.X = x; s.Y = y; });
                Position(T("Arrivée", "End"), nameof(Step.X2), nameof(Step.Y2), (x, y, _) => { s.X2 = x; s.Y2 = y; });
                Number(T("Durée du mouvement", "Movement length"), nameof(Step.DurationMs), "ms"); break;
            case Kind.Wheel:
                Number(T("Nombre de crans", "Number of notches"), nameof(Step.Notches)); Note(T("Négatif vers le bas, positif vers le haut.", "Negative goes down, positive goes up."));
                Check(T("Défilement horizontal", "Horizontal scrolling"), nameof(Step.Horizontal)); Here(); break;
            case Kind.Key: KeyField(T("Touche", "Key")); Number(T("Nombre d'appuis", "Number of presses"), nameof(Step.Count)); Number(T("Durée de l'appui", "Press length"), nameof(Step.HoldMs), "ms"); break;
            case Kind.KeyDown: KeyField(T("Touche", "Key")); Note(T("La touche reste enfoncée jusqu'à une étape « Relâcher », ou jusqu'à la fin de la macro.", "The key stays down until a \"Release\" step, or until the macro ends.")); break;
            case Kind.KeyUp: KeyField(T("Touche", "Key")); break;
            case Kind.Text: Text(T("Texte à écrire", "Text to type"), nameof(Step.Text), true); Number(T("Pause entre les caractères", "Pause between characters"), nameof(Step.EachMs), "ms"); break;
            case Kind.Wait:
                Number(T("Durée", "Length"), nameof(Step.Ms), "ms"); Number(T("Durée maximale", "Maximum length"), nameof(Step.MaxMs), "ms");
                Note(T("Si la durée maximale est plus grande, la pause est tirée au hasard entre les deux.", "If the maximum is larger, the pause is picked at random between the two.")); break;
            case Kind.WaitColor: ColorField(); Check(T("Attendre au contraire que la couleur disparaisse", "Wait for the colour to disappear instead"), nameof(Step.Invert)); Timeout(); break;
            case Kind.WaitImage: ImageField(); Check(T("Attendre au contraire que l'image disparaisse", "Wait for the image to disappear instead"), nameof(Step.Invert)); Timeout(); break;
            case Kind.ClickImage: ImageField(); ButtonChoice(); Number(T("Nombre de clics", "Number of clicks"), nameof(Step.Count)); Timeout(); break;
            case Kind.Loop: Number(T("Nombre de tours", "Number of rounds"), nameof(Step.Count)); Note(T("0 = répéter sans fin, jusqu'à l'arrêt ou une étape « Sortir de la boucle ».", "0 = repeat endlessly, until stopped or until a \"Leave the loop\" step.")); break;
            case Kind.IfColor: ColorField(); Check(T("Inverser : agir si la couleur est absente", "Invert: act if the colour is absent"), nameof(Step.Invert)); break;
            case Kind.IfImage: ImageField(); Check(T("Inverser : agir si l'image est absente", "Invert: act if the image is absent"), nameof(Step.Invert)); break;
            case Kind.Window:
                Text(T("Partie du titre de la fenêtre", "Part of the window title"), nameof(Step.Target)); Note(T("Par exemple « Bloc-notes ». La fenêtre passe au premier plan ; si elle n'est pas encore ouverte, la macro l'attend.", "For example \"Notepad\". The window comes forward; if it is not open yet, the macro waits for it.")); Timeout(); break;
            case Kind.Run: Text(T("Programme, fichier ou adresse web", "Program, file or web address"), nameof(Step.Target)); Text(T("Paramètres (facultatif)", "Arguments (optional)"), nameof(Step.Args)); break;
            default: Note(T("Cette étape n'a pas de réglage.", "This step has no settings.")); break;
        }
        if (s.Kind is not (Kind.EndLoop or Kind.EndIf or Kind.Else))
            Check(s.Opens ? T("Bloc actif (décocher pour sauter tout son contenu)", "Block enabled (untick to skip everything in it)") : T("Étape active", "Step enabled"), nameof(Step.Enabled));
        var tests = new StackPanel { Margin = new(0, 20, 0, 0) };
        void Run(string label, bool alone)
        {
            var b = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new(0, 4, 0, 0) };
            b.Click += (_, _) => play(alone);
            tests.Children.Add(b);
        }
        // Part of a block makes no sense on its own.
        if (s.Family != Family.Logic) Run(T("Tester cette étape", "Test this step"), true);
        Run(T("Jouer à partir d'ici", "Play from here"), false);
        Add(tests);
        return form;
    }
}
