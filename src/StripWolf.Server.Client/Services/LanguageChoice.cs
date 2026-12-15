using System.Globalization;

namespace StripWolf.Server.Client.Services;

/// <summary>
/// The UI language. js/language.js picks it before Blazor starts: the one chosen on this device, else the browser's,
/// else English. Choosing one stores it on this device and reloads, so every text and number is shown in it.
/// </summary>
public sealed class LanguageChoice(Interop interop)
{
    /// <summary>The localStorage key js/language.js reads</summary>
    public const string StorageKey = "sw.language";

    /// <summary>The UI languages with their names in their own language (Resources/Strings.resx and its translations)</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> Available = [("en", "English"), ("de", "Deutsch"), ("nl", "Nederlands")];

    /// <summary>The language the UI is shown in now</summary>
    public static string Current => LanguageOf(CultureInfo.CurrentUICulture);

    private static string LanguageOf(CultureInfo culture) => culture.Name.Split('-')[0];

    /// <summary>
    /// Shows the UI in <paramref name="lang"/>: the LANG variable that Blazor sets from js/language.js's applicationCulture
    /// ("de.UTF-8"), English for anything else. Called before the host runs, which then loads the language's satellite
    /// assembly for the current culture. The client runs with invariant globalization (no ICU data to download), so the
    /// culture gets the language's number format here: 1.234 and 1,5 in German and Dutch.
    /// </summary>
    public static void UseLanguage(string? lang)
    {
        var code = (lang ?? "").Split('.', '-', '_')[0].ToLowerInvariant();
        var culture = new CultureInfo(Available.Any(l => l.Code == code) ? code : "en");
        if (code is "de" or "nl")
        {
            culture.NumberFormat.NumberGroupSeparator = ".";
            culture.NumberFormat.NumberDecimalSeparator = ",";
        }
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = culture;
    }

    /// <summary>The language chosen on this device, or "" when the browser's language decides</summary>
    public async Task<string> ChosenAsync()
    {
        var stored = await interop.GetItemAsync(StorageKey);
        return Available.Any(l => l.Code == stored) ? stored! : "";
    }

    /// <summary>Stores <paramref name="code"/> ("" for the browser's language) and reloads the app in it</summary>
    public Task ChooseAsync(string code) => interop.CallAsync("setLanguage", code);
}
