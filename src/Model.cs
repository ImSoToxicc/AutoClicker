using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace AutoClicker;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Notify(name);
    }
    protected virtual void Notify(string? name) => PropertyChanged?.Invoke(this, new(name));
}

public enum Kind
{
    Click, MouseDown, MouseUp, Move, Path, Drag, Wheel,
    Key, KeyDown, KeyUp, Text,
    Wait, WaitColor, WaitImage, ClickImage,
    Loop, EndLoop, Break, IfColor, IfImage, Else, EndIf, Stop,
    Window, Run,
}

public enum Family { Mouse, Keyboard, Wait, Logic, App }

/// <summary>One macro step. Each kind uses only some of the fields.</summary>
public sealed class Step : Observable
{
    Kind _kind; bool _enabled = true, _here, _relative, _horizontal, _invert;
    MouseButton _button; int _x, _y, _x2, _y2, _count = 1, _hold = 30, _duration, _ms = 500, _maxMs, _each = 10;
    int _tolerance = 12, _timeout = 10_000; double _notches = -1;
    string _keys = "", _text = "", _color = "#FFFFFF", _image = "", _target = "", _args = "", _points = "";

    public Kind Kind { get => _kind; set => Set(ref _kind, value); }
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
    public MouseButton Button { get => _button; set => Set(ref _button, value); }
    /// <summary>Act where the cursor already is.</summary>
    public bool Here { get => _here; set => Set(ref _here, value); }
    public int X { get => _x; set => Set(ref _x, value); }
    public int Y { get => _y; set => Set(ref _y, value); }
    public int X2 { get => _x2; set => Set(ref _x2, value); }
    public int Y2 { get => _y2; set => Set(ref _y2, value); }
    public bool Relative { get => _relative; set => Set(ref _relative, value); }
    /// <summary>Number of clicks, key presses or loop rounds (0 = endless loop).</summary>
    public int Count { get => _count; set => Set(ref _count, Math.Max(0, value)); }
    public int HoldMs { get => _hold; set => Set(ref _hold, Math.Max(0, value)); }
    public int DurationMs { get => _duration; set => Set(ref _duration, Math.Max(0, value)); }
    public double Notches { get => _notches; set => Set(ref _notches, value); }
    public bool Horizontal { get => _horizontal; set => Set(ref _horizontal, value); }
    public string Keys { get => _keys; set => Set(ref _keys, value ?? ""); }
    public string Text { get => _text; set => Set(ref _text, value ?? ""); }
    public int EachMs { get => _each; set => Set(ref _each, Math.Max(0, value)); }
    public int Ms { get => _ms; set => Set(ref _ms, Math.Max(0, value)); }
    public int MaxMs { get => _maxMs; set => Set(ref _maxMs, Math.Max(0, value)); }
    public string Color { get => _color; set => Set(ref _color, value ?? ""); }
    public int Tolerance { get => _tolerance; set => Set(ref _tolerance, Math.Clamp(value, 0, 255)); }
    public int TimeoutMs { get => _timeout; set => Set(ref _timeout, Math.Max(0, value)); }
    public bool Invert { get => _invert; set => Set(ref _invert, value); }
    /// <summary>PNG image as base64.</summary>
    public string Image { get => _image; set => Set(ref _image, value ?? ""); }
    /// <summary>Window title, program, file or web address.</summary>
    public string Target { get => _target; set => Set(ref _target, value ?? ""); }
    public string Args { get => _args; set => Set(ref _args, value ?? ""); }
    /// <summary>Mouse path: "delay,x,y;delay,x,y…".</summary>
    public string Points { get => _points; set => Set(ref _points, value ?? ""); }

    // Display state, never saved.
    int _number; double _indent; bool _current;
    [JsonIgnore] public int Number { get => _number; set => Set(ref _number, value); }
    [JsonIgnore] public double Indent { get => _indent; set => Set(ref _indent, value); }
    [JsonIgnore] public bool IsCurrent { get => _current; set => Set(ref _current, value); }
    public static bool IsDisplayOnly(string? property) => property is nameof(Number) or nameof(Indent) or nameof(IsCurrent) or nameof(Title) or nameof(Detail) or nameof(Problem) or nameof(Thumbnail);

