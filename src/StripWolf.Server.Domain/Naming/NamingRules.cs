using System.Text;

namespace StripWolf.Server.Domain.Naming;

/// <summary>
/// The languages a library's file names can be written in. A library lists some of them, or none for "fits most" (all rules
/// together). Codes are ISO 639-1.
/// </summary>
public static class NamingLanguages
{
    /// <summary>German: Band, Bd., Heft, Nr., Teil, Folge; ae/oe/ue/ss stand for ä/ö/ü/ß</summary>
    public const string German = "de";

    /// <summary>English: Vol., Volume, Issue, No., Book, Part, Chapter</summary>
    public const string English = "en";

    /// <summary>French: Tome, T., Album, Vol., N°, Numéro, Épisode</summary>
    public const string French = "fr";

    /// <summary>Dutch: Deel, Album, Nr., Vol.</summary>
    public const string Dutch = "nl";

    /// <summary>All known codes, in display order</summary>
    public static IReadOnlyList<string> All { get; } = [German, English, French, Dutch];

    /// <summary>The known codes of <paramref name="codes"/> (case ignored, unknown ones and duplicates dropped), in <see cref="All"/> order</summary>
    public static IReadOnlyList<string> Normalize(IEnumerable<string?>? codes)
    {
        if (codes is null)
        {
            return [];
        }
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var code in codes)
        {
            if (!string.IsNullOrWhiteSpace(code))
            {
                set.Add(code.Trim().ToLowerInvariant());
            }
        }
        return All.Where(set.Contains).ToList();
    }
}

/// <summary>
/// The language-dependent parts of reading names from files: the words that announce a book's number ("Band 5", "Tome 3") and how
/// letters are folded to compare spellings ("Schiffbrüchigen" and "schiffbruechigen" are the same word in German).
/// </summary>
public sealed class NamingRules
{
    private static readonly Dictionary<string, string[]> NumberWordsByLanguage = new(StringComparer.Ordinal)
    {
        [NamingLanguages.German] = ["band", "bd", "heft", "nr", "teil", "folge", "album"],
        [NamingLanguages.English] = ["vol", "volume", "issue", "no", "book", "part", "chapter", "ch"],
        [NamingLanguages.French] = ["tome", "t", "album", "vol", "n°", "no", "numero", "numéro", "episode", "épisode"],
        [NamingLanguages.Dutch] = ["deel", "album", "nr", "vol"],
    };

    private readonly HashSet<string> _numberWords;

    private NamingRules(IReadOnlyList<string> languages)
    {
        Languages = languages;
        var effective = languages.Count == 0 ? NamingLanguages.All : languages;
        _numberWords = new HashSet<string>(effective.SelectMany(language => NumberWordsByLanguage[language]), StringComparer.OrdinalIgnoreCase);
        GermanSpelling = effective.Contains(NamingLanguages.German);
    }

    /// <summary>"Fits most": every language's rules together</summary>
    public static NamingRules FitsMost { get; } = new([]);

    /// <summary>The rules of a library's languages; none (or only unknown codes) means <see cref="FitsMost"/></summary>
    public static NamingRules For(IEnumerable<string?>? languages)
    {
        var known = NamingLanguages.Normalize(languages);
        return known.Count == 0 ? FitsMost : new NamingRules(known);
    }

    /// <summary>The library's languages; empty for "fits most"</summary>
    public IReadOnlyList<string> Languages { get; }

    /// <summary>Whether ae, oe, ue and ss compare equal to ä, ö, ü and ß (German)</summary>
    public bool GermanSpelling { get; }

    /// <summary>Whether <paramref name="word"/> (without a trailing dot) announces a number, like "Band" or "Vol"</summary>
    public bool IsNumberWord(string word) => _numberWords.Contains(word);

    /// <summary>
    /// A key to compare spellings: lower case, accents removed (German umlauts become ae/oe/ue when <see cref="GermanSpelling"/>),
    /// ß becomes ss, every run of other characters one space.
    /// </summary>
    public string Fold(string text)
    {
        var builder = new StringBuilder(text.Length + 8);
        var space = false;
        foreach (var raw in text)
        {
            var c = char.ToLowerInvariant(raw);
            string? replacement = c switch
            {
                'ä' => GermanSpelling ? "ae" : "a",
                'ö' => GermanSpelling ? "oe" : "o",
                'ü' => GermanSpelling ? "ue" : "u",
                'ß' => "ss",
                'æ' => "ae",
                'œ' => "oe",
                'ø' => "o",
                _ => null,
            };
            if (replacement is null && char.IsLetterOrDigit(c))
            {
                replacement = StripAccent(c).ToString();
            }
            if (replacement is null)
            {
                space = builder.Length > 0;
                continue;
            }
            if (space)
            {
                builder.Append(' ');
                space = false;
            }
            builder.Append(replacement);
        }
        return builder.ToString();
    }

    private static char StripAccent(char c) => c switch
    {
        'à' or 'á' or 'â' or 'ã' or 'å' or 'ā' or 'ă' or 'ą' => 'a',
        'ç' or 'ć' or 'č' => 'c',
        'ď' => 'd',
        'è' or 'é' or 'ê' or 'ë' or 'ē' or 'ė' or 'ę' or 'ě' => 'e',
        'ì' or 'í' or 'î' or 'ï' or 'ī' or 'į' => 'i',
        'ł' or 'ľ' => 'l',
        'ñ' or 'ń' or 'ň' => 'n',
        'ò' or 'ó' or 'ô' or 'õ' or 'ō' or 'ő' => 'o',
        'ř' => 'r',
        'ś' or 'š' or 'ş' => 's',
        'ť' or 'ţ' => 't',
        'ù' or 'ú' or 'û' or 'ū' or 'ů' or 'ű' or 'ų' => 'u',
        'ý' or 'ÿ' => 'y',
        'ź' or 'ż' or 'ž' => 'z',
        _ => c,
    };
}
