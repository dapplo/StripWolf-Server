using StripWolf.Formats.Identifiers;
using System.Text.Json.Serialization;

namespace StripWolf.Formats.Catalogues;

/// <summary>
/// What a catalogue knows about an edition (looked up by its ISBN, see docs/isbn-lookup.md), normalized from the catalogue's own
/// format. Every value is optional; texts are trimmed and bounded (<see cref="BookRecords.Clean"/>).
/// </summary>
public sealed record BookRecord
{
    /// <summary>The catalogue it came from, one of <see cref="LookupSources"/></summary>
    public string Source { get; init; } = "";

    /// <summary>The edition's own title (for a volume of a series: the volume's title, without the series name when the record separates them)</summary>
    public string? Title { get; init; }

    /// <summary>The series the edition belongs to</summary>
    public string? Series { get; init; }

    /// <summary>The volume number within <see cref="Series"/> as written ("3", "12.5")</summary>
    public string? Number { get; init; }

    public string? Publisher { get; init; }

    /// <summary>The publication date; a year alone becomes January 1st (as ComicInfo's Year without Month), a month alone its 1st</summary>
    public DateOnly? ReleaseDate { get; init; }

    public string? Summary { get; init; }

    /// <summary>ISO 639-1 code ("de"), or null</summary>
    public string? Language { get; init; }

    /// <summary>Authors with Komga's roles (writer, penciller, inker, colorist, letterer, cover, editor, translator)</summary>
    public IReadOnlyList<BookRecordAuthor> Authors { get; init; } = [];

    /// <summary>The record's page in the catalogue (https), shown as a link of the book</summary>
    public string? Url { get; init; }

    /// <summary>True when nothing useful is in it</summary>
    [JsonIgnore]
    public bool IsEmpty => Title is null && Series is null && Publisher is null && ReleaseDate is null && Summary is null && Authors.Count == 0;
}

/// <summary>An author of a <see cref="BookRecord"/>: the name as "First Last" and a Komga role</summary>
public sealed record BookRecordAuthor(string Name, string Role);

/// <summary>Names of the catalogues (stored in <c>isbn_lookup.source</c> and in the configuration's source lists)</summary>
public static class LookupSources
{
    /// <summary>Deutsche Nationalbibliothek, SRU interface, MARC21-xml</summary>
    public const string Dnb = "DNB";

    /// <summary>Bibliothèque nationale de France, SRU interface, UNIMARC (marcXchange)</summary>
    public const string Bnf = "BNF";

    /// <summary>Library of Congress, SRU interface, MARCXML</summary>
    public const string Loc = "LOC";

    /// <summary>KB, national library of the Netherlands: linked data (SPARQL) of the Nederlandse Bibliografie</summary>
    public const string Kb = "KB";

    /// <summary>Open Library (Internet Archive), Books API</summary>
    public const string OpenLibrary = "OPENLIBRARY";

    /// <summary>Google Books, volumes API</summary>
    public const string GoogleBooks = "GOOGLEBOOKS";

    /// <summary>
    /// Metron (metron.cloud), a comic database: asked about the UPCs of single issues (<see cref="IssueCodes"/>), and about ISBNs only
    /// when a configured list names it; needs an account (docs/isbn-lookup.md, "UPC lookup")
    /// </summary>
    public const string Metron = "METRON";

    /// <summary>
    /// The Grand Comics Database (comics.org), a comic database with the issue lists of series of every country: asked for a series'
    /// volumes and issues ("Find in catalogue"), never about ISBNs or UPCs. Its data is CC BY-SA 4.0: name it where the data is shown
    /// </summary>
    public const string Gcd = "GCD";

    /// <summary>The catalogues that can be asked about an ISBN or UPC: the names a configured source list may hold</summary>
    public static IReadOnlyList<string> All { get; } = [Dnb, Bnf, Kb, Loc, OpenLibrary, GoogleBooks, Metron];

    /// <summary>The sources for an ISBN of a registration group without a list of its own (<see cref="IsbnSourceGroups"/>)</summary>
    public static IReadOnlyList<string> Default { get; } = [OpenLibrary, GoogleBooks];

