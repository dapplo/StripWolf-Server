using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Tests.Client;

/// <summary>What "Fetch details" offers to fill into the book editor from a picked edition, and what it ticks</summary>
public class CatalogueFillTests
{
    private static readonly CatalogueCandidateDto Candidate = new("9789002242052", "KB", "De stalen bloempot", "Suske en Wiske", "145", "Standaard",
        new DateOnly(2010, 1, 1), "nl", [new AuthorDto("Willy Vandersteen", "writer")], 15);

    private static Dictionary<string, string> Current(string series = "Suske en Wiske", string title = "Suske en Wiske 145", string isbn = "", string number = "145", string summary = "",
        string links = "") => new()
    {
        [CatalogueFill.Isbn] = isbn,
        [CatalogueFill.Series] = series,
        [CatalogueFill.Title] = title,
        [CatalogueFill.Number] = number,
        [CatalogueFill.ReleaseDate] = "",
        [CatalogueFill.Summary] = summary,
        [CatalogueFill.Authors] = "",
        [CatalogueFill.Links] = links,
    };

    [Fact]
    public void Without_details_the_search_record_fills_what_is_missing()
    {
        var rows = CatalogueFill.Rows(Current(), Candidate, new CatalogueDetailsDto("9789002242052", false, null, null, null, null, null, null, null, [], [],
            new Dictionary<string, string>()), titleIsPlaceholder: true);
        // the number is the same: not offered
        Assert.Equal(["isbn", "title", "releaseDate", "publisher", "authors"], rows.Select(r => r.Field));
        Assert.All(rows, r => Assert.True(r.Take));
        Assert.Equal("2010-01-01", rows.Single(r => r.Field == "releaseDate").Found);
        Assert.Equal("Willy Vandersteen | writer", rows.Single(r => r.Field == "authors").Found);
    }

    [Fact]
    public void Details_win_values_the_book_has_are_offered_unticked_and_links_are_added()
    {
        var details = new CatalogueDetailsDto("9789002242052", true, "De stalen bloempot", "Suske en Wiske", "145", "Standaard", new DateOnly(2010, 5, 1),
            "Suske en Wiske vinden een stalen bloempot.", "nl", [new AuthorDto("Willy Vandersteen", "writer"), new AuthorDto("Paul Geerts", "penciller")],
            [new WebLinkDto("KB, nationale bibliotheek", "https://data.bibliotheken.nl/id/nbt/p362740828")], new Dictionary<string, string>());
        var rows = CatalogueFill.Rows(Current(title: "Mijn titel", isbn: "978-90-02-24205-2", summary: "Eigen samenvatting", links: "Eigen | https://example.org/a"),
            Candidate, details, titleIsPlaceholder: false);
        // the same ISBN written with hyphens is not offered
        Assert.DoesNotContain(rows, r => r.Field == "isbn");
        Assert.False(rows.Single(r => r.Field == "title").Take);
        Assert.False(rows.Single(r => r.Field == "summary").Take);
        Assert.True(rows.Single(r => r.Field == "releaseDate").Take);
        Assert.Equal("2010-05-01", rows.Single(r => r.Field == "releaseDate").Found);
        Assert.Equal("Willy Vandersteen | writer\nPaul Geerts | penciller", rows.Single(r => r.Field == "authors").Found);
        var links = rows.Single(r => r.Field == "links");
        Assert.True(links.Take);
        Assert.Equal("Eigen | https://example.org/a\nKB, nationale bibliotheek | https://data.bibliotheken.nl/id/nbt/p362740828", links.Found);
    }

    [Fact]
    public void Another_series_title_is_offered_but_only_ticked_when_the_series_has_none()
    {
        var none = new CatalogueDetailsDto("9789002242052", false, null, null, null, null, null, null, null, [], [], new Dictionary<string, string>());
        var renamed = CatalogueFill.Rows(Current(series: "Suske & Wiske (ic) 1-150"), Candidate, none, titleIsPlaceholder: true).Single(r => r.Field == "series");
        Assert.False(renamed.Take);
        Assert.Equal("Suske en Wiske", renamed.Found);
        Assert.True(CatalogueFill.Rows(Current(series: ""), Candidate, none, titleIsPlaceholder: true).Single(r => r.Field == "series").Take);
        // the same title in another case is not offered
        Assert.DoesNotContain(CatalogueFill.Rows(Current(series: "suske en wiske"), Candidate, none, titleIsPlaceholder: true), r => r.Field == "series");
    }

    [Fact]
    public void A_metron_issue_fills_from_its_details_and_has_no_isbn_unless_a_collected_edition()
    {
        var issue = new CatalogueCandidateDto("", "METRON", null, "Moon Knight (2021)", "1", null, new DateOnly(2021, 9, 1), null, [], 13) { RecordId = "113906" };
        CatalogueDetailsDto Details(string isbn) => new(isbn, true, "The Midnight Mission", "Moon Knight", "1", "Marvel", new DateOnly(2021, 9, 1),
            "Marc Spector opens the Midnight Mission.", "en", [new AuthorDto("Jed MacKay", "writer")],
            [new WebLinkDto("Metron", "https://metron.cloud/issue/moon-knight-2021-1/")], new Dictionary<string, string>());
        var current = Current(series: "Moon Knight", title: "Moon Knight 001", number: "1");

        var rows = CatalogueFill.Rows(current, issue, Details(""), titleIsPlaceholder: true);
        Assert.Equal(["title", "releaseDate", "publisher", "summary", "authors", "links"], rows.Select(r => r.Field));
        Assert.Equal("The Midnight Mission", rows.Single(r => r.Field == "title").Found);
        Assert.Equal("Metron | https://metron.cloud/issue/moon-knight-2021-1/", rows.Single(r => r.Field == "links").Found);

        // a trade paperback in Metron has an ISBN: offered with the rest
        Assert.Equal("9781302932787", CatalogueFill.Rows(current, issue, Details("9781302932787"), titleIsPlaceholder: true).Single(r => r.Field == "isbn").Found);
    }
}