    protected override void Notify(string? name)
    {
        base.Notify(name);
        if (IsDisplayOnly(name)) return;
        base.Notify(nameof(Title));
        base.Notify(nameof(Detail));
        base.Notify(nameof(Problem));
        if (name == nameof(Image)) { _thumbnail = null; base.Notify(nameof(Thumbnail)); }
    }

    /// <summary>What is missing before the step can be played, or null if it is complete.</summary>
    [JsonIgnore]
    public string? Problem => Kind switch
    {
        Kind.Key or Kind.KeyDown or Kind.KeyUp when AutoClicker.Keys.Parse(Keys) is null => Keys == "" ? "choisir une touche" : $"touche inconnue : {Keys}",
        Kind.Text when Text == "" => "écrire le texte",
        Kind.WaitColor or Kind.IfColor when PixelColor.Parse(Color) is null => "couleur attendue sous la forme #FF8800",
        Kind.WaitImage or Kind.IfImage or Kind.ClickImage when Thumbnail is null => "capturer l'image à reconnaître",
        Kind.Window when string.IsNullOrWhiteSpace(Target) => "indiquer le titre de la fenêtre",
        Kind.Run when string.IsNullOrWhiteSpace(Target) => "indiquer quoi ouvrir",
        _ => null,
    };

    System.Windows.Media.Imaging.BitmapSource? _thumbnail;
    [JsonIgnore]
    public System.Windows.Media.Imaging.BitmapSource? Thumbnail
    {
        get
        {
            if (_thumbnail is null && Image != "")
                try { _thumbnail = Bitmap32.DecodePng(Image); }
                catch (Exception e) when (e is not OutOfMemoryException) { } // damaged image: reported by Problem
            return _thumbnail;
        }
    }

    [JsonIgnore] public bool Opens => Kind is Kind.Loop or Kind.IfColor or Kind.IfImage;
    [JsonIgnore] public bool Closes => Kind is Kind.EndLoop or Kind.EndIf;

    public Step Clone() => Json.Read<Step>(Json.Write(this))!;
    public static Step CloseFor(Step opener) => new() { Kind = opener.Kind == Kind.Loop ? Kind.EndLoop : Kind.EndIf };

