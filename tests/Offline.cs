using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AutoClicker;

/// <summary>Tests that send nothing to Windows and show no window.</summary>
static partial class Program
{
    static void Offline()
    {
        Step W(int ms) => new() { Kind = Kind.Wait, Ms = ms };
        Step Loop(int n) => new() { Kind = Kind.Loop, Count = n };
        Step End() => new() { Kind = Kind.EndLoop };
        // A pixel outside the screen: the condition is always false, hence always true once inverted.
        Step If(bool yes) => new() { Kind = Kind.IfColor, X = 9_999_999, Invert = yes };
        Step K(Kind k) => new() { Kind = k };
        void Lasts(string name, Macro m, int ms, int from = 0)
        {
            // A busy PC can only make it slower: too long gets another try, too short never does.
            string? error; long t; int tries = 0;
            do { var sw = Stopwatch.StartNew(); error = Play(m, 5000, from); t = sw.ElapsedMilliseconds; } while (t >= ms + 45 && ++tries < 3);
            Check($"{name} ({t} ms pour {ms})", error is null && t >= ms - 2 && t < ms + 45, error);
        }
        Lasts("boucles imbriquées 3 × 2", M(Loop(3), Loop(2), W(50), End(), End()), 300);
        Lasts("si vrai", M(If(true), W(100), K(Kind.Else), W(300), K(Kind.EndIf)), 100);
        Lasts("sinon", M(If(false), W(300), K(Kind.Else), W(100), K(Kind.EndIf)), 100);
        Lasts("sortie d'une boucle sans fin", M(Loop(0), W(100), If(true), K(Kind.Break), K(Kind.EndIf), End(), W(50)), 150);
        var off = Loop(5); off.Enabled = false;
        Lasts("bloc désactivé sauté", M(off, W(100), End(), W(100)), 100);
        var offIf = If(true); offIf.Enabled = false;
        Lasts("condition désactivée sautée avec son sinon", M(offIf, W(200), K(Kind.Else), W(200), K(Kind.EndIf), W(100)), 100);
        Lasts("arrêter la macro", M(W(100), K(Kind.Stop), W(400)), 100);
        var m = M(W(500)); m.Speed = 5; Lasts("vitesse × 5", m, 100);
        m = M(W(50)); m.Repeat = 4; m.GapMs = 20; Lasts("macro jouée 4 fois", m, 260);
        Lasts("200 pauses de 5 ms", M(Loop(200), W(5), End()), 1000);
        Lasts("jouer à partir de la 2e étape", M(W(400), W(100)), 100, 1);
        Lasts("jouer à partir de l'intérieur d'une boucle", M(W(300), Loop(3), W(100), W(50), End()), 350, 3);

        var broken = K(Kind.Text); var hidden = Loop(2); hidden.Enabled = false;
        Check("étape incomplète signalée avant de commencer", Play(M(W(1), broken)) == "Étape 2 : écrire le texte.", Play(M(W(1), broken)));
        Check("étape incomplète tolérée dans un bloc désactivé", Play(M(hidden, broken, End(), W(1))) is null);
        Check("macro vide refusée", Play(M()) is not null);
        using (var cts = new CancellationTokenSource(100))
        {
            var sw = Stopwatch.StartNew();
            using var p = new Player(M(Loop(0), End()), cts.Token);
            try { p.Run(); } catch (OperationCanceledException) { }
            Check("boucle vide sans fin annulable", sw.ElapsedMilliseconds < 250, sw.ElapsedMilliseconds);
        }
        var s = new Step { Count = -3, Ms = -5, Tolerance = 999 }; m = new Macro { Repeat = -1, Speed = 0 };
        Check("valeurs impossibles ramenées aux limites", (s.Count, s.Ms, s.Tolerance, m.Repeat, m.Speed) == (0, 0, 255, 0, 0.05));

        // Announced lengths
        m = M(W(100), Loop(3), W(200), new Step { Kind = Kind.Text, Text = "abcde", EachMs = 20 }, End());
        Check("durée d'une macro avec boucle", Estimate.Once(m.Steps) == new Estimate(1000, false, false), Estimate.Once(m.Steps));
        m.Repeat = 2; m.GapMs = 500; m.Speed = 2;
        Check("durée avec tours et vitesse", Estimate.Describe(m) == "5 étapes, environ 1,3 s pour 2 tours", Estimate.Describe(m));
        Check("boucle sans fin annoncée", Estimate.Describe(M(Loop(0), W(5), End())) == "3 étapes, sans fin");
        Check("durée dépendante de l'écran", Estimate.Describe(M(W(2000), If(true), W(500), K(Kind.EndIf))).EndsWith("au moins 2,5 s"), Estimate.Describe(M(W(2000), If(true), W(500), K(Kind.EndIf))));
        Check("bloc désactivé non compté", Estimate.Once(M(off, W(100), End(), W(100)).Steps).Ms == 100);

        List<Step> Rec(bool path, Action<Recorder> act) { var rec = new Recorder(path); act(rec); return rec.Build(); }
        void Scenario(Recorder r)
        {
            void Tap(int k) { r.OnKey(k, true); Thread.Sleep(30); r.OnKey(k, false); Thread.Sleep(30); }
            void Mo(MouseEvent e, int x, int y, int d = 0) => r.OnMouse(new(e, x, y, MouseButton.Left, d));
            r.OnKey(0x77, false); // release of the start shortcut
            Mo(MouseEvent.Move, 500, 560); Mo(MouseEvent.Down, 500, 560); Thread.Sleep(40); Mo(MouseEvent.Up, 501, 560); Thread.Sleep(60);
            r.OnKey(Keys.LCtrl, true); Tap(0x41); r.OnKey(Keys.LCtrl, false);
            Tap(0x42); r.OnKey(Keys.LShift, true); Tap(0x43); r.OnKey(Keys.LShift, false);
            r.OnKey(0x44, true); Thread.Sleep(40); r.OnKey(0x45, true); Thread.Sleep(20); r.OnKey(0x44, false); Thread.Sleep(20); r.OnKey(0x45, false);
            Mo(MouseEvent.Move, 350, 250); Mo(MouseEvent.Down, 350, 250);
            for (int i = 1; i <= 10; i++) { Mo(MouseEvent.Move, 350 + 10 * i, 250 + 5 * i); Thread.Sleep(10); }
            Mo(MouseEvent.Up, 450, 300); Thread.Sleep(50);
            Mo(MouseEvent.Wheel, 450, 300, -120); Thread.Sleep(40); Mo(MouseEvent.Wheel, 450, 300, -120);
            r.OnKey(Keys.LCtrl, true); // start of a stop shortcut, never released
        }
        var watch = Stopwatch.StartNew();
        var steps = Rec(false, Scenario);
        var real = watch.ElapsedMilliseconds;
        Check("enregistrement lisible", Shape(steps) == "Clic gauche | Appuyer sur Ctrl + A | Appuyer sur B | Appuyer sur Maj + C | Appuyer sur D | Appuyer sur E | Glisser-déposer | Molette", Shape(steps));
        var length = steps.Sum(x => x.Kind switch { Kind.Wait => x.Ms, Kind.Click or Kind.Key => x.HoldMs, _ => x.DurationMs });
        Check($"durée conservée ({length} ms pour {real})", Math.Abs(length - real) < 80);
        steps = Rec(true, Scenario);
        Check("avec trajets", Shape(steps).EndsWith("Enfoncer le bouton gauche | Trajet de souris | Relâcher le bouton gauche | Molette"), Shape(steps));
        steps = Rec(true, r => { r.OnKey(0x57, true); for (int i = 0; i < 30; i++) { r.OnMouse(new(MouseEvent.Move, 400 + i, 300, default, 0)); Thread.Sleep(12); } r.OnKey(0x57, false); });
        Check("touche maintenue pendant un mouvement", Shape(steps) == "Enfoncer W | Trajet de souris | Relâcher W", Shape(steps));
        Check("enregistrement vide", Rec(true, _ => { }).Count == 0);
    }

