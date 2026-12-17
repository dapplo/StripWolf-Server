using StripWolf.Server.Application.IsbnLookup;
using StripWolf.Server.Catalogues;
using StripWolf.Server.Domain.Lookup;
using Book = StripWolf.Server.Domain.Book;
using BookMetadata = StripWolf.Server.Domain.BookMetadata;

namespace StripWolf.Server.Tests.Core;

/// <summary>
/// "Fetch details" (docs/isbn-lookup.md): reading title searches of the DNB, the BnF and the KB, and ranking what they found. The
/// fixtures in Fixtures/catalogue-search are the catalogues' real answers (2026-12-17) to the searches this server sends.
/// </summary>
public class CatalogueSearchTests
{
    public static string Fixture(string name) => CoreTestFiles.Fixture(Path.Combine("catalogue-search", name));

    private static List<CatalogueHit> Read(string name, Func<Stream, List<CatalogueHit>> parse)
    {
        using var stream = File.OpenRead(Fixture(name));
        return parse(stream);
    }

    [Fact]
    public void Search_words_keep_diacritics_and_drop_articles_and_numbers()
    {
        // the DNB finds "schlüssel" but not "schlussel"
        Assert.Equal(["schlüssel", "nichts"], new CatalogueSearchQuery("Die Schlüssel des Nichts", null, "12").SearchWords());
        Assert.Equal(["bloempot", "stalen"], new CatalogueSearchQuery("De stalen bloempot", "Suske en Wiske", "145").SearchWords());
        // no title: the series is searched
        Assert.Equal(["watchmen"], new CatalogueSearchQuery("", "Watchmen", "2").SearchWords());
        Assert.True(new CatalogueSearchQuery("Deel 02", null, null).IsEmpty);
        // only letters and digits reach a query
        Assert.Equal(["drop", "table"], new CatalogueSearchQuery("\"); DROP TABLE --", null, null).SearchWords().Order());
        Assert.Equal(["schlussel", "nichts"], SearchText.Tokens("Die Schlüssel des Nichts").Order(StringComparer.Ordinal).Reverse());
    }

    [Fact]
    public void Dnb_search_is_read_and_ranked()
    {
        var hits = Read("dnb-schluessel-nichts.xml", body => Marc21Parser.ParseAll(body));
        Assert.Equal(5, hits.Count);
        var ythaq = Assert.Single(hits, h => h.Isbns.Contains("9783868695670"));
        Assert.Equal("Die Schlüssel des Nichts", ythaq.Record.Title);
        Assert.Equal("Die Schiffbrüchigen von Ythaq", ythaq.Record.Series);
        Assert.Equal("12", ythaq.Record.Number);
        // ISBN-10s are read as ISBN-13s
        Assert.Contains(hits, h => h.Isbns.Contains("9783407866646"));

        var ranked = CandidateScorer.Rank(new CatalogueSearchQuery("Die Schlüssel des Nichts", "Die Schiffbrüchigen von Ythaq", "12"), hits, ["de"], [], 8);
        Assert.Equal("9783868695670", ranked[0].Isbn);
        Assert.True(ranked[0].Score > 13, ranked[0].Score.ToString(System.Globalization.CultureInfo.InvariantCulture));
        // books that share one word only are far behind
        Assert.All(ranked.Skip(1), c => Assert.True(c.Score < ranked[0].Score - 6));
    }

    [Fact]
    public void Bnf_search_is_read_and_ranked()
    {
        var hits = Read("bnf-magicienne-trahie.xml", UnimarcParser.ParseAll);
        // records without an ISBN are left out
        Assert.Equal(6, hits.Count);
        var pocket = Assert.Single(hits, h => h.Isbns.Contains("9782277330295"));
        Assert.Equal("J'ai lu BD", pocket.Record.Series);
        Assert.Equal("29", pocket.Record.Number);

        var ranked = CandidateScorer.Rank(new CatalogueSearchQuery("La magicienne trahie", "Thorgal", "1"), hits, ["fr"], ["9782803604999"], 8);
        // the Thorgal albums with number 1 first, the same publisher's (Le Lombard, 978-2-8036) before the others; the pocket book of
        // another collection with another number after them
        Assert.Equal("Thorgal", ranked[0].Record.Series);
        Assert.Equal("1", ranked[0].Record.Number);
        Assert.StartsWith("97828036", ranked[0].Isbn);
        Assert.True(ranked.ToList().FindIndex(c => c.Isbn == "9782277330295") > 2);
    }

