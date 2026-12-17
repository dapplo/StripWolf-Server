using System.Globalization;
using StripWolf.Formats.Naming;
using System.Text.RegularExpressions;

namespace StripWolf.Server.Domain.Lookup;

/// <summary>
/// What a catalogue search looks for (docs/isbn-lookup.md, "Fetch details"): the album title, and the series and album number that
/// only score the records found (a series name in the search would miss the many records that leave it out)
/// </summary>
/// <param name="Title">The album's title; empty when the book's name has none ("Deel 02"): then the series is searched, and only
/// records with the book's number count</param>
/// <param name="Series">The series title, or null</param>
/// <param name="Number">The album number as written ("3", "12a"), or null</param>
public sealed record CatalogueSearchQuery(string Title, string? Series, string? Number)
{
    /// <summary>Longest title or series searched for</summary>
    public const int MaxLength = 200;

    /// <summary>The words sent to the catalogue: the title's, or without any the series', at most <paramref name="max"/>, longest first</summary>
    public IReadOnlyList<string> SearchWords(int max = 6)
    {
        var words = SearchText.Words(Title);
        if (words.Count == 0)
        {
            words = SearchText.Words(Series ?? "");
        }
        // the longest words are the most distinctive ones; the order in which they were written does not matter to a catalogue
        return [.. words.Distinct(StringComparer.Ordinal).OrderByDescending(w => w.Length).Take(max)];
    }

    /// <summary>Nothing to search for</summary>
    public bool IsEmpty => SearchWords().Count == 0;
}

/// <summary>A record a catalogue search found: the edition's ISBNs (ISBN-13 digits) and what the catalogue knows about it</summary>
/// <param name="Notes">The record's format and edition notes ("Sammelband", "CD", "integrale"), only for scoring</param>
public sealed record CatalogueHit(IReadOnlyList<string> Isbns, BookRecord Record, string Notes = "");

/// <summary>A candidate edition for a book, with how well it fits the search</summary>
public sealed record CatalogueCandidate(string Isbn, BookRecord Record, double Score);

/// <summary>
/// Words for catalogue searches and their comparison: lower case, diacritics kept for the catalogues (the DNB finds "schlüssel" but
/// not "schlussel"), folded to ASCII for comparing (records and file names write them differently)
/// </summary>
public static partial class SearchText
{
    // articles and small words in the collection's languages, and the words that announce an album number
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "de", "het", "een", "en", "van", "op", "in", "t", "s", "d",
        "le", "la", "les", "l", "un", "une", "des", "du", "et", "a", "au", "aux",
        "der", "die", "das", "ein", "eine", "und", "von", "im",
        "the", "of", "and",
        "deel", "boek", "band", "bd", "tome", "t", "vol", "volume", "nr", "no", "album", "integraal", "bundeling",
    };

    /// <summary>The words to search for: letters and digits only (safe inside a CQL or SPARQL literal), lower case, without stop words and bare numbers</summary>
    public static IReadOnlyList<string> Words(string text)
    {
        var words = new List<string>();
        foreach (Match match in Word().Matches(UnicodeComposition.Compose(text).ToLowerInvariant()))
        {
            var word = match.Value;
            if (word.Length > 1 && !StopWords.Contains(Fold(word)) && !word.All(char.IsDigit))
            {
                words.Add(word);
            }
        }
        return words;
    }

    /// <summary>The words to compare: <see cref="Words"/> folded to ASCII ("Schlüssel" → "schlussel")</summary>
    public static HashSet<string> Tokens(string? text) =>
        string.IsNullOrWhiteSpace(text) ? [] : [.. Words(text).Select(Fold).Where(w => w.Length > 0 && !StopWords.Contains(w))];

    /// <summary>Lower case letters and digits of <paramref name="text"/>, Latin diacritics removed (<see cref="TextKey.Fold"/>)</summary>
    public static string Fold(string text)
    {
        var folded = TextKey.Fold(UnicodeComposition.Compose(text));
        return folded.All(char.IsLetterOrDigit) ? folded : new string([.. folded.Where(char.IsLetterOrDigit)]);
    }

    [GeneratedRegex(@"[\p{L}\p{Nd}]+")]
    private static partial Regex Word();
}

/// <summary>
/// Ranks the records of a catalogue search for a book (docs/isbn-lookup.md, "Fetch details"); measured on 210 Dutch albums of a
/// real collection, the right album came first for 86% of those with a title in their file name:
/// <list type="bullet">
/// <item>title words: the share of the searched title's words in the record's title (6 points) and their overlap (4 points); the
/// series' words in the record's title do not count against it (catalogues often write "Asterix en Cleopatra")</item>
/// <item>+2 when the record names the series; +3 when its album number is the book's, -2 when it is another</item>
/// <item>-5 for an omnibus or box (more than one album, or several numbers in the title), -6 for audio books, e-books and dialect editions, -5 for another language</item>
/// <item>+1.5 when its ISBN starts like the ISBN of another book of the series (same publisher), +1 more when it starts even longer alike</item>
/// </list>
/// The person picks; nothing is applied without that (an ISBN found this way is an edition of the album, not necessarily the printing
/// in hand: only a barcode tells printings apart).
/// </summary>
public static partial class CandidateScorer
{
    /// <summary>The candidates (one per ISBN, the best record's score), best first, at most <paramref name="max"/></summary>
    /// <param name="languages">The book's languages (ISO 639-1); records in another language score less; empty: any</param>
    /// <param name="seriesIsbns">The ISBNs of the series' other books (publisher prefixes)</param>
    public static IReadOnlyList<CatalogueCandidate> Rank(CatalogueSearchQuery query, IEnumerable<CatalogueHit> hits, IReadOnlyCollection<string> languages,
        IReadOnlyCollection<string> seriesIsbns, int max)
    {
        var best = new Dictionary<string, CatalogueCandidate>(StringComparer.Ordinal);
        foreach (var hit in hits)
        {
            if (Score(query, hit, languages) is not { } score)
            {
                continue;
            }
            foreach (var isbn in hit.Isbns)
            {
                var total = Math.Round(score + PublisherBonus(isbn, seriesIsbns), 2);
                if (!best.TryGetValue(isbn, out var known) || known.Score < total)
                {
                    best[isbn] = new CatalogueCandidate(isbn, hit.Record, total);
                }
            }
        }
        return [.. best.Values.OrderByDescending(c => c.Score).ThenBy(c => c.Isbn, StringComparer.Ordinal).Take(max)];
    }