    /// <summary>The catalogue's own name, for a link or a message ("Deutsche Nationalbibliothek"); an unknown source as it is</summary>
    public static string Name(string source) => source switch
    {
        Dnb => "Deutsche Nationalbibliothek",
        Bnf => "Bibliothèque nationale de France",
        Kb => "KB, nationale bibliotheek",
        Loc => "Library of Congress",
        OpenLibrary => "Open Library",
        GoogleBooks => "Google Books",
        Metron => "Metron",
        Gcd => "Grand Comics Database",
        _ => source,
    };

    /// <summary>The known name for a configured value (case ignored), or null</summary>
    public static string? Parse(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        Dnb => Dnb,
        Bnf => Bnf,
        Kb or "KBNL" => Kb,
        Loc or "LC" or "LIBRARY_OF_CONGRESS" => Loc,
        OpenLibrary or "OPEN_LIBRARY" => OpenLibrary,
        GoogleBooks or "GOOGLE_BOOKS" or "GOOGLE" => GoogleBooks,
        Metron => Metron,
        Gcd => Gcd,
        _ => null,
    };

    /// <summary>The page of a volume in the catalogue (https), or null when its address does not follow from the id</summary>
    public static string? VolumeUrl(string source, string volumeId) =>
        source == Gcd && volumeId.Length > 0 && volumeId.All(char.IsAsciiDigit) ? $"https://www.comics.org/series/{volumeId}/" : null;
}

/// <summary>Helpers shared by the parsers and the merge</summary>
public static class BookRecords
{
    /// <summary>Longest kept title, series or publisher</summary>
    public const int MaxShortText = 500;

    /// <summary>Longest kept summary</summary>
    public const int MaxSummary = 10_000;

    /// <summary>Most authors kept</summary>
    public const int MaxAuthors = 30;

    /// <summary>
    /// Trims, folds runs of white space, removes control characters (DNB marks the non-sorting article with U+0098/U+009C) and the
    /// cataloguing punctuation at the end (" /", " :", " ;", ","), composes decomposed letters; null when nothing is left. Bounded to <paramref name="max"/> characters.
    /// </summary>
    public static string? Clean(string? value, int max = MaxShortText)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var builder = new System.Text.StringBuilder(Math.Min(value.Length, max + 16));
        var space = false;
        // the DNB writes letters with diacritics decomposed ("u" + U+0308): composed, they compare equal to what people type
        foreach (var c in StripWolf.Formats.Naming.UnicodeComposition.Compose(value))
        {
            if (char.IsWhiteSpace(c))
            {
                space = builder.Length > 0;
                continue;
            }
            if (char.IsControl(c))
            {
                continue;
            }
            if (space)
            {
                builder.Append(' ');
                space = false;
            }
            builder.Append(c);
            if (builder.Length >= max)
            {
                break;
            }
        }
        var text = builder.ToString().TrimEnd();
        while (text.Length > 0 && text[^1] is '/' or ':' or ';' or ',' or '=')
        {
            text = text[..^1].TrimEnd();
        }
        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// Without the closing full stop of a catalogue field ("Saga." → "Saga"); an abbreviation of up to three letters keeps it ("Bd.",
    /// "Jr.", "Co.")
    /// </summary>
    public static string? TrimPeriod(string? value)
    {
        if (value is not { Length: > 1 } || value[^1] != '.' || value.EndsWith("..", StringComparison.Ordinal))
        {
            return value;
        }
        var start = value.LastIndexOf(' ') + 1;
        return value.Length - 1 - start <= 3 ? value : value[..^1].TrimEnd();
    }

