using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using StripWolf.Server.Client.Logic;
using StripWolf.Server.Client.Services;

namespace StripWolf.Server.Tests.Client;

/// <summary>The browser UI's texts: English in Strings.resx, every one translated in Strings.de.resx and Strings.nl.resx</summary>
public partial class LocalizationTests
{
    private static readonly string[] Translations = ["de", "nl"];

    /// <summary>The texts of a resx file by key; <paramref name="language"/> "" is the English Strings.resx</summary>
    private static Dictionary<string, string> Resx(string language) =>
        XDocument.Load(Path.Combine(ClientFolder(), "Resources", language.Length == 0 ? "Strings.resx" : $"Strings.{language}.resx"))
            .Root!.Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string)d.Element("value")!);

    private static string ClientFolder()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "StripWolf.Server.slnx")))
        {
            folder = folder.Parent;
        }
        Assert.NotNull(folder);
        return Path.Combine(folder.FullName, "src", "StripWolf.Server.Client");
    }

    [GeneratedRegex(@"\{\d+(:[^}]*)?\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\b[LF]\(""([^""]+)""")]
    private static partial Regex Lookup();

    private static List<string> Placeholders(string text) => Placeholder().Matches(text).Select(m => m.Value).Order(StringComparer.Ordinal).ToList();

    [Theory]
    [InlineData("de")]
    [InlineData("nl")]
    public void Every_text_is_translated_with_the_same_placeholders(string language)
    {
        var english = Resx("");
        var translated = Resx(language);

        Assert.Empty(english.Keys.Except(translated.Keys));
        Assert.Empty(translated.Keys.Except(english.Keys));
        foreach (var (key, text) in english)
        {
            Assert.False(string.IsNullOrWhiteSpace(translated[key]), $"{language}: {key} is empty");
            Assert.True(Placeholders(text).SequenceEqual(Placeholders(translated[key])), $"{language}: {key} has other placeholders than \"{text}\"");
        }
    }

    [Fact]
    public void Every_text_the_code_asks_for_exists_and_none_is_left_over()
    {
        var english = Resx("");
        var used = Directory.EnumerateFiles(ClientFolder(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => Lookup().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value))
            .ToHashSet();

        Assert.NotEmpty(used);
        Assert.Empty(used.Except(english.Keys));
        Assert.Empty(english.Keys.Except(used));
    }

    [Fact]
    public void Every_text_is_found_at_run_time_in_every_language()
    {
        foreach (var language in Translations)
        {
            var translated = Resx(language);
            foreach (var key in translated.Keys)
            {
                Assert.Equal(translated[key], Localized.Resources.GetString(key, CultureInfo.GetCultureInfo(language)));
            }
        }
    }

    [Theory]
    [InlineData("en", "Libraries", "1 series", "1,234 series", "Page 3 of 12", "1.5 MB")]
    [InlineData("de", "Bibliotheken", "1 Serie", "1.234 Serien", "Seite 3 von 12", "1,5 MB")]
    [InlineData("nl", "Bibliotheken", "1 serie", "1.234 series", "Pagina 3 van 12", "1,5 MB")]
    public void The_ui_language_picks_the_texts_and_the_number_format(string language, string libraries, string one, string many, string page, string size)
    {
        using var _ = new UiCulture(language);

        Assert.Equal(libraries, Text.Libraries);
        Assert.Equal(one, Text.SeriesCount(1));
        Assert.Equal(many, Text.SeriesCount(1234));
        Assert.Equal(page, Text.ProgressText(3, 12));
        Assert.Equal(size, Text.Bytes(1572864));
    }

    [Fact]
    public void A_dutch_library_card_reads_dutch()
    {
        using var _ = new UiCulture("nl");

        Assert.Equal("Elk uur, en bij het starten van de server", LibraryCardView.Schedule(StripWolf.Server.Contracts.Komga.ScanInterval.Hourly, true));
        Assert.Equal("Aan, importeert wijzigingen na 1 min 30 s rust", LibraryCardView.Watching(true, 90));
    }

    [Fact]
    public void A_conversion_target_problem_is_shown_in_the_ui_language_from_its_code()
    {
        using var _ = new UiCulture("de");

        Assert.Equal("Es wird kein CBZ gespeichert: Ihr Schreibordner /extra existiert nicht. Ihre PDFs, EPUBs und Solid-Archive werden stattdessen "
            + "nach jedem Scan in den Umwandlungs-Cache umgewandelt. Lege in den Bibliothekseinstellungen einen Schreibordner fest.",
            Text.ConversionTargetProblem("WRITE_FOLDER_MISSING", "/extra", "No CBZ is stored: ...", convertOnScan: true));
        // a code this client does not know: the server's words
        Assert.Equal("Something new", Text.ConversionTargetProblem("", null, "Something new", convertOnScan: false));
    }

    [Fact]
    public void An_import_folder_problem_is_shown_in_the_ui_language_from_its_code()
    {
        using var _ = new UiCulture("de");

        Assert.Equal("Der Importordner überschneidet sich mit der Bibliothek „Kids“.", Text.ImportFolderProblem("OVERLAPS_LIBRARY", "Kids", "The import folder ..."));
        // a code this client does not know: the server's words
        Assert.Equal("Something new", Text.ImportFolderProblem("NEW", null, "Something new"));
    }

    [Fact]
    public void The_heat_notice_says_how_long_the_server_must_stay_cool()
    {
        using var _ = new UiCulture("en");
        var warm = new StripWolf.Server.Contracts.Admin.HeatStateDto("SLOW", 72.5, "k10temp", 75, 85, 5, null, 30);

        Assert.EndsWith("(72.5 °C): one book at a time, with rests. It runs at full speed again once the temperature has stayed below 70 °C for 30 seconds.", Text.HeatSlow(warm));
        // cool enough now: what is left of that time
        Assert.EndsWith("The temperature is 60.4 °C now; if it stays below 70 °C, the work runs at full speed again in about 20 seconds.",
            Text.HeatSlow(warm with { Celsius = 60.4, StepsBackInSeconds = 20 }));
        var hot = warm with { Level = "PAUSED", Celsius = 86 };
        Assert.Contains("once the temperature has stayed below 80 °C for 30 seconds", Text.HeatPaused(hot));
        Assert.Contains("if it stays below 80 °C, the work goes on by itself in about 10 seconds", Text.HeatPaused(hot with { Celsius = 78, StepsBackInSeconds = 10 }));
    }

    [Theory]
    [InlineData("de.UTF-8", "de")]
    [InlineData("nl-BE", "nl")]
    [InlineData("fr.UTF-8", "en")]
    [InlineData(null, "en")]
    public void The_start_language_comes_from_blazors_lang_variable(string? lang, string expected)
    {
        using var _ = new UiCulture("en");
        LanguageChoice.UseLanguage(lang);

        Assert.Equal(expected, LanguageChoice.Current);
        Assert.Equal(expected, CultureInfo.CurrentCulture.Name);
    }

    [Fact]
    public void Every_language_has_a_name_in_itself_and_english_comes_first()
    {
        Assert.Equal(["en", .. Translations], LanguageChoice.Available.Select(l => l.Code));
        Assert.All(LanguageChoice.Available, l => Assert.False(string.IsNullOrWhiteSpace(l.Name)));
    }

    /// <summary>Shows the UI in a language on this thread until disposed</summary>
    private sealed class UiCulture : IDisposable
    {
        private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
        private readonly CultureInfo _uiCulture = CultureInfo.CurrentUICulture;

        public UiCulture(string language)
        {
            LanguageChoice.UseLanguage(language);
        }

        public void Dispose()
        {
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
            CultureInfo.CurrentCulture = _culture;
            CultureInfo.CurrentUICulture = _uiCulture;
        }
    }
}

/// <summary>Client texts are asserted in English with English number formats, whatever the machine's culture</summary>
internal static class EnglishUi
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
    }
}