    [Fact]
    public void Kb_searches_are_read_and_ranked_together()
    {
        var sru = Read("kb-sru-stalen-bloempot.xml", KbSruParser.ParseAll);
        var linked = Read("kb-ld-stalen-bloempot.json", KbSparqlParser.ParseAll);
        var numbered = Assert.Single(sru, h => h.Isbns.Contains("9789002242052"));
        Assert.Equal("De stalen bloempot", numbered.Record.Title);
        Assert.Equal("Suske en Wiske", numbered.Record.Series);
        Assert.Equal("145", numbered.Record.Number);
        Assert.Equal("Standaard", numbered.Record.Publisher);
        Assert.Equal(2010, numbered.Record.ReleaseDate?.Year);
        Assert.Equal("nl", numbered.Record.Language);
        Assert.Contains("Willy Vandersteen", numbered.Record.Authors.Select(a => a.Name));
        // the linked data: one hit per book, the ISBN-10 as ISBN-13, the series without a number
        Assert.Contains(linked, h => h.Isbns.Contains("9789002192265") && h.Record.Series == "Suske en Wiske klassiek");
        Assert.All(linked, h => Assert.Null(h.Record.Number));

        var ranked = CandidateScorer.Rank(new CatalogueSearchQuery("De stalen bloempot", "Suske en Wiske", "145"), sru.Concat(linked), ["nl"], [], 8);
        // the two printings of album 145 first, then the album in other collections; the omnibus of 143 to 146 last
        Assert.Equal(["9789002124594", "9789002242052"], ranked.Take(2).Select(c => c.Isbn));
        Assert.All(ranked.Take(2), c => Assert.Equal("145", c.Record.Number));
        Assert.Equal("9789051410181", ranked[^1].Isbn);
        // one candidate per ISBN
        Assert.Equal(ranked.Count, ranked.Select(c => c.Isbn).Distinct().Count());
    }

    [Fact]
    public void Without_a_title_only_records_with_the_number_count()
    {
        var hits = new[]
        {
            new CatalogueHit(["9789000000011"], new BookRecord { Source = "KB", Title = "Watchmen", Series = "Watchmen", Number = "2" }),
            new CatalogueHit(["9789000000028"], new BookRecord { Source = "KB", Title = "Watchmen", Series = "Watchmen", Number = "3" }),
            new CatalogueHit(["9789000000035"], new BookRecord { Source = "KB", Title = "Watchmen" }),
        };
        var ranked = CandidateScorer.Rank(new CatalogueSearchQuery("", "Watchmen", "02"), hits, [], [], 8);
        Assert.Equal("9789000000011", Assert.Single(ranked).Isbn);
    }

    [Fact]
    public void Omnibuses_audio_books_and_other_languages_score_less()
    {
        CatalogueHit Hit(string isbn, string title, string notes = "", string? language = "nl") =>
            new([isbn], new BookRecord { Source = "KB", Title = title, Series = "Lucky Luke", Number = "12", Language = language }, notes);
        var hits = new[]
        {
            Hit("9789000000042", "Het 20ste cavalerie", "3 in 1"),
            Hit("9789000000059", "Het 20ste cavalerie", "luisterboek"),
            Hit("9789000000066", "Het 20ste cavalerie", language: "fr"),
            Hit("9789000000073", "Het 20ste cavalerie"),
        };
        var ranked = CandidateScorer.Rank(new CatalogueSearchQuery("Het 20ste cavalerie", "Lucky Luke", "12"), hits, ["nl"], [], 8);
        Assert.Equal("9789000000073", ranked[0].Isbn);
        Assert.Equal(4, ranked.Count);
    }

    [Fact]
    public void Languages_choose_the_catalogues()
    {
        Assert.Equal(["KB"], CatalogueSearchSources.ForLanguages(["nl"]));
        Assert.Equal(["DNB", "BNF"], CatalogueSearchSources.ForLanguages(["de", "fr", "en"]));
        Assert.Empty(CatalogueSearchSources.ForLanguages(["en"]));
        Assert.Equal(["DNB", "BNF", "KB"], CatalogueSearchSources.ForLanguages([]));
        Assert.Equal("nl", CatalogueSearchSources.Normalize("nl-BE"));
        Assert.Equal("de", CatalogueSearchSources.Normalize("ger"));
    }

    [Fact]
    public void The_default_search_is_the_books_title_series_and_number()
    {
        static Book Book(string name, string title, string number = "1", string series = "Suske en Wiske") => new()
        {
            Name = name,
            SeriesTitle = series,
            Metadata = new BookMetadata { Title = title, Number = number },
        };
        Assert.Equal(new CatalogueSearchQuery("De stalen bloempot", "Suske en Wiske", "145"),
            CatalogueSearchService.DefaultQuery(Book("Suske en Wiske 145 - De stalen bloempot", "De stalen bloempot", "145"), null));
        // the scanner's title for a name without one is the readable name: nothing to search but the series
        Assert.Equal("", CatalogueSearchService.DefaultQuery(Book("Drachenritter 01", "Drachenritter 01", series: "Drachenritter"), null).Title);
        Assert.Equal("", CatalogueSearchService.DefaultQuery(Book("Watchmen - 02 - Deel 02", "Deel 02", "2", "Watchmen"), null).Title);
        // an edited title is searched
        Assert.Equal("Bij de poorten van de hel",
            CatalogueSearchService.DefaultQuery(Book("Wunderwaffen 02", "Bij de poorten van de hel", "2", "Wunderwaffen"), null).Title);
    }
}
