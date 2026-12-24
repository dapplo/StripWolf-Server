using System.Text;
using System.Text.Json;
using StripWolf.Catalogues;
using StripWolf.Formats.Catalogues;

namespace StripWolf.Server.Tests.Core;

/// <summary>The Grand Comics Database's answers (docs/isbn-lookup.md, "Find in catalogue"), as comics.org gives them (shortened)</summary>
public class GcdParserTests
{
    /// <summary>A page of <c>/api/v2/series/?name=Thorgal&amp;language=nl</c></summary>
    public const string SeriesList = """
        {"count": 2, "next": null, "previous": null, "results": [
          {"id": 44029, "name": "Thorgal", "sort_name": "Thorgal", "year_began": 1980, "year_ended": null, "country": "be", "language": "nl",
           "publisher": {"id": 4508, "name": "Le Lombard"}, "publication_type": "album", "binding": "gelijmd", "issue_count": 4, "active_issue_ids": [728347]},
          {"id": 62111, "name": "Thorgal", "sort_name": "Thorgal", "year_began": 1985, "year_ended": null, "country": "be", "language": "nl",
           "publisher": {"id": 4508, "name": "Le Lombard"}, "publication_type": "album", "binding": "harde kaft", "issue_count": 4, "active_issue_ids": []},
          {"id": "bad", "name": "x"}, {"id": 7, "name": ""}]}
        """;

    /// <summary>A page of <c>/api/v2/issues/?series=44029</c>: four albums, a reprint and one without a number</summary>
    public const string IssueList = """
        {"count": 6, "next": null, "previous": null, "results": [
          {"id": 728347, "series": {"id": 44029, "name": "Thorgal"}, "number": "1", "title": "De IJskoningin", "key_date": "1980-00-00", "variant_of": null, "cover_url": ""},
          {"id": 1339731, "series": {"id": 44029, "name": "Thorgal"}, "number": "1", "title": "De IJskoningin", "key_date": "1985-00-00", "variant_of": 728347,
           "cover_url": "https://files1.comics.org/img/gcd/covers_by_id/788/w400/788449.jpg?verify=1"},
          {"id": 728348, "series": {"id": 44029, "name": "Thorgal"}, "number": "2", "title": "Het Eiland der Bevroren Zeeën", "key_date": "1980-00-00", "variant_of": null},
          {"id": 728349, "series": {"id": 44029, "name": "Thorgal"}, "number": "3", "title": "Drie grijsaards in het land van Aran", "key_date": "1981-00-00", "variant_of": null},
          {"id": 728350, "series": {"id": 44029, "name": "Thorgal"}, "number": "[4]", "title": "De zwarte galei", "key_date": "1982-05-00", "variant_of": null},
          {"id": 9, "series": {"id": 44029, "name": "Thorgal"}, "number": "[nn]", "title": "Artbook", "key_date": "", "variant_of": null}]}
        """;

    /// <summary><c>/api/v2/issues/728349/</c></summary>
    public const string Issue = """
        {"id": 728349, "series": {"id": 44029, "name": "Thorgal"}, "number": "3", "title": "Drie grijsaards in het land van Aran", "key_date": "1981-00-00",
         "indicia_publisher": {"id": 421, "name": "De Lombard Uitgaven"}, "isbn": "90 6421 087 X", "barcode": "9789064210877", "variant_of": null, "stories": [
          {"id": 936285, "type": {"id": 6, "name": "cover"}, "title": "Drie grijsaards in het land van Aran", "script": [], "pencils": ["Grzegorz Rosiński"],
           "inks": ["Grzegorz Rosiński"], "colors": ["Grzegorz Rosiński"], "letters": ["?"], "synopsis": ""},
          {"id": 936284, "type": {"id": 19, "name": "comic story"}, "title": "Drie grijsaards in het land van Aran", "script": ["Jean Van Hamme", "? (Vertaling)"],
           "pencils": ["Grzegorz Rosiński"], "inks": ["Grzegorz Rosiński"], "colors": ["Grzegorz Rosiński"], "letters": ["?"], "synopsis": "Drie oude mannen."}]}
        """;

