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
            Label("Bouton");
            var c = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, DisplayMemberPath = "Value", SelectedValuePath = "Key" };
            c.ItemsSource = new Dictionary<MouseButton, string>
            {
                [MouseButton.Left] = "Gauche", [MouseButton.Right] = "Droit", [MouseButton.Middle] = "Milieu (molette)",
                [MouseButton.X1] = "Latéral 1 (précédent)", [MouseButton.X2] = "Latéral 2 (suivant)",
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
            var eye = new Button { Content = "\uE7B3", ToolTip = "Montrer cet endroit à l'écran", Width = 36, Height = 32, Padding = new(0), Margin = new(8, 0, 0, 0) };
            eye.SetResourceReference(Control.FontFamilyProperty, "Icons");
            System.Windows.Automation.AutomationProperties.SetName(eye, "Montrer cet endroit à l'écran");
            // Read from the step at click time: fields were already committed when they lost focus.
            eye.Click += async (_, _) => await Picker.Reveal((int)typeof(Step).GetProperty(x)!.GetValue(s)!, (int)typeof(Step).GetProperty(y)!.GetValue(s)!);
            row.Children.Add(eye);
            Add(row);
            if (pick) Press("Choisir à l'écran", async () => { if (await Picker.Point(owner, "Cliquer à l'endroit voulu") is var (px, py, c)) set(px, py, c); });
        }
        void Here(string label = "À la position actuelle du curseur")
        {
            Check(label, nameof(Step.Here));
            Position("Position", nameof(Step.X), nameof(Step.Y), (x, y, _) => { s.X = x; s.Y = y; s.Here = false; });
        }
        void KeyField(string label)
        {
            Label(label);
            var k = new KeyBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            k.SetBinding(KeyBox.ValueProperty, new Binding(nameof(Step.Keys)));
            Add(k);
            Note("Cliquer, puis taper la touche ou la combinaison, par exemple Ctrl + C.");
        }
        void ColorField()
        {
            Position("Pixel à surveiller", nameof(Step.X), nameof(Step.Y), (x, y, c) => { s.X = x; s.Y = y; s.Color = c; });
            Label("Couleur attendue");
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
            Number("Écart de couleur accepté", nameof(Step.Tolerance), "sur 255");
        }
        void ImageField()
        {
            Label("Image à reconnaître");
            var image = new Image { MaxHeight = 140, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
            var frame = new Border { Child = image, Padding = new(8), MinHeight = 48, CornerRadius = new(4), BorderThickness = new(1) };
            frame.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
            void Show() { try { image.Source = s.Image == "" ? null : Bitmap32.DecodePng(s.Image); } catch (Exception e) when (e is FormatException or NotSupportedException or System.IO.IOException) { image.Source = null; } }
            Show();
            Add(frame);
            Press("Capturer une zone de l'écran", async () => { if (await Picker.Region(owner) is { } png) { s.Image = png; Show(); } });
            Number("Écart de couleur accepté", nameof(Step.Tolerance), "sur 255");
            Note("Entourer un petit élément bien distinct, comme une icône ou un bouton. Son emplacement peut changer, pas sa taille.");
        }
        void Timeout() { Number("Abandonner après", nameof(Step.TimeoutMs), "ms"); Note("La macro s'arrête avec un message si le délai est dépassé. 0 = attendre sans limite."); }

        var title = new TextBlock { FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        title.SetBinding(TextBlock.TextProperty, new Binding(nameof(Step.Title)));
        Add(title);

        switch (s.Kind)
        {
            case Kind.Click:
                ButtonChoice(); Number("Nombre de clics", nameof(Step.Count)); Here(); Number("Durée de l'appui", nameof(Step.HoldMs), "ms"); break;
            case Kind.MouseDown: case Kind.MouseUp: ButtonChoice(); Here(); break;
            case Kind.Move:
                Position("Destination", nameof(Step.X), nameof(Step.Y), (x, y, _) => { s.X = x; s.Y = y; s.Relative = false; });
                Number("Durée du mouvement", nameof(Step.DurationMs), "ms");
                Check("Déplacer de cette distance au lieu d'aller à cette position (utile pour la caméra des jeux 3D)", nameof(Step.Relative));
                break;
            case Kind.Path: Note($"Trajet enregistré : {s.ReadPoints().Length} points. Pour le changer, supprimer cette étape et enregistrer à nouveau."); break;
            case Kind.Drag:
                ButtonChoice();
                Position("Départ", nameof(Step.X), nameof(Step.Y), (x, y, _) => { s.X = x; s.Y = y; });
                Position("Arrivée", nameof(Step.X2), nameof(Step.Y2), (x, y, _) => { s.X2 = x; s.Y2 = y; });
                Number("Durée du mouvement", nameof(Step.DurationMs), "ms"); break;
            case Kind.Wheel:
                Number("Nombre de crans", nameof(Step.Notches)); Note("Négatif vers le bas, positif vers le haut.");
                Check("Défilement horizontal", nameof(Step.Horizontal)); Here(); break;
            case Kind.Key: KeyField("Touche"); Number("Nombre d'appuis", nameof(Step.Count)); Number("Durée de l'appui", nameof(Step.HoldMs), "ms"); break;
            case Kind.KeyDown: KeyField("Touche"); Note("La touche reste enfoncée jusqu'à une étape « Relâcher », ou jusqu'à la fin de la macro."); break;
            case Kind.KeyUp: KeyField("Touche"); break;
            case Kind.Text: Text("Texte à écrire", nameof(Step.Text), true); Number("Pause entre les caractères", nameof(Step.EachMs), "ms"); break;
            case Kind.Wait:
                Number("Durée", nameof(Step.Ms), "ms"); Number("Durée maximale", nameof(Step.MaxMs), "ms");
                Note("Si la durée maximale est plus grande, la pause est tirée au hasard entre les deux."); break;
            case Kind.WaitColor: ColorField(); Check("Attendre au contraire que la couleur disparaisse", nameof(Step.Invert)); Timeout(); break;
            case Kind.WaitImage: ImageField(); Check("Attendre au contraire que l'image disparaisse", nameof(Step.Invert)); Timeout(); break;
            case Kind.ClickImage: ImageField(); ButtonChoice(); Number("Nombre de clics", nameof(Step.Count)); Timeout(); break;
            case Kind.Loop: Number("Nombre de tours", nameof(Step.Count)); Note("0 = répéter sans fin, jusqu'à l'arrêt ou une étape « Sortir de la boucle »."); break;
            case Kind.IfColor: ColorField(); Check("Inverser : agir si la couleur est absente", nameof(Step.Invert)); break;
            case Kind.IfImage: ImageField(); Check("Inverser : agir si l'image est absente", nameof(Step.Invert)); break;
            case Kind.Window:
                Text("Partie du titre de la fenêtre", nameof(Step.Target)); Note("Par exemple « Bloc-notes ». La fenêtre passe au premier plan ; si elle n'est pas encore ouverte, la macro l'attend."); Timeout(); break;
            case Kind.Run: Text("Programme, fichier ou adresse web", nameof(Step.Target)); Text("Paramètres (facultatif)", nameof(Step.Args)); break;
            default: Note("Cette étape n'a pas de réglage."); break;
        }
        if (s.Kind is not (Kind.EndLoop or Kind.EndIf or Kind.Else))
            Check(s.Opens ? "Bloc actif (décocher pour sauter tout son contenu)" : "Étape active", nameof(Step.Enabled));
        var tests = new StackPanel { Margin = new(0, 20, 0, 0) };
        void Run(string label, bool alone)
        {
            var b = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new(0, 4, 0, 0) };
            b.Click += (_, _) => play(alone);
            tests.Children.Add(b);
        }
        // Part of a block makes no sense on its own.
        if (s.Family != Family.Logic) Run("Tester cette étape", true);
        Run("Jouer à partir d'ici", false);
        Add(tests);
        return form;
    }
}