    /// <summary>
    /// The first number in a volume designation ("Band 3", "Bd. 12", "3", "Vol. 2.5", "T. 04") without leading zeros, or null
    /// </summary>
    public static string? VolumeNumber(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var start = -1;
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsAsciiDigit(value[i]))
            {
                start = i;
                break;
            }
        }
        if (start < 0)
        {
            return null;
        }
        var end = start;
        while (end < value.Length && char.IsAsciiDigit(value[end]))
        {
            end++;
        }
        if (end + 1 < value.Length && value[end] is '.' or ',' && char.IsAsciiDigit(value[end + 1]))
        {
            end++;
            while (end < value.Length && char.IsAsciiDigit(value[end]))
            {
                end++;
            }
        }
        var number = value[start..end].Replace(',', '.').TrimStart('0');
        if (number.Length == 0 || number[0] == '.')
        {
            number = "0" + number;
        }
        return number.Length > 12 ? null : number;
    }

    /// <summary>"Last, First" (catalogue order) as "First Last", without the catalogue's notes (<see cref="CreatorNames"/>)</summary>
    public static string? DisplayName(string? name)
    {
        if (Clean(name) is not { } written || Clean(CreatorNames.Clean(written)) is not { } clean)
        {
            return null;
        }
        var comma = clean.IndexOf(", ", StringComparison.Ordinal);
        if (comma <= 0 || clean.IndexOf(',', comma + 1) >= 0)
        {
            return clean;
        }
        return clean[(comma + 2)..] + " " + clean[..comma];
    }

    /// <summary>A date written as "2019", "2019-03", "2019-03-27", "March 2019", "c2019", "[2019]": the most precise part found</summary>
    public static DateOnly? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var text = value.Trim();
        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day))
        {
            return Valid(day);
        }
        if (DateOnly.TryParseExact(text, "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var month))
        {
            return Valid(month);
        }
        string[] formats = ["MMMM d, yyyy", "MMM d, yyyy", "d MMMM yyyy", "d MMM yyyy", "MMMM yyyy", "MMM yyyy"];
        if (DateOnly.TryParseExact(text, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AllowWhiteSpaces, out var written))
        {
            return Valid(written);
        }
        // the first plausible year anywhere ("c2019", "[2019]", "2019 [erschienen 2018]")
        for (var i = 0; i + 4 <= text.Length; i++)
        {
            if ((i == 0 || !char.IsAsciiDigit(text[i - 1])) && char.IsAsciiDigit(text[i]) && char.IsAsciiDigit(text[i + 1]) && char.IsAsciiDigit(text[i + 2])
                && char.IsAsciiDigit(text[i + 3]) && (i + 4 == text.Length || !char.IsAsciiDigit(text[i + 4])))
            {
                var year = int.Parse(text.AsSpan(i, 4), System.Globalization.CultureInfo.InvariantCulture);
                return Valid(new DateOnly(Math.Max(year, 1), 1, 1));
            }
        }
        return null;
    }

    private static DateOnly? Valid(DateOnly date) => date.Year is >= 1450 and <= 2200 ? date : null;

    /// <summary>ISO 639-2 (bibliographic or terminology) to ISO 639-1 for the common languages; two-letter codes are kept</summary>
    public static string? Language(string? code)
    {
        var c = code?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(c))
        {
            return null;
        }
        if (c.Length == 2 && c.All(char.IsAsciiLetterLower))
        {
            return c;
        }
        return c switch
        {
            "ger" or "deu" => "de",
            "eng" => "en",
            "fre" or "fra" => "fr",
            "dut" or "nld" => "nl",
            "ita" => "it",
            "spa" => "es",
            "por" => "pt",
            "jpn" => "ja",
            "kor" => "ko",
            "chi" or "zho" => "zh",
            "dan" => "da",
            "swe" => "sv",
            "nor" or "nob" or "nno" => "no",
            "fin" => "fi",
            "pol" => "pl",
            "cze" or "ces" => "cs",
            "hun" => "hu",
            "rus" => "ru",
            "tur" => "tr",
            "gre" or "ell" => "el",
            _ => null,
        };
    }

    /// <summary>Removes HTML tags and decodes the common entities (Google Books descriptions may carry &lt;p&gt;, &lt;br&gt;, &lt;b&gt;)</summary>
    public static string? PlainText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return null;
        }
        if (!html.Contains('<') && !html.Contains('&'))
        {
            return Clean(html, MaxSummary);
        }
        var builder = new System.Text.StringBuilder(html.Length);
        var inTag = false;
        for (var i = 0; i < html.Length; i++)
        {
            var c = html[i];
            if (inTag)
            {
                if (c == '>')
                {
                    inTag = false;
                }
                continue;
            }
            if (c == '<')
            {
                inTag = true;
                var tag = html.AsSpan(i + 1);
                if (tag.StartsWith("br", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("p", StringComparison.OrdinalIgnoreCase)
                    || tag.StartsWith("/p", StringComparison.OrdinalIgnoreCase))
                {
                    builder.Append(' ');
                }
                continue;
            }
            builder.Append(c);
        }
        return Clean(System.Net.WebUtility.HtmlDecode(builder.ToString()), MaxSummary);
    }
}