    private static Stream Utf8(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text.TrimStart()));

    [Fact]
    public void The_series_list_gives_volumes_with_language_and_binding()
    {
        var (volumes, next) = GcdParser.ParseSeriesList(Utf8(SeriesList));
        Assert.False(next);
        Assert.Equal(["44029", "62111"], volumes.Select(v => v.Id));
        Assert.Equal(new CatalogueVolume(LookupSources.Gcd, "62111", "Thorgal", 1985, null, 4, "Le Lombard", "album") { Binding = "harde kaft", Language = "nl" }, volumes[1]);
        Assert.True(GcdParser.ParseSeriesList(Utf8("""{"next": "https://www.comics.org/api/v2/series/?page=2", "results": []}""")).HasNext);
        Assert.Throws<JsonException>(() => GcdParser.ParseSeriesList(Utf8("""{"detail": "Not found."}""")));
    }

    [Fact]
    public void The_issue_list_leaves_out_variants_and_issues_without_a_number()
    {
        var (issues, _) = GcdParser.ParseIssueList(Utf8(IssueList));
        Assert.Equal(["1", "2", "3", "4"], issues.Select(i => i.Number));
        Assert.Equal(new CatalogueIssue("728350", "4", new DateOnly(1982, 5, 1), null), issues[3]);
    }

    [Fact]
    public void An_issue_gives_its_details_and_the_link_to_its_page()
    {
        var hit = Assert.Single(GcdParser.ParseIssueHit(Utf8(Issue)));
        Assert.Equal(["9789064210877"], hit.Isbns);
        var record = hit.Record;
        Assert.Equal(("Drie grijsaards in het land van Aran", "Thorgal", "3", "De Lombard Uitgaven"), (record.Title, record.Series, record.Number, record.Publisher));
        Assert.Equal(new DateOnly(1981, 1, 1), record.ReleaseDate);
        Assert.Equal("Drie oude mannen.", record.Summary);
        Assert.Equal("https://www.comics.org/issue/728349/", record.Url);
        Assert.Equal([("Jean Van Hamme", "writer"), ("Grzegorz Rosiński", "penciller"), ("Grzegorz Rosiński", "inker"), ("Grzegorz Rosiński", "colorist"), ("Grzegorz Rosiński", "cover")],
            record.Authors.Select(a => (a.Name, a.Role)));
        Assert.Empty(GcdParser.ParseIssueHit(Utf8("""{"detail": "Not found."}""")));
    }

    [Theory]
    [InlineData("12", "12")]
    [InlineData("[4]", "4")]
    [InlineData("[nn]", null)]
    [InlineData("nn", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Brackets_around_a_number_are_left_out(string? number, string? expected) => Assert.Equal(expected, GcdParser.Number(number));

    [Theory]
    [InlineData("Willy Vandersteen (signed)", "Willy Vandersteen", false)]
    [InlineData("Marck Meul [als Marck]", "Marck Meul", false)]
    [InlineData("Jan Jansen (Vertaling)", "Jan Jansen", true)]
    [InlineData("? (Vertaling)", null, true)]
    [InlineData("?", null, false)]
    [InlineData("typeset", null, false)]
    public void A_credit_gives_the_person(string credit, string? name, bool translator) => Assert.Equal((name, translator), GcdParser.Credit(credit));

    [Fact]
    public void Isbn_lookups_never_ask_it_and_a_volume_links_to_its_page()
    {
        Assert.DoesNotContain(LookupSources.Gcd, LookupSources.All);
        Assert.Equal("https://www.comics.org/series/44029/", LookupSources.VolumeUrl(LookupSources.Gcd, "44029"));
        Assert.Null(LookupSources.VolumeUrl(LookupSources.Metron, "44029"));
        Assert.Null(LookupSources.VolumeUrl(LookupSources.Gcd, "../x"));
    }
}