    public (int Ms, int X, int Y)[] ReadPoints() => Points.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p =>
    {
        var v = p.Split(',');
        return (int.Parse(v[0], CultureInfo.InvariantCulture), int.Parse(v[1], CultureInfo.InvariantCulture), int.Parse(v[2], CultureInfo.InvariantCulture));
    }).ToArray();

    string? _pathOf; double _pathMs;
    /// <summary>Length of the recorded path.</summary>
    [JsonIgnore]
    public double PathMs
    {
        get
        {
            if (_pathOf != Points) { _pathMs = ReadPoints().Sum(p => (double)p.Ms); _pathOf = Points; }
            return _pathMs;
        }
    }

    /// <summary>Icon (Segoe Fluent Icons font).</summary>
    [JsonIgnore] public string Glyph => GlyphOf(Kind);
    public static string GlyphOf(Kind kind) => kind switch
    {
        Kind.Move or Kind.Path => "\uE7C2",
        Kind.Drag => "\uE8AB",
        Kind.Wheel => "\uE8CB",
        Kind.ClickImage or Kind.WaitImage or Kind.IfImage => "\uE8B9",
        Kind.WaitColor or Kind.IfColor => "\uE790",
        Kind.Text => "\uE8D2",
        Kind.Key or Kind.KeyDown or Kind.KeyUp => "\uE765",
        Kind.Wait => "\uE916",
        Kind.Loop => "\uE8EE",
        Kind.Break => "\uE8BB",
        Kind.Stop => "\uE71A",
        Kind.Window => "\uE737",
        Kind.Run => "\uE8A7",
        Kind.Else or Kind.EndIf or Kind.EndLoop => "",
        _ => "\uE962",
    };

    [JsonIgnore]
    public Family Family => Kind switch
    {
        <= Kind.Wheel or Kind.ClickImage => Family.Mouse,
        <= Kind.Text => Family.Keyboard,
        <= Kind.WaitImage => Family.Wait,
        <= Kind.Stop => Family.Logic,
        _ => Family.App,
    };

    public static string ButtonName(MouseButton b) => b switch
    {
        MouseButton.Left => "gauche", MouseButton.Right => "droit", MouseButton.Middle => "du milieu",
        MouseButton.X1 => "latéral 1", _ => "latéral 2",
    };

    public static string Duration(int ms) => ms < 1000 ? $"{ms} ms" : $"{ms / 1000.0:0.##} s";

    [JsonIgnore]
    public string Title => Kind switch
    {
        Kind.Click => (Count == 2 ? "Double-clic " : Count > 2 ? $"{Count} clics " : "Clic ") + ButtonName(Button),
        Kind.MouseDown => "Enfoncer le bouton " + ButtonName(Button),
        Kind.MouseUp => "Relâcher le bouton " + ButtonName(Button),
        Kind.Move => "Déplacer la souris",
        Kind.Path => "Trajet de souris",
        Kind.Drag => "Glisser-déposer",
        Kind.Wheel => Horizontal ? "Molette horizontale" : "Molette",
        Kind.Key => "Appuyer sur " + Or(Keys, "…"),
        Kind.KeyDown => "Enfoncer " + Or(Keys, "…"),
        Kind.KeyUp => "Relâcher " + Or(Keys, "…"),
        Kind.Text => "Écrire un texte",
        Kind.Wait => "Attendre",
        Kind.WaitColor => Invert ? "Attendre qu'une couleur disparaisse" : "Attendre une couleur",
        Kind.WaitImage => Invert ? "Attendre qu'une image disparaisse" : "Attendre une image",
        Kind.ClickImage => "Cliquer sur une image",
        Kind.Loop => Count == 0 ? "Répéter sans fin" : $"Répéter {Count} fois",
        Kind.EndLoop => "Fin de la boucle",
        Kind.Break => "Sortir de la boucle",
        Kind.IfColor => Invert ? "Si la couleur est absente" : "Si la couleur est présente",
        Kind.IfImage => Invert ? "Si l'image est absente" : "Si l'image est visible",
        Kind.Else => "Sinon",
        Kind.EndIf => "Fin de la condition",
        Kind.Stop => "Arrêter la macro",
        Kind.Window => "Activer une fenêtre",
        _ => "Ouvrir",
    };

    [JsonIgnore]
    public string Detail => Problem ?? Kind switch
    {
        Kind.Click or Kind.MouseDown or Kind.MouseUp => Here ? "à la position du curseur" : $"en {X}, {Y}",
        Kind.Move => (Relative ? $"de {X}, {Y}" : $"vers {X}, {Y}") + (DurationMs > 0 ? $" en {Duration(DurationMs)}" : ""),
        Kind.Path => PathDetail(),
        Kind.Drag => $"de {X}, {Y} à {X2}, {Y2}",
        Kind.Wheel => $"{Math.Abs(Notches):0.##} cran{(Math.Abs(Notches) >= 2 ? "s" : "")} vers "
            + (Horizontal ? (Notches < 0 ? "la gauche" : "la droite") : (Notches < 0 ? "le bas" : "le haut")),
        Kind.Key => string.Join(", ", new[] { Count > 1 ? $"{Count} fois" : "", HoldMs >= 200 ? $"pendant {Duration(HoldMs)}" : "" }.Where(s => s != "")),
        Kind.Text => Text.ReplaceLineEndings(" ↵ "),
        Kind.Wait => MaxMs > Ms ? $"entre {Duration(Ms)} et {Duration(MaxMs)}" : Duration(Ms),
        Kind.WaitColor or Kind.IfColor => $"{Color} en {X}, {Y}",
        Kind.Window => Target,
        Kind.Run => Target + (Args == "" ? "" : " " + Args),
        _ => "",
    };

    string PathDetail()
    {
        if (Points == "") return "vide";
        var last = Points[(Points.LastIndexOf(';') + 1)..].Split(',');
        return $"jusqu'à {last[1]}, {last[2]}";
    }

    static string Or(string s, string fallback) => string.IsNullOrWhiteSpace(s) ? fallback : s;
}

public sealed class Macro : Observable
{
    string _hotkey = ""; int _repeat = 1, _gap = 100; double _speed = 1; string _name = "";

    [JsonIgnore] public string Name { get => _name; set => Set(ref _name, value); }
    public string Hotkey { get => _hotkey; set => Set(ref _hotkey, value ?? ""); }
    /// <summary>Number of runs, 0 = endless.</summary>
    public int Repeat { get => _repeat; set => Set(ref _repeat, Math.Max(0, value)); }
    public int GapMs { get => _gap; set => Set(ref _gap, Math.Max(0, value)); }
    public double Speed { get => _speed; set => Set(ref _speed, Math.Clamp(value, 0.05, 100)); }
    public ObservableCollection<Step> Steps { get; set; } = [];

