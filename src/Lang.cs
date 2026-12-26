global using static AutoClicker.Lang;
using System.Globalization;
using System.Windows.Markup;

namespace AutoClicker;

/// <summary>The language of the interface. Both versions of a text sit side by side where it is used.</summary>
public static class Lang
{
    public static bool English { get; private set; }

    /// <param name="code">"fr", "en", or empty to follow Windows.</param>
    public static void Use(string code)
    {
        English = (code == "" ? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName : code) != "fr";
        // Numbers match the language of the sentences around them.
        CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo(English ? "en-US" : "fr-FR");
    }

    public static string T(string french, string english) => English ? english : french;
}

/// <summary>The same thing in XAML: {l:T 'Bonjour', 'Hello'}.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension(string french, string english) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider services) => T(french, english);
}
