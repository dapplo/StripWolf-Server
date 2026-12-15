using System.Globalization;
using System.Resources;

namespace StripWolf.Server.Client.Services;

/// <summary>
/// Looks up the UI texts in Resources/Strings.resx and its translations for the UI language
/// (<see cref="CultureInfo.CurrentUICulture"/>, chosen in js/start.js before Blazor starts, see <see cref="LanguageChoice"/>).
/// A text missing in a translation falls back to English; LocalizationTests make sure none is missing.
/// </summary>
public static class Localized
{
    /// <summary>The resources of every UI text; the base name is the folder and file name of Strings.resx</summary>
    public static readonly ResourceManager Resources = new("StripWolf.Server.Client.Resources.Strings", typeof(Localized).Assembly);

    /// <summary>The text <paramref name="key"/> in the UI language</summary>
    public static string L(string key) => Resources.GetString(key, CultureInfo.CurrentUICulture) ?? key;

    /// <summary>The text <paramref name="key"/> in the UI language with {0}, {1} … filled in (numbers in the UI language's format)</summary>
    public static string F(string key, params object?[] args) => string.Format(CultureInfo.CurrentCulture, L(key), args);
}