    /// <summary>False when the file was not written by this program on this PC: the user is asked before it plays.</summary>
    [JsonIgnore] public bool Trusted { get; set; } = true;

    /// <summary>What an unknown macro is able to do, for the user to decide.</summary>
    public string Abilities()
    {
        var on = Steps.Where(s => s.Enabled).ToList();
        var lines = on.Where(s => s.Kind == Kind.Run).Select(s => "ouvre : " + Short(s.Target + " " + s.Args)).Distinct().ToList();
        lines.AddRange(on.Where(s => s.Kind == Kind.Text).Select(s => "écrit : " + Short(s.Text)).Distinct());
        if (lines.Count > 8) lines = [.. lines.Take(8), $"et {lines.Count - 8} autres"];
        if (on.Any(s => s.Kind is Kind.Key or Kind.KeyDown)) lines.Add("appuie sur des touches du clavier");
        if (on.Any(s => s.Family == Family.Mouse)) lines.Add("utilise la souris");
        return string.Join("\n", lines.Select(l => "•  " + l));

        static string Short(string text)
        {
            text = text.ReplaceLineEndings(" ").Trim();
            return text.Length > 120 ? text[..120] + "…" : text;
        }
    }
}

public enum ClickTarget { Mouse, Key }
public enum ClickMode { Toggle, Hold }

public sealed class ClickerConfig : Observable
{
    ClickTarget _target; MouseButton _button; int _count = 1; string _keys = "Espace";
    int _interval = 100, _jitter, _limit, _x, _y; bool _fixed; ClickMode _mode;

    public ClickTarget Target { get => _target; set => Set(ref _target, value); }
    public MouseButton Button { get => _button; set => Set(ref _button, value); }
    /// <summary>1 = single click, 2 = double click.</summary>
    public int Count { get => _count; set => Set(ref _count, Math.Max(0, value)); }
    public string Keys { get => _keys; set => Set(ref _keys, value ?? ""); }
    public int IntervalMs { get => _interval; set => Set(ref _interval, Math.Clamp(value, 1, 86_400_000)); }
    public int JitterMs { get => _jitter; set => Set(ref _jitter, Math.Clamp(value, 0, 86_400_000)); }
    /// <summary>0 = until stopped.</summary>
    public int Limit { get => _limit; set => Set(ref _limit, Math.Max(0, value)); }
    public bool Fixed { get => _fixed; set => Set(ref _fixed, value); }
    public int X { get => _x; set => Set(ref _x, value); }
    public int Y { get => _y; set => Set(ref _y, value); }
    public ClickMode Mode { get => _mode; set => Set(ref _mode, value); }
}

public sealed class Settings : Observable
{
    string _click = "F6", _play = "F7", _record = "F8", _stop = "F9"; bool _path = true, _minimize = true;

    public string HotClicker { get => _click; set => Set(ref _click, value); }
    public string HotPlay { get => _play; set => Set(ref _play, value); }
    public string HotRecord { get => _record; set => Set(ref _record, value); }
    public string HotStop { get => _stop; set => Set(ref _stop, value); }
    public bool RecordPath { get => _path; set => Set(ref _path, value); }
    public bool Minimize { get => _minimize; set => Set(ref _minimize, value); }
    public string LastMacro { get; set; } = "";
    /// <summary>Window position and size when last used.</summary>
    public double[]? Place { get; set; }
    public bool Maximized { get; set; }
    public ClickerConfig Clicker { get; set; } = new();
}

public static class Json
{
    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { SkipDefaults } },
    };

    /// <summary>Writes only the step fields that differ from their default, to keep files readable.</summary>
    static void SkipDefaults(JsonTypeInfo info)
    {
        if (info.Type != typeof(Step)) return;
        var blank = new Step();
        foreach (var p in info.Properties)
        {
            if (p.Get is null || p.Name == nameof(Step.Kind)) continue;
            var standard = p.Get(blank);
            p.ShouldSerialize = (_, value) => !Equals(value, standard);
        }
    }

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T? Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}