    /// <summary>The real window, never shown: its buttons are pressed and it is drawn to an image if a folder is given.</summary>
    static void Ui(string? images, bool light)
    {
        Store.Root = Directory.CreateTempSubdirectory("AutoClicker-essais-").FullName; // never the real macros
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; // not App: it would start the program
        foreach (var uri in new[] { $"pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent{(light ? ".Light" : ".Dark")}.xaml", "pack://application:,,,/AutoClicker;component/Theme.xaml" })
            app.Resources.MergedDictionaries.Add(new() { Source = new(uri) });

        var w = new MainWindow();
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        object? Do(string method, params object?[] a) => typeof(MainWindow).GetMethod(method, hidden)!.Invoke(w, a);
        void Pump() => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Pump();
        var body = (FrameworkElement)w.Content; w.Content = null;
        var host = new Border { Child = body };
        host.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        host.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
        TextElement.SetFontSize(host, 14);
        // All text on the background must stand out from it (coloured buttons have their own contrast).
        void Readable(string screen)
        {
            var dim = new List<string>();
            void Walk(DependencyObject d)
            {
                if (d is Button or UIElement { Visibility: not Visibility.Visible }) return;
                if (d is TextBlock { Text.Length: > 0, Foreground: SolidColorBrush b } t && b.Color is var c)
                {
                    // Fluent colours are translucent: blend them over the background.
                    double back = light ? 243 : 32, value = (0.3 * c.R + 0.59 * c.G + 0.11 * c.B) * c.A / 255 + back * (1 - c.A / 255.0);
                    if (Math.Abs(value - back) < 70) dim.Add(t.Text);
                }
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Walk(VisualTreeHelper.GetChild(d, i));
            }
            Walk(host);
            dim.RemoveAll(t => t.Length == 1 && t[0] >= 0xE700); // white icons on a coloured tile
            Check("textes lisibles : " + screen, dim.Count == 0, string.Join(" / ", dim.Take(6)));
        }
        void Shot(string name, int tab, int width = 1164, int height = 720)
        {
            w.Tabs.SelectedIndex = tab; Pump();
            host.Measure(new(width, height)); host.Arrange(new(0, 0, width, height)); host.UpdateLayout(); Pump(); host.UpdateLayout();
            Readable(name);
            if (images is null) return;
            var bmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bmp.Render(host);
            using var f = File.Create(Path.Combine(images, name + (light ? "-clair" : "") + ".png"));
            new PngBitmapEncoder { Frames = { BitmapFrame.Create(bmp) } }.Save(f);
        }
        void Hit(Button b) { b.RaiseEvent(new(ButtonBase.ClickEvent, b)); Pump(); }
        IEnumerable<Button> Palette() => ((Panel)w.Editor.Content).Children.OfType<Button>();
        void Add(Kind k) { Do("ShowPalette"); Hit(Palette().First(b => (Kind)b.Tag == k)); }
        Macro Cur() => (Macro)w.MacroList.SelectedItem;
        string Kinds() => string.Join(" ", Cur().Steps.Select(s => s.Kind));
        void Select(params int[] at) { w.StepList.SelectedItems.Clear(); foreach (var i in at) w.StepList.SelectedItems.Add(Cur().Steps[i]); Pump(); }

        if (Lang.English) { Showcase(); return; }

        // The English interface: a realistic macro for the README pictures, and no French left anywhere.
        void Showcase()
        {
            string Picture(string text)
            {
                var button = new Border { Background = new SolidColorBrush(Color.FromRgb(0x2E, 0x94, 0x61)), Width = 84, Height = 26, Child = new TextBlock { Text = text, Foreground = Brushes.White, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
                button.Measure(new(84, 26)); button.Arrange(new(0, 0, 84, 26));
                var image = new RenderTargetBitmap(84, 26, 96, 96, PixelFormats.Pbgra32); image.Render(button);
                using var ms = new MemoryStream(); new PngBitmapEncoder { Frames = { BitmapFrame.Create(image) } }.Save(ms);
                return Convert.ToBase64String(ms.ToArray());
            }
            Check("first macro named in English", Cur().Name == "My first macro", Cur().Name);
            Do("RenameTo", "Water the farm");
            Do("NewMacro_Click", w, new RoutedEventArgs()); Do("RenameTo", "Rename photos"); Cur().Hotkey = "Ctrl + F2";
            Do("NewMacro_Click", w, new RoutedEventArgs()); Do("RenameTo", "Daily export"); Cur().Hotkey = "F10";
            foreach (var s in new Step[]
            {
                new() { Kind = Kind.Window, Target = "Invoices" }, new() { Kind = Kind.Click, X = 640, Y = 360, HoldMs = 200 }, new() { Kind = Kind.Loop, Count = 5 },
                new() { Kind = Kind.Text, Text = "Paid", EachMs = 60 }, new() { Kind = Kind.Key, Keys = "Entrée", HoldMs = 150 }, new() { Kind = Kind.Wait, Ms = 400 }, new() { Kind = Kind.EndLoop },
                new() { Kind = Kind.ClickImage, Image = Picture("Export"), HoldMs = 200 }, new() { Kind = Kind.Wait, Ms = 900 }, new() { Kind = Kind.Key, Keys = "Ctrl + Maj + S", HoldMs = 200 },
            }) Cur().Steps.Add(s);
            Pump(); Select(1);
            Check("keys saved in French read in English", Cur().Steps[4].Keys == "Enter" && Cur().Steps[9].Keys == "Ctrl + Shift + S", Cur().Steps[9].Keys);

            var french = new HashSet<string>();
            void Look(object? o)
            {
                if (o is not string t || t is "Français" or "Langue / Language") return;
                if (System.Text.RegularExpressions.Regex.IsMatch(t, @"[éèêàçùîôûœ«»]|\b(le|la|les|une|un|des|du|pour|sans|vers|sur|est|en|et|ou|fois|jouer|touche|souris|clic|étape)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) french.Add(t);
            }
            void Read(DependencyObject d)
            {
                if (d is TextBlock t) Look(t.Text);
                if (d is ContentControl c) Look(c.Content);
                if (d is FrameworkElement f) { Look(f.ToolTip); Look(System.Windows.Automation.AutomationProperties.GetName(f)); }
                if (d is ComboBox b && b.ItemsSource is System.Collections.IDictionary items) foreach (var v in items.Values) Look(v);
                foreach (var child in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>()) Read(child);
            }
            Shot("en-macros", 1); Read(host); Shot("en-auto-clicker", 0); Read(host); Shot("en-settings", 2); Read(host); Shot("en-narrow", 1, 954, 520);
            Do("ShowPalette"); Read(w.Editor); Shot("en-palette", 1);
            foreach (var kind in Enum.GetValues<Kind>())
                foreach (var invert in new[] { false, true })
                {
                    var s = new Step { Kind = kind, Invert = invert, Relative = invert, Horizontal = invert, Here = invert, DurationMs = 300, Count = invert ? 2 : 0, Keys = invert ? "Suppr" : "", MaxMs = invert ? 900 : 0, Points = "5,1,2" };
                    Look(s.Title); Look(s.Detail); Read(StepEditor.Build(s, w, _ => { }));
                }
            Look(MainWindow.TrustQuestion(Cur())); Look(Estimate.Describe(Cur()));
            Do("Play", M(new Step { Kind = Kind.Break }), 0); Look(w.Status.Text);
            Check("no French left in the English interface", french.Count == 0, string.Join(" / ", french.Take(12)));
        }

        string Sentence(Action<ClickerConfig> set) { var c = new ClickerConfig(); set(c); return (string)typeof(MainWindow).GetMethod("Describe", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [c, "F6"])!; }
        Check("phrase simple", Sentence(_ => { }) == "Clic gauche toutes les 100 ms sous le curseur, jusqu'à l'arrêt", Sentence(_ => { }));
        void Full(ClickerConfig c) { c.Target = ClickTarget.Key; c.Keys = "Ctrl + V"; c.IntervalMs = 1500; c.JitterMs = 50; c.Limit = 20; }
        Check("phrase complète", Sentence(Full) == "Touche Ctrl + V environ toutes les 1,5 s, 20 fois", Sentence(Full));

        Shot("vide", 1);
        Check("macro vide : la liste des étapes à ajouter est affichée", Palette().Count() == 22, Palette().Count());
        bool all = true;
        foreach (var kind in Palette().Select(b => (Kind)b.Tag).ToArray())
        {
            int n = Cur().Steps.Count; Select(); Add(kind);
            int more = kind is Kind.Loop or Kind.IfColor or Kind.IfImage ? 2 : 1;
            if (Cur().Steps.Count != n + more || (w.StepList.SelectedItem as Step)?.Kind != kind) { all = false; Console.WriteLine("      " + kind); }
        }
        Check("ajout des 22 types d'étape", all);
        Check("bloc mal fermé signalé aussitôt", w.Trouble.Visibility == Visibility.Visible && w.Trouble.Text.Contains("Sortir de la boucle"), w.Trouble.Text);

        Hit(w.DuplicateButton);
        Check("dupliquer", Cur().Name == "Ma première macro (2)" && Cur().Steps.Count == 25, Cur().Name);
        Do("NewMacro_Click", w, new RoutedEventArgs()); Pump();
        Check("nouvelle macro sélectionnée et vide", Cur().Name == "Nouvelle macro" && Cur().Steps.Count == 0);
        Do("RenameTo", "nouvelle MACRO"); Check("changer les majuscules", Cur().Name == "nouvelle MACRO", Cur().Name);
        Do("RenameTo", "Ma première macro"); Check("nom déjà pris", Cur().Name == "Ma première macro (3)", Cur().Name);
        Do("RenameTo", "Farm: a/b?"); Check("caractères interdits", Cur().Name == "Farm- a-b-", Cur().Name);
        Do("RenameTo", "Ma séquence");

        // A click, then a loop holding a pause and a text, then a key
        Add(Kind.Click); Add(Kind.Loop); Add(Kind.Wait); Add(Kind.Text); Select(4); Add(Kind.Key);
        const string start = "Click Loop Wait Text EndLoop Key";
        Check("séquence dans l'ordre", Kinds() == start, Kinds());
        Check("décalage dans la boucle", string.Join(",", Cur().Steps.Select(s => s.Indent)) == "0,0,20,20,0,0", string.Join(",", Cur().Steps.Select(s => s.Indent)));
        Select(1); Do("Shift", 1); Check("descendre une boucle entière", Kinds() == "Click Key Loop Wait Text EndLoop", Kinds());
        Do("Shift", -1); Do("Shift", -1); Check("remonter une boucle entière", Kinds() == "Loop Wait Text EndLoop Click Key", Kinds());
        Do("Shift", -1); Check("déjà tout en haut", Kinds() == "Loop Wait Text EndLoop Click Key", Kinds());
        Do("Undo"); Do("Undo"); Pump(); Do("Undo"); Pump(); Check("annuler les trois déplacements", Kinds() == start, Kinds());
        Do("Redo"); Pump(); Check("rétablir", Kinds() == "Click Key Loop Wait Text EndLoop", Kinds());
        Do("Undo"); Pump();
        Select(0, 5); Do("MoveTo", Do("SelectedBlocks"), 3); Pump();
        Check("glisser deux étapes dans la boucle", Kinds() == "Loop Wait Click Key Text EndLoop", Kinds());
        Do("Undo"); Pump(); Select(1); Do("MoveTo", Do("SelectedBlocks"), 3); Check("boucle lâchée sur elle-même : rien ne bouge", Kinds() == start, Kinds());
        Select(1); Do("Delete"); Pump(); Check("supprimer une boucle garde son contenu", Kinds() == "Click Wait Text Key", Kinds());
        Do("Undo"); Pump();

        Do("Play", Cur(), 0); Pump();
        Check("jouer une macro incomplète montre l'étape à finir", Engine.State == EngineState.Idle && w.Status.Text == "Étape 4 : écrire le texte." && w.StepList.SelectedIndex == 3, w.Status.Text);
        var steps = Cur().Steps;
        (steps[0].X, steps[0].Y, steps[3].Text, steps[5].Keys) = (640, 360, "Bonjour", "Ctrl + Entrée");
        var noise = new Random(1);
        steps.Add(new() { Kind = Kind.ClickImage, Image = new Bitmap32(60, 24, Enumerable.Range(0, 1440).Select(i => (uint)(0x2F7FD6 + (i % 60 > 30 ? 0x500000 : 0))).ToArray()).ToPng() });
        steps.Add(new() { Kind = Kind.Window }); Pump();
        Check("raccourci déjà pris refusé", (string?)Do("Conflict", "F6", null, Cur()) == "F6 sert déjà à : démarrer ou arrêter l'auto-clic.");
        Check("message d'erreur effacé une fois l'étape corrigée", w.Status.Text == "", w.Status.Text);
        Cur().Hotkey = "F10"; Pump();
        Select(0); Shot("macros", 1); Shot("etroit", 1, 954, 520); Shot("clic", 0); Shot("reglages", 2); Shot("clic-etroit", 0, 954, 520);
        Do("ShowPalette"); Shot("palette", 1); Select(0);
        var config = (ClickerConfig)w.ClickerForm.DataContext;
        (config.IntervalMs, config.JitterMs, config.Count, config.Mode) = (400, 120, 2, AutoClicker.ClickMode.Hold); Pump(); Shot("clic-varie", 0);
        (config.IntervalMs, config.JitterMs, config.Count, config.Mode) = (100, 0, 1, AutoClicker.ClickMode.Toggle); Pump();
        Hit(w.ClearHotkey); Check("retirer le raccourci", Cur().Hotkey == "" && w.ClearHotkey.Visibility == Visibility.Collapsed);
        foreach (var k in Enum.GetValues<Kind>()) StepEditor.Build(new() { Kind = k }, w, _ => { });
        Check("formulaire de chaque type d'étape", true);

        var before = Shape(steps); Do("Flush");
        Check("macro relue du disque", Shape(Store.Load(Store.FileOf(Cur().Name)).Steps) == before);
        Check("fichiers = liste", Directory.GetFiles(Store.MacroDir).Select(Path.GetFileNameWithoutExtension).Order().SequenceEqual(w.MacroList.Items.Cast<Macro>().Select(m => m.Name).Order()));

        // Macros that come from elsewhere
        var file = Store.FileOf(Cur().Name);
        Check("macro écrite ici : de confiance", Store.Load(file).Trusted);
        Macro Foreign(string name, string json) { File.WriteAllText(Store.FileOf(name), json); return Store.Load(Store.FileOf(name)); }
        var foreign = Foreign("Reçue", "{\"Steps\":[{\"Kind\":\"Run\",\"Target\":\"programme-inconnu.exe\",\"Args\":\"/x\"}]}");
        Check("macro reçue : pas de confiance", !foreign.Trusted);
        string? asked = null; w.Ask = q => { asked = q; return false; };
        Do("Play", foreign, 0); Pump();
        Check("macro reçue : question posée, refus respecté", asked?.Contains("ouvre : programme-inconnu.exe /x") == true && Engine.State == EngineState.Idle && !foreign.Trusted, asked);
        foreign.Repeat = 2; Store.Save(foreign);
        Check("modifier une macro reçue ne la rend pas de confiance", !Store.Load(Store.FileOf("Reçue")).Trusted);
        Store.Trust(foreign); Check("macro acceptée : retenue", Store.Load(Store.FileOf("Reçue")).Trusted);
        Store.Rename(foreign, "Reçue 2"); Check("confiance gardée en renommant", Store.Load(Store.FileOf("Reçue 2")).Trusted);
        File.WriteAllText(Store.FileOf("Reçue 2"), File.ReadAllText(Store.FileOf("Reçue 2")).Replace("inconnu", "autre"));
        Check("fichier changé en dehors du programme : confiance perdue", !Store.Load(Store.FileOf("Reçue 2")).Trusted);
        foreach (var (what, json) in new[] { ("étapes nulles", "{\"Steps\":null}"), ("étape nulle", "{\"Steps\":[null]}"), ("trajet cassé", "{\"Steps\":[{\"Kind\":\"Path\",\"Points\":\"a,b\"}]}"),
            ("trajet incomplet", "{\"Steps\":[{\"Kind\":\"Path\",\"Points\":\"5\"}]}"), ("type inconnu", "{\"Steps\":[{\"Kind\":999}]}"), ("pas du JSON", "bonjour") })
        {
            bool refused = false;
            try { Foreign("Cassée", json); } catch (System.Text.Json.JsonException) { refused = true; }
            Check("fichier abîmé refusé : " + what, refused && Store.LoadAll().Broken.Contains("Cassée.json"));
        }
        var odd = Foreign("Cassée", "{\"Hotkey\":null,\"Steps\":[{\"Kind\":\"Key\",\"Keys\":null},{\"Kind\":\"ClickImage\",\"Image\":\"AAAA\"}]}");
        Check("textes nuls et image abîmée tolérés", odd.Steps.All(s => s.Problem != null) && odd.Steps[0].Title != "" && Estimate.Describe(odd) != "");
        File.Delete(Store.FileOf("Cassée")); File.Delete(Store.FileOf("Reçue 2"));

        // A long macro must stay fluid.
        var many = Enumerable.Range(0, 3000).Select(i => new Step { Kind = Kind.Wait, Ms = i }).ToList();
        var sw = Stopwatch.StartNew(); Do("OnRecorded", many); Pump(); host.UpdateLayout(); Do("Flush");
        Check($"3000 étapes ajoutées ({sw.ElapsedMilliseconds} ms)", sw.ElapsedMilliseconds < 1500);
        Select(steps.Count - 1); sw.Restart(); Do("Shift", -1); Pump(); Check($"déplacer dans 3000 étapes ({sw.ElapsedMilliseconds} ms)", sw.ElapsedMilliseconds < 300);
        w.StepList.SelectAll(); sw.Restart(); Do("Delete"); Pump(); Check($"tout supprimer ({sw.ElapsedMilliseconds} ms)", steps.Count == 0 && sw.ElapsedMilliseconds < 1500, steps.Count);
        Do("Undo"); Pump(); Check("tout récupérer", Cur().Steps.Count == 3008, Cur().Steps.Count);

    }
}