    /// <summary>How well the record fits the search, or null when it cannot be the album (no title word in common; without a title: another or no number)</summary>
    public static double? Score(CatalogueSearchQuery query, CatalogueHit hit, IReadOnlyCollection<string> languages)
    {
        var record = hit.Record;
        var seriesTokens = SearchText.Tokens(query.Series);
        var wanted = SearchText.Tokens(query.Title);
        var found = SearchText.Tokens(record.Title);
        found.ExceptWith(seriesTokens.Except(wanted));
        var common = found.Intersect(wanted).Count();
        var number = Number(query.Number);
        var recordNumber = Number(record.Number);
        if (wanted.Count > 0 ? common == 0 : number is null || recordNumber != number)
        {
            return null;
        }
        var union = found.Union(wanted).Count();
        var score = wanted.Count == 0 ? 0 : 6.0 * common / wanted.Count + 4.0 * common / Math.Max(union, 1);
        if (seriesTokens.Count > 0 && seriesTokens.Overlaps(SearchText.Tokens(record.Series + " " + record.Title)))
        {
            score += 2;
        }
        if (number is not null && recordNumber is not null)
        {
            score += number == recordNumber ? 3 : -2;
        }
        var text = record.Title + " " + hit.Notes;
        // "143: De malle mergpijp. 144: Lambiorix. 145: ...": several albums in one book
        if (Omnibus().IsMatch(text) || AlbumNumbers().Count(record.Title ?? "") >= 2)
        {
            score -= 5;
        }
        if (NotAnAlbum().IsMatch(text))
        {
            score -= 6;
        }
        if (languages.Count > 0 && record.Language is { } language && !languages.Contains(language))
        {
            score -= 5;
        }
        return score;
    }

    /// <summary>An album number without leading zeros and letters ("03a" → "3"), or null</summary>
    private static string? Number(string? value) =>
        BookRecords.VolumeNumber(value) is { } n ? n.Split('.')[0].TrimStart('0') is { Length: > 0 } whole ? whole : "0" : null;

    private static double PublisherBonus(string isbn, IReadOnlyCollection<string> seriesIsbns)
    {
        var longest = 0;
        foreach (var other in seriesIsbns)
        {
            if (other == isbn)
            {
                continue;
            }
            var length = 0;
            while (length < Math.Min(isbn.Length, other.Length) && isbn[length] == other[length])
            {
                length++;
            }
            longest = Math.Max(longest, length);
        }
        return (longest >= 7 ? 1.5 : 0) + (longest >= 9 ? 1 : 0);
    }

    [GeneratedRegex(@"sammelband|gesamtausgabe|integrale|intégrale|omnibus|bundeling|coffret|sammelbox|kassette|schuber|\b\d+\s*(?:in|en)\s*1\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Omnibus();

    [GeneratedRegex(@"\b\d{1,3}\b")]
    private static partial Regex AlbumNumbers();

    [GeneratedRegex(@"hörbuch|hoerbuch|audio|\bcd\b|\bdvd\b|mundart|dialekt|plattdüütsch|elektronisch|e-?book|\bonline\b|livre numérique|images animées|enregistrement sonore|vidéo|tonträger|luisterboek", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NotAnAlbum();
}

/// <summary>Which catalogues a title search asks, by the book's language (docs/isbn-lookup.md, "Fetch details")</summary>
public static class CatalogueSearchSources
{
    /// <summary>The languages with a catalogue that can be searched by title</summary>
    public static IReadOnlyList<string> Languages { get; } = ["de", "fr", "nl"];

    /// <summary>The catalogue of a language (ISO 639-1), or null</summary>
    public static string? For(string language) => language switch
    {
        "de" => LookupSources.Dnb,
        "fr" => LookupSources.Bnf,
        "nl" => LookupSources.Kb,
        _ => null,
    };

    /// <summary>The catalogues to search for a book in <paramref name="languages"/>; with no language known, every one</summary>
    public static IReadOnlyList<string> ForLanguages(IReadOnlyCollection<string> languages)
    {
        var known = languages.Select(l => l.Trim().ToLowerInvariant()).Where(l => l.Length > 0).ToList();
        return known.Count == 0 ? [.. Languages.Select(l => For(l)!)] : [.. known.Select(For).OfType<string>().Distinct()];
    }

    /// <summary>A language as ISO 639-1 lower case ("nl-BE" → "nl"), or null</summary>
    public static string? Normalize(string? language)
    {
        var l = language?.Trim().ToLower(CultureInfo.InvariantCulture);
        return string.IsNullOrEmpty(l) ? null : l.Split('-', '_')[0] is { Length: 2 } code ? code : BookRecords.Language(l);
    }
}