/// <summary>Settings and macros, in readable files next to the program.</summary>
public static class Store
{
    /// <summary>Program folder. Tests replace it so they never touch real macros.</summary>
    public static string Root { get; set; } = Path.GetDirectoryName(Environment.ProcessPath)!;
    public static string MacroDir => Path.Combine(Root, "Macros");
    static string SettingsFile => Path.Combine(Root, "reglages.json");

    public static string FileOf(string name) => Path.Combine(MacroDir, name + ".json");

    static void WriteSafely(string file, string content)
    {
        // Goes through a temporary file: a power cut cannot leave a half-written macro.
        var temp = file + ".tmp";
        File.WriteAllText(temp, content);
        File.Move(temp, file, true);
    }

    public static Settings LoadSettings()
    {
        try { return File.Exists(SettingsFile) ? Json.Read<Settings>(File.ReadAllText(SettingsFile)) ?? new() : new(); }
        catch (JsonException) { return new(); }
    }
    // Fingerprints of the macros written here, by name. A macro that is missing or different came from elsewhere.
    static string TrustFile => Path.Combine(Root, "trusted.json");
    static Dictionary<string, string> LoadTrust()
    {
        try { return File.Exists(TrustFile) ? Json.Read<Dictionary<string, string>>(File.ReadAllText(TrustFile)) ?? [] : []; }
        catch (JsonException) { return []; }
    }
    static string Fingerprint(string json) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));

    /// <summary>Remembers that the user accepts this macro as it is now.</summary>
    public static void Trust(Macro m) => Trust(m, Json.Write(m));
    static void Trust(Macro m, string json)
    {
        m.Trusted = true;
        var all = LoadTrust();
        var print = Fingerprint(json);
        if (all.GetValueOrDefault(m.Name) == print) return;
        all[m.Name] = print;
        foreach (var gone in all.Keys.Where(n => n != m.Name && !File.Exists(FileOf(n))).ToList()) all.Remove(gone);
        WriteSafely(TrustFile, Json.Write(all));
    }

    public static void Save(Settings s) => WriteSafely(SettingsFile, Json.Write(s));

    public static Macro Load(string file)
    {
        var m = Json.Read<Macro>(File.ReadAllText(file)) ?? throw new JsonException("fichier vide");
        CheckSteps(m.Steps);
        m.Name = Path.GetFileNameWithoutExtension(file);
        m.Trusted = LoadTrust().GetValueOrDefault(m.Name) == Fingerprint(Json.Write(m));
        return m;
    }

    /// <summary>Refuses steps that no version of this program could have written, before they reach the UI.</summary>
    public static void CheckSteps(IEnumerable<Step>? steps)
    {
        if (steps is null || steps.Any(s => s is null)) throw new JsonException("étapes manquantes");
        foreach (var s in steps)
        {
            if (!Enum.IsDefined(s.Kind) || !Enum.IsDefined(s.Button)) throw new JsonException("type d'étape inconnu");
            try { s.ReadPoints(); }
            catch (Exception e) when (e is FormatException or OverflowException or IndexOutOfRangeException) { throw new JsonException("trajet de souris illisible"); }
        }
    }

    public static void Rename(Macro m, string name)
    {
        File.Move(FileOf(m.Name), FileOf(name));
        m.Name = name;
        if (m.Trusted) Trust(m);
    }
    public static void Save(Macro m)
    {
        Directory.CreateDirectory(MacroDir);
        var json = Json.Write(m);
        WriteSafely(FileOf(m.Name), json);
        if (m.Trusted) Trust(m, json);
    }

    public static (List<Macro> Macros, List<string> Broken) LoadAll()
    {
        Directory.CreateDirectory(MacroDir);
        var macros = new List<Macro>(); var broken = new List<string>();
        foreach (var f in Directory.GetFiles(MacroDir, "*.json").Order())
            try { macros.Add(Load(f)); }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { broken.Add(Path.GetFileName(f)); }
        return (macros, broken);
    }

    public static string FreeName(string wanted)
    {
        var bad = Path.GetInvalidFileNameChars();
        wanted = new string(wanted.Select(c => bad.Contains(c) ? '-' : c).ToArray()).Trim(' ', '.');
        if (wanted == "") wanted = "Macro";
        var name = wanted;
        for (int i = 2; File.Exists(FileOf(name)); i++) name = $"{wanted} ({i})";
        return name;
    }
}
